using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace GraphMailer.UiSnapshots;

/// <summary>
/// Accessibility audit (analysis only, UISNAPSHOT_A11Y=1): after a shot, dumps what a screen
/// reader sees (UI Automation peers: control type, name, help text, keyboard focusable) and the
/// Tab order of the window into a11y.jsonl next to the images.
/// </summary>
internal static class A11yAudit
{
    public static bool Enabled => Environment.GetEnvironmentVariable("UISNAPSHOT_A11Y") == "1";

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static void Run(string outDir, string shotId, Window window, Action<int> pump)
    {
        if (!Enabled) return;
        var file = Path.Combine(outDir, "a11y.jsonl");
        try
        {
            var nodes = new List<object>();
            var root = UIElementAutomationPeer.CreatePeerForElement(window);
            if (root is not null) Walk(root, 0, nodes);
            var tab = TabOrder(window, pump);
            var line = JsonSerializer.Serialize(new { shot = shotId, nodes, tab }, Json);
            File.AppendAllText(file, line + "\n");
        }
        catch (Exception ex)
        {
            File.AppendAllText(file, JsonSerializer.Serialize(new { shot = shotId, error = ex.ToString() }, Json) + "\n");
        }
    }

    private static void Walk(AutomationPeer peer, int depth, List<object> nodes)
    {
        if (nodes.Count > 4000 || depth > 60) return;
        string? Try(Func<string?> f) { try { return f(); } catch { return null; } }
        var owner = (peer as UIElementAutomationPeer)?.Owner as FrameworkElement;
        nodes.Add(new
        {
            d = depth,
            type = Try(() => peer.GetAutomationControlType().ToString()),
            cls = Try(peer.GetClassName),
            el = owner?.GetType().Name,
            xname = owner?.Name,
            name = Try(peer.GetName),
            help = Try(peer.GetHelpText),
            aid = Try(peer.GetAutomationId),
            focusable = Try(() => peer.IsKeyboardFocusable().ToString()),
            enabled = Try(() => peer.IsEnabled().ToString()),
            offscreen = Try(() => peer.IsOffscreen().ToString()),
            content = Try(() => peer.IsContentElement().ToString()),
            tip = owner?.ToolTip as string,
            labeledBy = Try(() => peer.GetLabeledBy()?.GetName()),
            live = owner is null ? null : AutomationProperties.GetLiveSetting(owner).ToString(),
            prop = owner is null ? null : AutomationProperties.GetName(owner),
            computed = owner is System.Windows.Controls.Control ctl ? Try(() => GraphMailer.ConfigTool.Helpers.AccessibleNames.ComputeName(ctl)) : null,
            loaded = owner?.IsLoaded.ToString(),
            seen = owner?.GetValue(GraphMailer.ConfigTool.Helpers.AccessibleNames.SeenProperty).ToString(),
        });
        List<AutomationPeer>? children = null;
        try { children = peer.GetChildren(); } catch { }
        if (children is null) return;
        foreach (var c in children) Walk(c, depth + 1, nodes);
    }

    /// <summary>
    /// Walks the Tab order the way KeyboardNavigation does (its internal GetNextTab), from the
    /// window itself, until it comes back round. Works without keyboard focus, so it does not
    /// depend on the off-screen window being active.
    /// </summary>
    private static List<object> TabOrder(Window window, Action<int> pump)
    {
        var list = new List<object>();
        var kn = typeof(KeyboardNavigation);
        var current = kn.GetProperty("Current", BindingFlags.Static | BindingFlags.NonPublic)?.GetValue(null);
        var getNext = kn.GetMethod("GetNextTab", BindingFlags.Instance | BindingFlags.NonPublic,
            [typeof(DependencyObject), typeof(DependencyObject), typeof(bool)]);
        if (current is null || getNext is null)
        {
            list.Add(new { error = "KeyboardNavigation.GetNextTab not found" });
            return list;
        }
        // As KeyboardNavigation.Navigate does: each step starts in the group of the current
        // element, so Once/Contained/Cycle groups behave as they do for the Tab key.
        var groupParent = kn.GetMethod("GetGroupParent", BindingFlags.Instance | BindingFlags.NonPublic,
            [typeof(DependencyObject), typeof(bool)]);
        DependencyObject? e = null;
        var seen = new HashSet<DependencyObject>();
        for (var i = 0; i < 400; i++)
        {
            var container = e is null || groupParent is null
                ? window
                : (DependencyObject?)groupParent.Invoke(current, [e, true]) ?? window;
            e = (DependencyObject?)getNext.Invoke(current, [e ?? window, container, false]);
            if (e is null || !seen.Add(e)) break;
            var fe = e as FrameworkElement;
            var peer = e is UIElement ue ? UIElementAutomationPeer.CreatePeerForElement(ue) : null;
            Rect? box = null;
            try
            {
                if (fe is not null && fe.IsVisible)
                    box = fe.TransformToAncestor((Visual)window.Content).TransformBounds(new Rect(fe.RenderSize));
            }
            catch { }
            string? name = null;
            try { name = peer?.GetName(); } catch { }
            list.Add(new
            {
                el = e.GetType().Name,
                xname = fe?.Name,
                style = StyleKey(fe),
                name,
                tip = fe?.ToolTip as string,
                text = (fe as ContentControl)?.Content as string ?? (fe as TextBox)?.Text,
                x = box?.X, y = box?.Y, w = box?.Width, h = box?.Height,
                visible = fe?.IsVisible,
            });
        }
        return list;
    }

    private static string? StyleKey(FrameworkElement? fe)
    {
        if (fe?.Style is null) return null;
        foreach (var dict in Enumerate(Application.Current?.Resources))
            foreach (var key in dict.Keys)
                if (ReferenceEquals(dict[key], fe.Style)) return key is string s ? s : key.ToString();
        return null;
    }

    private static IEnumerable<ResourceDictionary> Enumerate(ResourceDictionary? d)
    {
        if (d is null) yield break;
        yield return d;
        foreach (var m in d.MergedDictionaries)
            foreach (var x in Enumerate(m)) yield return x;
    }
}
