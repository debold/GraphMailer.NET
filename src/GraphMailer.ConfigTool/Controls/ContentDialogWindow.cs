using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace GraphMailer.ConfigTool.Controls;

/// <summary>
/// Base class of every dialog: the WinUI ContentDialog look in WPF (docs/design/configtool-ui.md).
/// It stays a modal <see cref="Window"/> (ShowDialog, DialogResult, IsDefault/IsCancel keep
/// working), but a borderless, transparent one that lies exactly over its owner's client area:
/// a grey smoke layer covers the owner and the dialog card sits in its centre, with the title
/// (<see cref="Window.Title"/>), the content and a grey footer whose buttons share the width.
/// Without a visible owner (start-up messages) the window is just the card, centred on screen.
/// Template: implicit style in Themes/Components.xaml.
/// </summary>
public class ContentDialogWindow : Window
{
    public static readonly DependencyProperty FooterProperty = DependencyProperty.Register(
        nameof(Footer), typeof(object), typeof(ContentDialogWindow));

    public static readonly DependencyProperty CardWidthProperty = DependencyProperty.Register(
        nameof(CardWidth), typeof(double), typeof(ContentDialogWindow), new FrameworkPropertyMetadata(460.0));

    public static readonly DependencyProperty CardHeightProperty = DependencyProperty.Register(
        nameof(CardHeight), typeof(double), typeof(ContentDialogWindow),
        new FrameworkPropertyMetadata(double.NaN, (d, e) => d.SetValue(HasFixedHeightPropertyKey, !double.IsNaN((double)e.NewValue))));

    private static readonly DependencyPropertyKey HasFixedHeightPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(HasFixedHeight), typeof(bool), typeof(ContentDialogWindow), new FrameworkPropertyMetadata(false));

    public static readonly DependencyProperty HasFixedHeightProperty = HasFixedHeightPropertyKey.DependencyProperty;

    public static readonly DependencyProperty HasOverlayProperty = DependencyProperty.Register(
        nameof(HasOverlay), typeof(bool), typeof(ContentDialogWindow), new FrameworkPropertyMetadata(true));

    public ContentDialogWindow()
    {
        // A derived dialog has its own type, so the implicit style is attached by key.
        SetResourceReference(StyleProperty, typeof(ContentDialogWindow));
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
    }

    /// <summary>The buttons below the content, usually a <c>UniformGrid</c> with style <c>Dialog.Buttons</c>.</summary>
    public object? Footer
    {
        get => GetValue(FooterProperty);
        set => SetValue(FooterProperty, value);
    }

    /// <summary>Width of the card (the window itself covers the owner).</summary>
    public double CardWidth
    {
        get => (double)GetValue(CardWidthProperty);
        set => SetValue(CardWidthProperty, value);
    }

    /// <summary>
    /// Fixed card height for dialogs whose content fills the space (lists, script text); the
    /// content then gets no scroll bar of its own. NaN (default): as tall as the content, scrolling
    /// when it does not fit.
    /// </summary>
    public double CardHeight
    {
        get => (double)GetValue(CardHeightProperty);
        set => SetValue(CardHeightProperty, value);
    }

    /// <summary>True when <see cref="CardHeight"/> is set.</summary>
    public bool HasFixedHeight => (bool)GetValue(HasFixedHeightProperty);

    /// <summary>True while the window covers an owner (smoke layer visible).</summary>
    public bool HasOverlay
    {
        get => (bool)GetValue(HasOverlayProperty);
        private set => SetValue(HasOverlayProperty, value);
    }

    private FrameworkElement? _card;

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _card = GetTemplateChild("Card") as FrameworkElement;
        FitCard();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        FitCard();
    }

    /// <summary>
    /// Keeps the card inside the owner's client area: <see cref="CardWidth"/> and
    /// <see cref="CardHeight"/> are the preferred size, and over a small owner (the smallest
    /// main window is 960 × 680) the card shrinks to what is left inside its margin. A card that
    /// sizes to its content then scrolls; a fixed-height one lays out its own content smaller.
    /// </summary>
    private void FitCard()
    {
        if (_card is null) return;
        if (!HasOverlay)
        {
            _card.MaxWidth = _card.MaxHeight = double.PositiveInfinity;
            return;
        }
        // Before the first layout pass only the size set from the owner is known.
        var width = ActualWidth > 0 ? ActualWidth : Width;
        var height = ActualHeight > 0 ? ActualHeight : Height;
        if (double.IsNaN(width) || double.IsNaN(height)) return;
        var margin = _card.Margin;
        _card.MaxWidth = Math.Max(0, width - margin.Left - margin.Right);
        _card.MaxHeight = Math.Max(0, height - margin.Top - margin.Bottom);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (Owner is { IsVisible: true } owner && OwnerClientArea(owner) is { } area)
        {
            HasOverlay = true;
            SizeToContent = SizeToContent.Manual;
            Left = area.Left;
            Top = area.Top;
            Width = area.Width;
            Height = area.Height;
            FitCard();
        }
        else
        {
            HasOverlay = false;
            SizeToContent = SizeToContent.WidthAndHeight;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            // CenterScreen is only read before the window is shown: centre by hand.
            var work = SystemParameters.WorkArea;
            Dispatcher.BeginInvoke(() =>
            {
                Left = work.Left + (work.Width - ActualWidth) / 2;
                Top = work.Top + (work.Height - ActualHeight) / 2;
            }, System.Windows.Threading.DispatcherPriority.Loaded);
        }
    }

    /// <summary>The owner's client area in screen DIPs (the overlay covers title bar and content).</summary>
    /// <summary>
    /// Keyboard focus starts in the first field (or the first button of a message), unless the
    /// dialog's own Loaded handler already put it somewhere: screen readers then read the dialog
    /// from its title and first field, and Tab starts at the top.
    /// </summary>
    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        if (IsKeyboardFocusWithin && Keyboard.FocusedElement is not Window) return;
        MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }

    private static Rect? OwnerClientArea(Window owner)
    {
        if (owner is ContentDialogWindow { HasOverlay: true } dialog)
            return new Rect(dialog.Left, dialog.Top, dialog.ActualWidth, dialog.ActualHeight);
        if (VisualTreeHelper.GetChildrenCount(owner) == 0 || VisualTreeHelper.GetChild(owner, 0) is not FrameworkElement root)
            return null;
        if (PresentationSource.FromVisual(root)?.CompositionTarget is not { } target) return null;
        var topLeft = target.TransformFromDevice.Transform(root.PointToScreen(new Point(0, 0)));
        return new Rect(topLeft, new Size(root.ActualWidth, root.ActualHeight));
    }
}
