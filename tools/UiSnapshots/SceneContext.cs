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
    /// <summary>The ConfigTool's designed start size (MainWindow.xaml).</summary>
    public static readonly Size MainSize = new(1180, 860);

    private readonly string _outDir;
    private readonly double _scale;
    private readonly List<ShotResult> _results;
    private readonly DialogWatchdog _watchdog;
    private App? _app;
    private MainWindow? _main;

    public SceneContext(string outDir, double scale, List<ShotResult> results)
    {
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
        method.Invoke(main, [main, new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)]);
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

        // The window may be shorter than designed (screen cap, see RenderRoot): what it lacks
        // is already part of ScrollableHeight.
        var shortfall = MainSize.Height - ((FrameworkElement)Main.Content).ActualHeight;
        var extra = Math.Min(scroller.ScrollableHeight - Math.Max(0, shortfall), 12000);
        if (extra < 2)
        {
            if (fallbackToWindow) Save(scene, variantId, variant, RenderRoot(Main, MainSize));
            return;
        }
        var full = new Size(MainSize.Width, MainSize.Height + extra);
        ResizeClient(Main, full);
        Pump(600);
        Save(scene, variantId, variant, RenderRoot(Main, full), "Fenster so hoch gezogen, dass die Seite ohne Scrollen passt.");
        ResizeClient(Main, MainSize);
        Pump(300);
    }

    /// <summary>
    /// Shows a dialog off screen, waits for it to load, renders it and closes it again.
    /// <paramref name="prepare"/> runs after Loaded, e.g. to type into a field.
    /// </summary>
    public void CaptureDialog(Scene scene, Window dialog, string variantId = "default", string variant = "Standard",
        Action<Window>? prepare = null, int settleMs = 600, string? note = null, bool dryRun = false)
    {
        _ = App;
        PrepareOffscreen(dialog, null);
        dialog.Show();
        try
        {
            Pump(settleMs);
            if (prepare is not null) { prepare(dialog); Pump(400); }
            if (dryRun) return;
            Save(scene, variantId, variant, RenderWithCaption(dialog), note);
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
    /// Renders the window content at <paramref name="target"/> (default: as laid out). When
    /// Windows kept the window smaller than asked — the CI runner's screen is small and Windows
    /// caps window sizes to it — the content is briefly taken out of the window and laid out at
    /// the target size on its own, which gives the same layout without the cap.
    /// </summary>
    private BitmapSource RenderRoot(Window window, Size? target)
    {
        var root = (FrameworkElement)window.Content;
        var size = target ?? new Size(root.ActualWidth, root.ActualHeight);
        var background = window.Background ?? Brushes.White;
        if (Math.Abs(root.ActualWidth - size.Width) < 1 && Math.Abs(root.ActualHeight - size.Height) < 1)
            return RenderElement(root, size, background);

        Console.WriteLine($"    window content {root.ActualWidth:0}x{root.ActualHeight:0}, wanted {size.Width:0}x{size.Height:0} — laying out detached");
        window.Content = null;
        try
        {
            for (var pass = 0; pass < 3; pass++)
            {
                root.Measure(size);
                root.Arrange(new Rect(size));
                root.UpdateLayout();
                Pump(250);   // size-dependent drawing (charts) reacts to SizeChanged
            }
            Console.WriteLine($"    detached layout {root.ActualWidth:0}x{root.ActualHeight:0}");
            return RenderElement(root, size, background);
        }
        finally
        {
            window.Content = root;
            Pump(300);
        }
    }

    /// <summary>
    /// Dialog content plus a neutral stand-in for the title bar (WPF renders only the client area);
    /// the stand-in is drawn the same way before and after, so it never shows up as a difference.
    /// </summary>
    private BitmapSource RenderWithCaption(Window window)
    {
        const double captionHeight = 32;
        var root = (FrameworkElement)window.Content;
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
