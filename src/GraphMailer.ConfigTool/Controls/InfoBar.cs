using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace GraphMailer.ConfigTool.Controls;

/// <summary>
/// Inline message bar like the WinUI InfoBar: severity icon, bold title, message, optional
/// action (any content, usually a button) and an optional close button. Collapsed while
/// <see cref="IsOpen"/> is false. Template: implicit style in Themes/Components.xaml.
/// </summary>
[TemplatePart(Name = PartClose, Type = typeof(ButtonBase))]
public class InfoBar : Control
{
    private const string PartClose = "PART_Close";

    static InfoBar() =>
        DefaultStyleKeyProperty.OverrideMetadata(typeof(InfoBar), new FrameworkPropertyMetadata(typeof(InfoBar)));

    public static readonly DependencyProperty SeverityProperty = DependencyProperty.Register(
        nameof(Severity), typeof(Severity), typeof(InfoBar), new FrameworkPropertyMetadata(Severity.Informational));

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(InfoBar), new FrameworkPropertyMetadata(string.Empty, (d, _) => ((InfoBar)d).AnnounceIfShown()));

    public static readonly DependencyProperty MessageProperty = DependencyProperty.Register(
        nameof(Message), typeof(string), typeof(InfoBar), new FrameworkPropertyMetadata(string.Empty, (d, _) => ((InfoBar)d).AnnounceIfShown()));

    public static readonly DependencyProperty IsOpenProperty = DependencyProperty.Register(
        nameof(IsOpen), typeof(bool), typeof(InfoBar),
        new FrameworkPropertyMetadata(true, (d, _) => ((InfoBar)d).UpdateVisibility()));

    public static readonly DependencyProperty IsClosableProperty = DependencyProperty.Register(
        nameof(IsClosable), typeof(bool), typeof(InfoBar), new FrameworkPropertyMetadata(false));

    public static readonly DependencyProperty ActionContentProperty = DependencyProperty.Register(
        nameof(ActionContent), typeof(object), typeof(InfoBar), new FrameworkPropertyMetadata(null));

    public static readonly RoutedEvent ClosedEvent = EventManager.RegisterRoutedEvent(
        nameof(Closed), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(InfoBar));

    public InfoBar()
    {
        UpdateVisibility();
        // Screen readers announce an InfoBar when it opens or its text changes (results of a
        // test, save feedback, warnings); errors interrupt, everything else waits its turn.
        IsVisibleChanged += (_, e) => { if ((bool)e.NewValue) AnnounceIfShown(); };
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new InfoBarAutomationPeer(this);

    private void AnnounceIfShown()
    {
        if (!IsVisible) return;
        AutomationProperties.SetLiveSetting(this,
            Severity == Severity.Critical ? AutomationLiveSetting.Assertive : AutomationLiveSetting.Polite);
        Helpers.AccessibleNames.Announce(this);
    }

    /// <summary>What a screen reader reads for an InfoBar: its title and message, as a status bar.</summary>
    private sealed class InfoBarAutomationPeer(InfoBar owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override string GetNameCore()
        {
            var explicitName = base.GetNameCore();
            if (!string.IsNullOrEmpty(explicitName)) return explicitName;
            var bar = (InfoBar)Owner;
            return string.Join(" ", new[] { bar.Title, bar.Message }.Where(t => !string.IsNullOrWhiteSpace(t)));
        }

        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.StatusBar;

        protected override string GetClassNameCore() => nameof(InfoBar);
    }

    public Severity Severity
    {
        get => (Severity)GetValue(SeverityProperty);
        set => SetValue(SeverityProperty, value);
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Message
    {
        get => (string)GetValue(MessageProperty);
        set => SetValue(MessageProperty, value);
    }

    public bool IsOpen
    {
        get => (bool)GetValue(IsOpenProperty);
        set => SetValue(IsOpenProperty, value);
    }

    public bool IsClosable
    {
        get => (bool)GetValue(IsClosableProperty);
        set => SetValue(IsClosableProperty, value);
    }

    public object? ActionContent
    {
        get => GetValue(ActionContentProperty);
        set => SetValue(ActionContentProperty, value);
    }

    /// <summary>Raised when the user closes the bar with its X button.</summary>
    public event RoutedEventHandler Closed
    {
        add => AddHandler(ClosedEvent, value);
        remove => RemoveHandler(ClosedEvent, value);
    }

    /// <summary>Sets severity, title and message and opens the bar in one call.</summary>
    public void Show(Severity severity, string title, string message = "")
    {
        Severity = severity;
        Title = title;
        Message = message;
        IsOpen = true;
    }

    private ButtonBase? _close;

    public override void OnApplyTemplate()
    {
        if (_close is not null) _close.Click -= Close_Click;
        base.OnApplyTemplate();
        _close = GetTemplateChild(PartClose) as ButtonBase;
        if (_close is not null) _close.Click += Close_Click;
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        IsOpen = false;
        RaiseEvent(new RoutedEventArgs(ClosedEvent, this));
    }

    private void UpdateVisibility() => Visibility = IsOpen ? Visibility.Visible : Visibility.Collapsed;
}
