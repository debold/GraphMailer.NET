using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace GraphMailer.UiSnapshots;

/// <summary>
/// Background thread that watches for Windows message boxes (window class #32770) in this process.
/// An expected one (a message box scene) is captured with PrintWindow and closed; an unexpected one
/// (page code that asked something while loading) is captured, recorded and closed too, so a
/// render run never hangs on a modal box nobody can click on the CI runner. A scene that takes far
/// too long gets its extra windows closed, which ends a stuck ShowDialog.
/// </summary>
internal sealed class DialogWatchdog : IDisposable
{
    internal readonly record struct Png(string File, int Width, int Height);

    private readonly string _unexpectedDir;
    private readonly Thread _thread;
    private readonly Dispatcher _uiDispatcher = Dispatcher.CurrentDispatcher;
    private readonly uint _pid = (uint)Environment.ProcessId;
    private readonly object _gate = new();
    private volatile bool _stop;

    private string? _expectedFile;
    private Png? _expectedResult;
    private readonly List<(int Index, string File)> _unexpected = [];
    private int _unexpectedCount;
    private string _sceneId = "";
    private DateTime _deadline = DateTime.MaxValue;
    private readonly HashSet<IntPtr> _handled = [];

    public double Scale { get; set; } = 1.5;

    /// <summary>Windows a scene shows on purpose (UI thread only); any other app message dialog gets closed.</summary>
    public HashSet<Window> Owned { get; } = [];
    private int _appDialogCheckPending;

    public DialogWatchdog(string unexpectedDir)
    {
        _unexpectedDir = unexpectedDir;
        _thread = new Thread(Loop) { IsBackground = true, Name = "DialogWatchdog" };
        _thread.Start();
    }

    public void Arm(string sceneId, TimeSpan timeout)
    {
        lock (_gate) { _sceneId = sceneId; _deadline = DateTime.UtcNow + timeout; }
    }

    public void Disarm()
    {
        lock (_gate) { _deadline = DateTime.MaxValue; }
    }

    public void ExpectMessageBox(string file)
    {
        lock (_gate) { _expectedFile = file; _expectedResult = null; }
    }

    public Png? TakeExpected()
    {
        lock (_gate)
        {
            var r = _expectedResult;
            _expectedFile = null;
            _expectedResult = null;
            return r;
        }
    }

    public List<(int Index, string File)> TakeUnexpected()
    {
        lock (_gate)
        {
            var list = _unexpected.ToList();
            _unexpected.Clear();
            return list;
        }
    }

    private void Loop()
    {
        while (!_stop)
        {
            Thread.Sleep(150);
            try { Tick(); }
            catch (Exception ex) { Console.WriteLine($"  watchdog: {ex.Message}"); }
        }
    }

    private void Tick()
    {
        foreach (var hwnd in FindMessageBoxes())
        {
            if (_handled.Contains(hwnd)) continue;
            Thread.Sleep(400);   // let it paint
            _handled.Add(hwnd);

            string? expected;
            lock (_gate) expected = _expectedFile;

            if (expected is not null)
            {
                var png = Capture(hwnd, expected);
                lock (_gate) _expectedResult = png;
            }
            else
            {
                int index;
                string scene;
                lock (_gate) { index = ++_unexpectedCount; scene = _sceneId; }
                var file = Path.Combine(_unexpectedDir, $"{scene.Replace('/', '_')}-{index}.png");
                Console.WriteLine($"  unexpected message box: \"{GetText(hwnd)}\"");
                if (Capture(hwnd, file) is not null)
                    lock (_gate) _unexpected.Add((index, file));
            }
            Dismiss(hwnd);
        }

        // The app's own message dialog (a WPF window, not #32770): close any that a scene did not
        // open on purpose, as the user would with Esc, so a ShowDialog() never blocks the run.
        if (Interlocked.Exchange(ref _appDialogCheckPending, 1) == 0)
            _uiDispatcher.BeginInvoke(() =>
            {
                try
                {
                    foreach (Window w in Application.Current?.Windows ?? new WindowCollection())
                        if (w is GraphMailer.ConfigTool.Views.MessageDialog { IsVisible: true } d && !Owned.Contains(d))
                        {
                            Console.WriteLine($"  unexpected message dialog: \"{d.Title}\" closed");
                            d.Close();
                        }
                }
                finally { Interlocked.Exchange(ref _appDialogCheckPending, 0); }
            });

        DateTime deadline;
        string sceneId;
        lock (_gate) { deadline = _deadline; sceneId = _sceneId; }
        if (DateTime.UtcNow > deadline)
        {
            Console.WriteLine($"  watchdog: scene {sceneId} timed out — closing its windows");
            lock (_gate) _deadline = DateTime.UtcNow.AddSeconds(30);
            _uiDispatcher.BeginInvoke(() =>
            {
                foreach (Window w in Application.Current?.Windows ?? new WindowCollection())
                    if (w is not GraphMailer.ConfigTool.MainWindow)
                        try { w.Close(); } catch { /* best effort */ }
            });
        }
    }

    private Png? Capture(IntPtr hwnd, string file)
    {
        if (!GetWindowRect(hwnd, out var rect)) return null;
        var w = rect.Right - rect.Left;
        var h = rect.Bottom - rect.Top;
        if (w <= 0 || h <= 0) return null;

        var screenDc = GetDC(IntPtr.Zero);
        var memDc = CreateCompatibleDC(screenDc);
        var bmp = CreateCompatibleBitmap(screenDc, w, h);
        var old = SelectObject(memDc, bmp);
        try
        {
            if (!PrintWindow(hwnd, memDc, PW_RENDERFULLCONTENT)) return null;
            SelectObject(memDc, old);
            BitmapSource source = Imaging.CreateBitmapSourceFromHBitmap(bmp, IntPtr.Zero, Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            if (IsBlank(source)) return null;
            if (Math.Abs(Scale - 1) > 0.01)
                source = new TransformedBitmap(source, new ScaleTransform(Scale, Scale));
            source.Freeze();

            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using (var fs = File.Create(file)) encoder.Save(fs);
            return new Png(file, source.PixelWidth, source.PixelHeight);
        }
        finally
        {
            DeleteObject(bmp);
            DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private static bool IsBlank(BitmapSource source)
    {
        var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var stride = converted.PixelWidth * 4;
        var pixels = new byte[stride * converted.PixelHeight];
        converted.CopyPixels(pixels, stride, 0);
        for (var i = 4; i < pixels.Length; i += 4)
            if (pixels[i] != pixels[0] || pixels[i + 1] != pixels[1] || pixels[i + 2] != pixels[2])
                return false;
        return true;
    }

    /// <summary>Answers the box with its most harmless button: Cancel, else No, else OK.</summary>
    private static void Dismiss(IntPtr hwnd)
    {
        foreach (var id in new[] { IDCANCEL, IDNO, IDOK })
        {
            if (GetDlgItem(hwnd, id) != IntPtr.Zero)
            {
                PostMessage(hwnd, WM_COMMAND, (IntPtr)id, IntPtr.Zero);
                return;
            }
        }
        PostMessage(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
    }

    private List<IntPtr> FindMessageBoxes()
    {
        var found = new List<IntPtr>();
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == _pid && IsWindowVisible(hwnd))
            {
                var cls = new StringBuilder(64);
                GetClassName(hwnd, cls, cls.Capacity);
                if (cls.ToString() == "#32770") found.Add(hwnd);
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    private static string GetText(IntPtr hwnd)
    {
        var sb = new StringBuilder(256);
        GetWindowText(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    public void Dispose()
    {
        _stop = true;
        _thread.Join(1000);
    }

    // ── Win32 ─────────────────────────────────────────────────────────────────

    private const uint PW_RENDERFULLCONTENT = 2;
    private const int WM_COMMAND = 0x0111;
    private const int WM_CLOSE = 0x0010;
    private const int IDOK = 1, IDCANCEL = 2, IDNO = 7;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder sb, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder sb, int max);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
    [DllImport("user32.dll")] private static extern IntPtr GetDlgItem(IntPtr hwnd, int id);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int w, int h);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
}
