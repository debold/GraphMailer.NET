using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using GraphMailer.ConfigTool.Controls;

namespace GraphMailer.ConfigTool.Helpers;

/// <summary>
/// Gives every control a name for screen readers (UI Automation) from what the window already
/// shows, so the views need no AutomationProperties of their own:
/// <list type="bullet">
///   <item>Buttons whose content is an icon plus text (navigation entries, command bar buttons,
///   expander headers) take that text, plus the tooltips of visible markers such as the red
///   "needs attention" dot; icon-only buttons take their tooltip.</item>
///   <item>Input fields take the header of their <see cref="SettingsCard"/>, else the label
///   placed right before them (the dialog layout "label above field"), else their
///   placeholder; the card description or the placeholder becomes the help text.</item>
///   <item>Buttons with a generic text inside a card ("Open", "Resolve") get the card header
///   added: "Open: Release notes".</item>
///   <item>Elements with a <see cref="AutomationProperties.LiveSettingProperty"/> (error texts,
///   the save bar) are announced when they appear or their text changes.</item>
/// </list>
/// An explicit AutomationProperties.Name in XAML always wins. Names are refreshed when an
/// element loads and when it gets keyboard focus, so counts in badges are current.
/// </summary>
internal static class AccessibleNames
{
    private static bool _registered;

    /// <summary>Hooks the class handlers once per process (App constructor).</summary>
    public static void Register()
    {
        if (_registered) return;
        _registered = true;
        ListKeyboard.Register();
        // WPF raises Loaded only on elements that have an instance Loaded handler (or one in their
        // style/template), so a class handler for Loaded misses most controls. SizeChanged is
        // raised for every element on its first layout, so it is the hook; Loaded stays for
        // elements that are re-attached without changing size.
        foreach (var type in new[] { typeof(Control), typeof(TextBlock) })
        {
            EventManager.RegisterClassHandler(type, FrameworkElement.SizeChangedEvent, new SizeChangedEventHandler((s, _) => OnShown(s)));
            EventManager.RegisterClassHandler(type, FrameworkElement.LoadedEvent, new RoutedEventHandler((s, _) => OnShown(s)));
        }
        EventManager.RegisterClassHandler(typeof(Control), UIElement.GotKeyboardFocusEvent,
            new System.Windows.Input.KeyboardFocusChangedEventHandler((s, _) =>
            {
                Apply(s as Control);
                // A row's texts change when an edit ends (the focus goes back to the cell while
                // the editor is still shown): name the row again once the cell shows its text.
                if (s is DataGridRow row)
                    row.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle, () => Apply(row));
            }));
    }

    private static readonly DependencyProperty AutoNameProperty = DependencyProperty.RegisterAttached(
        "AutoName", typeof(string), typeof(AccessibleNames), new PropertyMetadata(null));

    private static readonly DependencyProperty AutoHelpProperty = DependencyProperty.RegisterAttached(
        "AutoHelp", typeof(string), typeof(AccessibleNames), new PropertyMetadata(null));

    private static readonly DependencyProperty VisibleHookedProperty = DependencyProperty.RegisterAttached(
        "VisibleHooked", typeof(bool), typeof(AccessibleNames), new PropertyMetadata(false));

    /// <summary>Set once the control has been named on its first layout (read by the A11y audit).</summary>
    internal static readonly DependencyProperty SeenProperty = DependencyProperty.RegisterAttached(
        "Seen", typeof(bool), typeof(AccessibleNames), new PropertyMetadata(false));

    private static readonly DependencyProperty LiveHookedProperty = DependencyProperty.RegisterAttached(
        "LiveHooked", typeof(bool), typeof(AccessibleNames), new PropertyMetadata(false));

    private static void OnShown(object sender)
    {
        // Both events are direct, so sender is the element itself.
        if (sender is Control control)
        {
            if ((bool)control.GetValue(SeenProperty)) return;   // later changes: IsVisibleChanged, focus
            control.SetValue(SeenProperty, true);
            Apply(control);
            // Texts, tooltips and visibility often settle after Loaded (navigation labels, code
            // that sets a tooltip): name again once layout is done and whenever it shows.
            control.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle, () => Apply(control));
            if (!(bool)control.GetValue(VisibleHookedProperty))
            {
                control.SetValue(VisibleHookedProperty, true);
                control.IsVisibleChanged += (_, args) => { if ((bool)args.NewValue) Apply(control); };
                // A table row is recycled for other items while scrolling: name it again.
                if (control is DataGridRow row)
                    row.DataContextChanged += (_, _) =>
                        row.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle, () =>
                        {
                            Apply(row);
                            foreach (var cell in VisualTreeWalk.Descendants<DataGridCell>(row)) Apply(cell);
                        });
            }
        }
        if (sender is FrameworkElement fe && AutomationProperties.GetLiveSetting(fe) != AutomationLiveSetting.Off)
            HookLive(fe);
    }

    // ── Names ──────────────────────────────────────────────────────────────────

    internal static void Apply(Control? control)
    {
        if (control is null) return;
        var name = ComputeName(control);
        SetIfOwned(control, AutomationProperties.NameProperty, AutoNameProperty, name);
        var help = ComputeHelp(control);
        SetIfOwned(control, AutomationProperties.HelpTextProperty, AutoHelpProperty, help);
    }

    /// <summary>
    /// Sets the automation property only while it is empty or still holds the value this class
    /// set before, so a name written in XAML (or by a view) is never overwritten.
    /// </summary>
    private static void SetIfOwned(DependencyObject d, DependencyProperty property, DependencyProperty marker, string? value)
    {
        var current = (string?)d.GetValue(property);
        var ours = (string?)d.GetValue(marker);
        if (!string.IsNullOrEmpty(current) && current != ours) return;
        if (string.IsNullOrWhiteSpace(value))
        {
            if (ours is not null) { d.ClearValue(property); d.ClearValue(marker); }
            return;
        }
        if (current == value) return;
        d.SetValue(property, value);
        d.SetValue(marker, value);
    }

    internal static string? ComputeName(Control control)
    {
        switch (control)
        {
            case DataGridRow row:
                return RowText(row);
            case DataGridCell cell:
                // A text column's cell (a TextBlock, or the TextBox while editing) names itself,
                // and its text changes with an edit. A template cell (a badge, a switch, the
                // selection box) has no name of its own: WPF would read "item, column display
                // index". It gets its visible text, else its column's name.
                if (cell.Column is not DataGridTemplateColumn) return null;
                return NullIfEmpty(VisibleText(cell))
                    ?? cell.Column.Header as string
                    ?? (VisualTreeWalk.Descendants<CheckBox>(cell).Any() ? "Selected"
                        : VisualTreeWalk.Descendants<ButtonBase>(cell).Any() ? "Actions" : null);
            case DataGrid grid when LabelFor(grid) is null:
                // A list in an expander: the expander's card header ("Allowed attachments").
                return VisualTreeWalk.Ancestor<Expander>(grid) is { Header: SettingsCard headerCard }
                    ? HeaderText(headerCard)
                    : null;
            case TextBoxBase box when GridCellLabel(box) is { } cellLabel:
                return cellLabel;   // the editor of an editable cell
            case AppBarButton bar:
                return string.IsNullOrWhiteSpace(bar.Label) ? ToolTipText(bar) : bar.Label;
            case CheckBox box when box.Content is null:
                return GridCellLabel(box) ?? LabelFor(box);   // a ToggleSwitch: named by its card or row text
            case ButtonBase button:
            {
                var own = button.Content as string;
                if (IsGlyph(own))
                {
                    // An icon-font glyph is no name. The Fluent TextBox's clear button is one.
                    var tip = ToolTipText(button);
                    return tip ?? (button.TemplatedParent is TextBoxBase ? "Clear" : null);
                }
                if (string.IsNullOrWhiteSpace(own))
                {
                    // An expander header shows a whole card: its header is the name.
                    if (button is ToggleButton && VisualTreeWalk.Descendants<SettingsCard>(button).FirstOrDefault() is { } inner
                        && HeaderText(inner) is { } innerHeader)
                        return innerHeader;
                    var text = CountLast(VisibleText(button));
                    return string.IsNullOrWhiteSpace(text) ? ToolTipText(button) : text;
                }
                // "Open", "Resolve", "Browse…" in a card: say which card.
                if (button is not ToggleButton && FindCard(button) is { } card && HeaderText(card) is { } header
                    && !own.Contains(header, StringComparison.OrdinalIgnoreCase))
                    return $"{own}: {header}";
                return null;   // a plain text button already has its name
            }
            case TextBoxBase or PasswordBox or Selector or Slider:
                return LabelFor(control);
            default:
                return null;
        }
    }

    private static string? ComputeHelp(Control control)
    {
        if (control is ButtonBase { Content: not string } b && ToolTipText(b) is { } tip
            && tip != (string?)b.GetValue(AutomationProperties.NameProperty))
            return tip;
        if (control is not (TextBoxBase or PasswordBox or ComboBox or ToggleButton)) return null;
        var parts = new List<string>();
        if (control is TextBoxBase or PasswordBox)
        {
            var placeholder = Placeholder.GetText(control) ?? Placeholder.GetText(control.TemplatedParent as Control ?? control);
            if (control.TemplatedParent is PasswordField pf && !string.IsNullOrWhiteSpace(pf.Placeholder))
                placeholder = pf.Placeholder;
            if (!string.IsNullOrWhiteSpace(placeholder)) parts.Add($"Example: {placeholder}");
        }
        if (FindCard(control) is { } card && TextOf(card.Description) is { } description) parts.Insert(0, description);
        return parts.Count == 0 ? null : string.Join(". ", parts);
    }

    /// <summary>
    /// A switch in a table cell ("Enabled" in the listener list): the column header and the text
    /// of the row's first column, such as "Enabled: Port 25".
    /// </summary>
    private static string? GridCellLabel(Control control)
    {
        var cell = VisualTreeWalk.Ancestor<DataGridCell>(control);
        if (cell?.Column?.Header is not string header) return null;
        var row = VisualTreeWalk.Ancestor<DataGridRow>(cell);
        var grid = row is null ? null : VisualTreeWalk.Ancestor<DataGrid>(row);
        var first = grid?.Columns.Where(c => c != cell.Column && c.Visibility == Visibility.Visible)
            .OrderBy(c => c.DisplayIndex)
            .Select(c => c.GetCellContent(row!.Item))
            .Select(content => content is null ? null : NullIfEmpty(VisibleText(content)))
            .FirstOrDefault(text => text is not null);
        return first is null ? header : $"{header}: {first}";
    }

    /// <summary>
    /// A table row's name: the texts of its cells in column order, such as "Submission, 587,
    /// STARTTLS". Without it a screen reader reads the row object's type name.
    /// </summary>
    private static string? RowText(DataGridRow row)
    {
        if (VisualTreeWalk.Ancestor<DataGrid>(row) is not { } grid || row.Item is null) return null;
        var texts = grid.Columns.Where(c => c.Visibility == Visibility.Visible)
            .OrderBy(c => c.DisplayIndex)
            .Select(c => c.GetCellContent(row.Item))
            .Select(content => content is null ? null : NullIfEmpty(VisibleText(content)))
            .OfType<string>();
        return NullIfEmpty(string.Join(", ", texts));
    }

    /// <summary>The visible label of an input: card header, label before it, or placeholder.</summary>
    private static string? LabelFor(Control control)
    {
        // A CheckBox with text content names itself; a ToggleSwitch has no content.
        if (FindCard(control) is { } card && HeaderText(card) is { } header) return header;
        // A command-bar toggle: switch, then its text, in a horizontal StackPanel.
        if (control is ToggleButton && control.Parent is StackPanel { Orientation: Orientation.Horizontal } row
            && row.Children.IndexOf(control) is var i && i + 1 < row.Children.Count
            && row.Children[i + 1] is TextBlock { Text: { Length: > 0 } after })
            return after.Trim();
        if (LabelBefore(control) is { } label) return label;
        if (control.TemplatedParent is PasswordField pf && !string.IsNullOrWhiteSpace(pf.Placeholder)) return pf.Placeholder;
        return Placeholder.GetText(control);
    }

    /// <summary>
    /// The text of the TextBlock (or Label) that stands right before the control, or before the
    /// panel the control sits in, up to three levels up: "label above field" in the dialogs,
    /// "text left, switch right" in the toggle rows.
    /// </summary>
    private static string? LabelBefore(FrameworkElement element)
    {
        // Inside a control's template (PasswordField) the label sits next to the control; inside a
        // DataTemplate the templated parent is a ContentPresenter and the label is right here.
        DependencyObject current = element.TemplatedParent as Control ?? element;
        for (var level = 0; level < 3 && current is FrameworkElement fe; level++)
        {
            if (fe.Parent is Panel panel)
            {
                var index = panel.Children.IndexOf(fe);
                // A DockPanel row "switch docked right, text fills": the text comes after it.
                var candidates = panel is DockPanel && DockPanel.GetDock(fe) == Dock.Right
                    ? panel.Children.Cast<UIElement>().Skip(index + 1)
                    : panel.Children.Cast<UIElement>().Take(index).Reverse();
                foreach (var sibling in candidates)
                {
                    if (sibling.Visibility == Visibility.Collapsed) continue;
                    var text = sibling switch
                    {
                        TextBlock tb => tb.Text,
                        Label l => l.Content as string,
                        StackPanel sp => sp.Children.OfType<TextBlock>().FirstOrDefault()?.Text,
                        _ => null,
                    };
                    if (!string.IsNullOrWhiteSpace(text)) return text.Trim();
                    // Only the nearest sibling counts; anything else is not its label.
                    break;
                }
            }
            current = fe.Parent ?? VisualTreeHelper.GetParent(fe);
        }
        return null;
    }

    private static SettingsCard? FindCard(DependencyObject d)
    {
        for (var p = Parent(d); p is not null; p = Parent(p))
        {
            if (p is SettingsCard card) return card;
            if (p is Window or Page or InfoTip) return null;
        }
        return null;
    }

    private static DependencyObject? Parent(DependencyObject d)
        => d is Visual or System.Windows.Media.Media3D.Visual3D
            ? VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d)
            : LogicalTreeHelper.GetParent(d);

    private static string? HeaderText(SettingsCard card) => TextOf(card.Header);

    private static string? TextOf(object? content) => content switch
    {
        null => null,
        string s => string.IsNullOrWhiteSpace(s) ? null : s.Trim(),
        TextBlock tb => string.IsNullOrWhiteSpace(tb.Text) ? null : tb.Text.Trim(),
        DependencyObject d => NullIfEmpty(VisibleText(d)),
        _ => content.ToString(),
    };

    /// <summary>
    /// "2, Recommendations" → "Recommendations, 2": a count badge drawn before the label is read
    /// after it, so the name starts with what the button is.
    /// </summary>
    internal static string CountLast(string text)
    {
        var parts = text.Split(", ");
        if (parts.Length < 2) return text;
        var counts = parts.Where(p => p.All(char.IsDigit)).ToList();
        return counts.Count == 0 ? text : string.Join(", ", parts.Where(p => !p.All(char.IsDigit)).Concat(counts));
    }

    /// <summary>True for text made only of icon-font glyphs (Unicode private use area).</summary>
    internal static bool IsGlyph(string? text)
        => !string.IsNullOrWhiteSpace(text) && text.Trim().All(ch => ch is >= '\uE000' and <= '\uF8FF');

    private static string? NullIfEmpty(string s) => string.IsNullOrWhiteSpace(s) ? null : s;

    private static string? ToolTipText(FrameworkElement element) => element.ToolTip switch
    {
        string s when !string.IsNullOrWhiteSpace(s) => s,
        ToolTip { Content: string s } when !string.IsNullOrWhiteSpace(s) => s,
        _ => null,
    };

    /// <summary>
    /// The visible texts inside an element, in reading order, joined with ", "; elements that
    /// only show a coloured marker contribute their tooltip.
    /// </summary>
    internal static string VisibleText(DependencyObject root)
    {
        var parts = new List<string>();
        Collect(root, parts, isRoot: true);
        return string.Join(", ", parts.Distinct());
    }

    private static void Collect(DependencyObject d, List<string> parts, bool isRoot)
    {
        if (d is UIElement { Visibility: not Visibility.Visible }) return;
        if (!isRoot && d is FrameworkElement fe and not TextBlock && fe is System.Windows.Shapes.Shape or Border { Child: null }
            && ToolTipText(fe) is { } marker)
            parts.Add(marker);
        if (d is TextBlock tb)
        {
            if (!IsGlyph(tb.Text) && !string.IsNullOrWhiteSpace(tb.Text)) parts.Add(tb.Text.Trim());
            return;
        }
        var count = d is Visual ? VisualTreeHelper.GetChildrenCount(d) : 0;
        if (count == 0)
        {
            // Not rendered yet: the logical tree holds the same texts.
            foreach (var child in LogicalTreeHelper.GetChildren(d).OfType<DependencyObject>())
                Collect(child, parts, false);
            return;
        }
        for (var i = 0; i < count; i++) Collect(VisualTreeHelper.GetChild(d, i), parts, false);
    }

    // ── Live regions ───────────────────────────────────────────────────────────

    /// <summary>
    /// Announces an element with a LiveSetting when it becomes visible and, for text, whenever its
    /// text changes while visible (error texts under fields, the save bar).
    /// </summary>
    private static void HookLive(FrameworkElement element)
    {
        if ((bool)element.GetValue(LiveHookedProperty)) return;
        element.SetValue(LiveHookedProperty, true);
        element.IsVisibleChanged += (_, e) => { if ((bool)e.NewValue) Announce(element); };
        if (element is TextBlock tb)
            DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock))
                .AddValueChanged(tb, (_, _) => { if (tb.IsVisible && !string.IsNullOrWhiteSpace(tb.Text)) Announce(tb); });
    }

    internal static void Announce(UIElement element)
    {
        if (!AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged)) return;
        var peer = UIElementAutomationPeer.FromElement(element) ?? UIElementAutomationPeer.CreatePeerForElement(element);
        if (peer is not null)
        {
            peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            return;
        }
        // A plain panel has no automation peer: announce its texts instead.
        foreach (var tb in VisualTreeWalk.Descendants<TextBlock>(element).Where(t => t.IsVisible))
            (UIElementAutomationPeer.FromElement(tb) ?? UIElementAutomationPeer.CreatePeerForElement(tb))
                ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}
