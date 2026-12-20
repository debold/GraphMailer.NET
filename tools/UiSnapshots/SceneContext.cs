using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using GraphMailer.ConfigTool;

namespace GraphMailer.UiSnapshots;

/// <summary>A named thing to render: one page, dialog or message, possibly in several variants.</summary>
internal sealed record Scene(string Id, string Group, string Title, Action<SceneContext, Scene> Run);

/// <summary>
/// Everything a scene needs: the main window (created once), dispatcher pumping, and the capture
/// methods that write PNG files and record them in the manifest.
/// </summary>
internal sealed class SceneContext : IDisposable
{
    /// <summary>
    /// The ConfigTool's designed start size (MainWindow.xaml). <c>UISNAPSHOT_SIZE=960x680</c>
    /// renders at another size, for example the smallest the window allows, to see whether
    /// every text still fits.
    /// </summary>
    public static readonly Size MainSize = SizeFromEnvironment() ?? new Size(1180, 860);

    private static Size? SizeFromEnvironment()
    {
        var parts = (Environment.GetEnvironmentVariable("UISNAPSHOT_SIZE") ?? string.Empty).Split('x');
        return parts.Length == 2
               && int.TryParse(parts[0], out var width) && int.TryParse(parts[1], out var height)
               && width >= 400 && height >= 300
            ? new Size(width, height)
            : null;
    }

    private readonly string _outDir;
    private readonly double _scale;
    private readonly List<ShotResult> _results;
    private readonly DialogWatchdog _watchdog;
    private App? _app;
    private MainWindow? _main;

    private readonly string? _variantFile;

    public SceneContext(string outDir, double scale, List<ShotResult> results, string? variantFile = null)
    {
        _variantFile = variantFile;
        _outDir = outDir;
        _scale = scale;
        _results = results;
        _watchdog = new DialogWatchdog(Path.Combine(outDir, "unexpected")) { Scale = scale };
    }

    public Dispatcher Dispatcher => Dispatcher.CurrentDispatcher;

    // ── Setup ─────────────────────────────────────────────────────────────────

    /// <summary>
    /// The ConfigTool's App object, used only for its resources (App.xaml merges the theme
    /// dictionaries). Never Run(): OnStartup would take the single-instance lock and install the
    /// crash handlers that show message boxes.
    /// </summary>
    public App App
    {
        get
        {
            if (_app is null)
            {
                _app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                _app.InitializeComponent();
                if (_variantFile is not null)
                {
                    // Merged last, so its keys win over Tokens.xaml. Must happen before any window
                    // exists: StaticResource lookups are resolved once, when an element is created.
                    using var stream = File.OpenRead(_variantFile);
                    _app.Resources.MergedDictionaries.Add((ResourceDictionary)System.Windows.Markup.XamlReader.Load(stream));
                    Console.WriteLine($"Variant: {_variantFile}");
                }
            }
            return _app;
        }
    }

    public MainWindow Main
    {
        get
        {
            if (_main is null)
            {
                _ = App;
                _main = new MainWindow();
                PrepareOffscreen(_main, MainSize);
                _main.Show();
                Pump(1500);
            }
            return _main;
        }
    }

    // ── Running scenes ────────────────────────────────────────────────────────

    public void Run(Scene scene)
    {
        Console.WriteLine($"[{scene.Group}] {scene.Title}");
        var before = _results.Count;
        _watchdog.Arm(scene.Id, TimeSpan.FromSeconds(120));
        try
        {
            scene.Run(this, scene);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  ERROR {ex.GetType().Name}: {ex.Message}");
            _results.Add(new ShotResult
            {
                Id = scene.Id + "/error",
                Group = scene.Group,
                Scene = scene.Title,
                Variant = "Fehler beim Rendern",
                Error = ex.ToString(),
            });
        }
        finally
        {
            _watchdog.Disarm();
        }
        foreach (var unexpected in _watchdog.TakeUnexpected())
            _results.Add(new ShotResult
            {
                Id = scene.Id + "/unexpected-" + unexpected.Index,
                Group = scene.Group,
                Scene = scene.Title,
                Variant = "Unerwartete Meldung",
                File = MakeRelative(unexpected.File),
                Note = "Während der Szene erschien eine Windows-Meldung; sie wurde automatisch geschlossen.",
            });
        if (_results.Count == before)
            Console.WriteLine("  (no shots)");
    }

    /// <summary>Keeps the dispatcher running for a while so async loads and layout settle.</summary>
    public void Pump(int milliseconds)
    {
        var sw = Stopwatch.StartNew();
        do
        {
            var frame = new DispatcherFrame();
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => frame.Continue = false);
            Dispatcher.PushFrame(frame);
            if (sw.ElapsedMilliseconds < milliseconds) Thread.Sleep(30);
        }
        while (sw.ElapsedMilliseconds < milliseconds);
    }

    /// <summary>Navigates the main window like a click on the sidebar entry <c>Nav{name}</c>.</summary>
    public void Navigate(string navName, int settleMs = 800)
    {
        var main = Main;
        var method = typeof(MainWindow).GetMethod($"Nav{navName}_Click", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingMethodException(nameof(MainWindow), $"Nav{navName}_Click");
        // The handlers took MouseButtonEventArgs before the redesign, RoutedEventArgs after it.
        object args = method.GetParameters()[1].ParameterType == typeof(MouseButtonEventArgs)
            ? new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            : new RoutedEventArgs();
        method.Invoke(main, [main, args]);
        Pump(settleMs);
    }

    /// <summary>The page currently shown in the main window.</summary>
    public FrameworkElement CurrentPage
        => (Main.PageHost.Content as FrameworkElement) ?? throw new InvalidOperationException("No page shown");

    // ── Captures ──────────────────────────────────────────────────────────────

    /// <summary>The main window at its designed size, as the operator sees it after opening.</summary>
    public void CaptureMain(Scene scene, string variantId, string variant, string? note = null)
    {
        ResizeClient(Main, MainSize);
        Pump(400);
        Save(scene, variantId, variant, RenderRoot(Main, MainSize), note);
        A11yAudit.Run(_outDir, scene.Id + "/" + variantId, Main, Pump);
    }

    /// <summary>
    /// The main window with its open popups (InfoTip, flyouts) drawn on top. A popup is a window
    /// of its own, so a plain render of the main window would not show it.
    /// </summary>
    public void CaptureMainWithPopups(Scene scene, string variantId, string variant, string? note = null)
    {
        ResizeClient(Main, MainSize);
        Pump(400);
        var root = ClientRoot(Main);
        var image = RenderRoot(Main, MainSize);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawImage(image, new Rect(MainSize));
            foreach (var popup in Visuals.Descendants<System.Windows.Controls.Primitives.Popup>(root))
            {
                if (!popup.IsOpen || popup.Child is not FrameworkElement child) continue;
                var target = popup.PlacementTarget as FrameworkElement ?? popup;
                // Placement="Bottom": below the target, left edges aligned
                var at = target.TransformToAncestor(root)
                    .Transform(new Point(popup.HorizontalOffset, target.ActualHeight + popup.VerticalOffset));
                // Render the popup's own root (its window content), which starts exactly where
                // WPF places the popup window. A VisualBrush of the child would be offset by the
                // drop shadow's bounds and shift the popup sideways.
                if (PresentationSource.FromVisual(child)?.RootVisual is not FrameworkElement popupRoot
                    || popupRoot.ActualWidth < 1 || popupRoot.ActualHeight < 1) continue;
                const double scale = 2;
                var bmp = new RenderTargetBitmap(
                    (int)Math.Ceiling(popupRoot.ActualWidth * scale), (int)Math.Ceiling(popupRoot.ActualHeight * scale),
                    96 * scale, 96 * scale, PixelFormats.Pbgra32);
                bmp.Render(popupRoot);
                dc.DrawImage(bmp, new Rect(at.X, at.Y, popupRoot.ActualWidth, popupRoot.ActualHeight));
            }
        }
        Save(scene, variantId, variant, ToBitmap(visual, MainSize), note);
    }

    /// <summary>
    /// The main window stretched so the current page needs no scrolling: the whole page in one
    /// image, sidebar included. Skipped when the page fits anyway.
    /// </summary>
    public void CaptureMainFull(Scene scene, string variantId = "full", string variant = "Ganze Seite",
        bool fallbackToWindow = false)
    {
        var page = CurrentPage;
        ResizeClient(Main, MainSize);
        Pump(300);
        var scroller = Visuals.Descendants<ScrollViewer>(page)
            // the page's own scroller, not the inside of a list or grid (the Logs grid alone
            // would be thousands of rows tall)
            .Where(s => s.ScrollableHeight > 1 && s.ComputedVerticalScrollBarVisibility == Visibility.Visible
                        && s.TemplatedParent is not ItemsControl)
            .OrderByDescending(s => s.ActualHeight)
            .FirstOrDefault();
        if (scroller is null)
        {
            if (fallbackToWindow) Save(scene, variantId, variant, RenderRoot(Main, MainSize));
            return;
        }

        // Windows caps windows at about the screen height, so a long page cannot simply get a
        // taller window. Instead the page is scrolled one screen at a time and the pieces of its
        // scroll area are stacked; header and sidebar come from the first piece.
        var root = ClientRoot(Main);
        var area = scroller.TransformToAncestor(root).TransformBounds(new Rect(scroller.RenderSize));
        var viewport = scroller.ViewportHeight;
        var scrollable = Math.Min(scroller.ScrollableHeight, 15000);
        var total = new Size(root.ActualWidth, root.ActualHeight + scrollable);
        var background = Main.Background ?? Brushes.White;

        var pieces = new List<(double Offset, BitmapSource Image)>();
        for (var offset = 0.0; ; offset += viewport)
        {
            var o = Math.Min(offset, scrollable);
            scroller.ScrollToVerticalOffset(o);
            Pump(250);
            pieces.Add((scroller.VerticalOffset, RenderRoot(Main, null)));
            if (o >= scrollable) break;
        }
        scroller.ScrollToTop();

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(background, null, new Rect(total));
            var first = pieces[0].Image;
            var full = new Rect(0, 0, root.ActualWidth, root.ActualHeight);
            // everything above the scroll area bottom (header, sidebar, first screen of the page)
            dc.PushClip(new RectangleGeometry(new Rect(0, 0, full.Width, area.Bottom)));
            dc.DrawImage(first, full);
            dc.Pop();
            // each further screen of the scroll area, at its place in the long page
            foreach (var (o, image) in pieces.Skip(1))
            {
                dc.PushClip(new RectangleGeometry(new Rect(area.Left, area.Top + o, area.Width, area.Height)));
                dc.DrawImage(image, new Rect(0, o, full.Width, full.Height));
                dc.Pop();
            }
            // whatever sits below the scroll area (status bar, buttons) at the very bottom
            var last = pieces[^1];
            dc.PushClip(new RectangleGeometry(new Rect(area.Left, area.Bottom + scrollable, area.Width, full.Height - area.Bottom)));
            dc.DrawImage(last.Image, new Rect(0, scrollable, full.Width, full.Height));
            dc.Pop();
        }
        Save(scene, variantId, variant, ToBitmap(visual, total),
            $"Seite in {pieces.Count} Schritten gescrollt und zusammengesetzt; Kopfzeile und Seitenleiste aus dem ersten Bild.");
    }

    /// <summary>
    /// Shows a dialog off screen, waits for it to load, renders it and closes it again.
    /// <paramref name="prepare"/> runs after Loaded, e.g. to type into a field.
    /// </summary>
    public void CaptureDialog(Scene scene, Window dialog, string variantId = "default", string variant = "Standard",
        Action<Window>? prepare = null, int settleMs = 600, string? note = null, bool dryRun = false)
    {
        _ = App;
        // A ContentDialog lies over its owner: give it the main window, as in the app.
        var overMain = dialog is GraphMailer.ConfigTool.Controls.ContentDialogWindow;
        if (overMain)
        {
            ResizeClient(Main, MainSize);
            Pump(200);
            dialog.Owner = Main;
        }
        PrepareOffscreen(dialog, null);
        _watchdog.Owned.Add(dialog);
        dialog.Show();
        try
        {
            Pump(settleMs);
            if (prepare is not null) { prepare(dialog); Pump(400); }
            if (dryRun) return;
            Save(scene, variantId, variant, overMain ? RenderOverMain(dialog) : RenderWithCaption(dialog), note);
            A11yAudit.Run(_outDir, scene.Id + "/" + variantId, dialog, Pump);
        }
        finally
        {
            dialog.Close();
            Pump(100);
        }
    }

    /// <summary>
    /// For windows whose Loaded handler would start real work (the Entra setup wizard signs in):
    /// moves the window's content into an inert host window, so the layout is rendered exactly
    /// but no handler runs.
    /// </summary>
    public void CaptureDetached(Scene scene, Window source, string variantId = "default", string variant = "Standard",
        string? note = null)
    {
        _ = App;
        var content = source.Content as UIElement ?? throw new InvalidOperationException("Window has no content");
        source.Content = null;
        var host = new Window
        {
            Title = source.Title,
            Width = source.Width,
            Height = source.Height,
            SizeToContent = source.SizeToContent,
            Background = source.Background,
            Resources = source.Resources,
            Content = content,
        };
        CaptureDialog(scene, host, variantId, variant, note: note);
    }

    /// <summary>
    /// Shows a real Windows message box (MessageBox.Show, as the ConfigTool does today), captures it
    /// with PrintWindow and clicks its default button.
    /// </summary>
    public void CaptureNativeMessageBox(Scene scene, string text, string caption,
        MessageBoxButton buttons, MessageBoxImage icon, string? note = null)
    {
        _ = App;
        var file = Path.Combine(_outDir, FileName(scene.Id, "default"));
        _watchdog.ExpectMessageBox(file);
        MessageBox.Show(text, caption, buttons, icon);
        var captured = _watchdog.TakeExpected();
        var result = NewResult(scene, "default", "Standard", note);
        if (captured is { } png)
        {
            result.File = MakeRelative(png.File);
            result.Width = png.Width;
            result.Height = png.Height;
        }
        else
        {
            result.Error = "Die Windows-Meldung konnte nicht aufgenommen werden (PrintWindow lieferte kein Bild).";
        }
        _results.Add(result);
    }

    /// <summary>Records a scene that exists but cannot be rendered yet, so it shows up as a gap.</summary>
    public void Placeholder(Scene scene, string reason)
    {
        var r = NewResult(scene, "default", "Standard", null);
        r.Error = reason;
        _results.Add(r);
    }

    public void Save(Scene scene, string variantId, string variant, BitmapSource image, string? note = null)
    {
        var name = FileName(scene.Id, variantId);
        var path = Path.Combine(_outDir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using (var fs = File.Create(path)) encoder.Save(fs);

        var result = NewResult(scene, variantId, variant, note);
        result.File = name.Replace('\\', '/');
        result.Width = image.PixelWidth;
        result.Height = image.PixelHeight;
        _results.Add(result);
        Console.WriteLine($"  {variant}: {image.PixelWidth}x{image.PixelHeight}");
    }

    private static ShotResult NewResult(Scene scene, string variantId, string variant, string? note) => new()
    {
        Id = scene.Id + "/" + variantId,
        Group = scene.Group,
        Scene = scene.Title,
        Variant = variant,
        Note = note,
    };

    private static string FileName(string sceneId, string variantId)
        => Path.Combine(sceneId.Replace('/', Path.DirectorySeparatorChar), variantId + ".png");

    private string MakeRelative(string file) => Path.GetRelativePath(_outDir, file).Replace('\\', '/');

    // ── Rendering ─────────────────────────────────────────────────────────────

    private BitmapSource RenderRoot(Window window) => RenderRoot(window, null);

    /// <summary>
    /// Renders the window content as laid out; warns when Windows kept the window smaller than
    /// <paramref name="target"/>.
    /// </summary>
    private BitmapSource RenderRoot(Window window, Size? target)
    {
        var root = ClientRoot(window);
        var size = new Size(root.ActualWidth, root.ActualHeight);
        if (target is { } t && (Math.Abs(t.Width - size.Width) > 1 || Math.Abs(t.Height - size.Height) > 1))
            Console.WriteLine($"    WARNING content is {size.Width:0}x{size.Height:0}, wanted {t.Width:0}x{t.Height:0}");
        return RenderElement(root, size, window.Background ?? Brushes.White);
    }

    /// <summary>
    /// Dialog content plus a neutral stand-in for the title bar (WPF renders only the client area);
    /// the stand-in is drawn the same way before and after, so it never shows up as a difference.
    /// </summary>
    /// <summary>The main window with a ContentDialog (smoke layer + card) drawn over it.</summary>
    private BitmapSource RenderOverMain(Window dialog)
    {
        var main = RenderRoot(Main, MainSize);
        var root = ClientRoot(dialog);
        var size = new Size(root.ActualWidth, root.ActualHeight);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawImage(main, new Rect(MainSize));
            dc.DrawRectangle(Brush(root, size), null, new Rect(size));
        }
        return ToBitmap(visual, MainSize);
    }

    private BitmapSource RenderWithCaption(Window window)
    {
        const double captionHeight = 32;
        var root = ClientRoot(window);
        var size = new Size(Math.Ceiling(root.ActualWidth), Math.Ceiling(root.ActualHeight));
        var total = new Size(size.Width, size.Height + captionHeight);

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xF3, 0xF3, 0xF3)), null, new Rect(0, 0, total.Width, captionHeight));
            var title = new FormattedText(window.Title ?? "", System.Globalization.CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight, new Typeface("Segoe UI"), 12, Brushes.Black, 96 * _scale / 96);
            dc.DrawText(title, new Point(12, (captionHeight - title.Height) / 2));
            var close = new FormattedText("✕", System.Globalization.CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight, new Typeface("Segoe UI Symbol"), 11, Brushes.Black, 96 * _scale / 96);
            dc.DrawText(close, new Point(total.Width - 30, (captionHeight - close.Height) / 2));
            dc.DrawRectangle(window.Background ?? SystemColors.WindowBrush, null, new Rect(0, captionHeight, size.Width, size.Height));
            dc.DrawRectangle(Brush(root, size), null, new Rect(0, captionHeight, size.Width, size.Height));
            dc.DrawRectangle(null, new Pen(new SolidColorBrush(Color.FromRgb(0xAA, 0xAA, 0xAA)), 1), new Rect(0.5, 0.5, total.Width - 1, total.Height - 1));
        }
        return ToBitmap(visual, total);
    }

    /// <summary>
    /// The window's template root, which covers the whole client area. Rendering the Content
    /// instead would lose its margin (the brush aligns the drawn bounds, not the layout slot).
    /// </summary>
    private static FrameworkElement ClientRoot(Window window)
        => VisualTreeHelper.GetChildrenCount(window) > 0 && VisualTreeHelper.GetChild(window, 0) is FrameworkElement fe
            ? fe
            : (FrameworkElement)window.Content;

    private BitmapSource RenderElement(FrameworkElement element, Size size, Brush background)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(background, null, new Rect(size));
            dc.DrawRectangle(Brush(element, size), null, new Rect(size));
        }
        return ToBitmap(visual, size);
    }

    private static VisualBrush Brush(Visual element, Size size) => new(element)
    {
        Stretch = Stretch.None,
        AlignmentX = AlignmentX.Left,
        AlignmentY = AlignmentY.Top,
        ViewboxUnits = BrushMappingMode.Absolute,
        Viewbox = new Rect(size),
    };

    private BitmapSource ToBitmap(Visual visual, Size size)
    {
        var bmp = new RenderTargetBitmap(
            (int)Math.Ceiling(size.Width * _scale), (int)Math.Ceiling(size.Height * _scale),
            96 * _scale, 96 * _scale, PixelFormats.Pbgra32);
        bmp.Render(visual);
        bmp.Freeze();
        return bmp;
    }

    // ── Window placement ──────────────────────────────────────────────────────

    /// <summary>
    /// Puts the window off screen and lifts Windows' "no larger than the screen" limit, so the
    /// 1180×860 main window (and the stretched full-page variant) keep their size on the CI
    /// runner's small virtual screen instead of being squeezed.
    /// </summary>
    private static void PrepareOffscreen(Window window, Size? clientSize)
    {
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -30000;
        window.Top = -30000;
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        var hwnd = new WindowInteropHelper(window).EnsureHandle();
        HwndSource.FromHwnd(hwnd)!.AddHook(LiftSizeLimit);
        if (clientSize is { } s)
        {
            // Without a sizing border and caption Windows does not cap the window to the screen
            // (WM_GETMINMAXINFO only applies to resizable frames), and the client area is the
            // whole window — the content gets exactly the size asked for.
            window.WindowStyle = WindowStyle.None;
            window.ResizeMode = ResizeMode.NoResize;
            window.MinWidth = 0;
            window.MinHeight = 0;
            window.MaxWidth = double.PositiveInfinity;
            window.MaxHeight = double.PositiveInfinity;
            window.Width = s.Width;
            window.Height = s.Height;
        }
    }

    /// <summary>Sets the window size so its client area (the WPF content) is exactly <paramref name="client"/>.</summary>
    private static void ResizeClient(Window window, Size client)
    {
        window.WindowState = WindowState.Normal;
        window.MinWidth = 0;
        window.MinHeight = 0;
        window.MaxWidth = double.PositiveInfinity;
        window.MaxHeight = double.PositiveInfinity;
        var root = (FrameworkElement)window.Content;
        root.UpdateLayout();
        var chromeW = window.ActualWidth - root.ActualWidth;
        var chromeH = window.ActualHeight - root.ActualHeight;
        if (chromeW < 0 || chromeW > 100) chromeW = 16;
        if (chromeH < 0 || chromeH > 150) chromeH = 39;
        window.Width = client.Width + chromeW;
        window.Height = client.Height + chromeH;
        window.UpdateLayout();
    }

    private const int WM_GETMINMAXINFO = 0x0024;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize;
    }

    private static IntPtr LiftSizeLimit(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_GETMINMAXINFO)
        {
            var info = Marshal.PtrToStructure<MINMAXINFO>(lParam);
            info.MaxTrackSize = new POINT { X = 20000, Y = 30000 };
            info.MaxSize = info.MaxTrackSize;
            Marshal.StructureToPtr(info, lParam, false);
            handled = true;
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        // The main window stays open: closing it could ask about unsaved changes, and the
        // process ends right after anyway.
        _watchdog.Dispose();
    }
}

internal static class Visuals
{
    public static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) yield return t;
            foreach (var d in Descendants<T>(child)) yield return d;
        }
    }
}
