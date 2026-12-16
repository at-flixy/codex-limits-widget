using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.ComponentModel;

namespace CodexLimitsWidget;

public partial class TaskbarCombinedView : UserControl, INotifyPropertyChanged
{
    public static readonly DependencyProperty UseLightThemeProperty = DependencyProperty.Register(
        nameof(UseLightTheme), typeof(bool), typeof(TaskbarCombinedView), new FrameworkPropertyMetadata(false, (target,_) =>
        {
            var view = (TaskbarCombinedView)target;
            view.PropertyChanged?.Invoke(view,new PropertyChangedEventArgs(nameof(CodexTint)));
            view.PropertyChanged?.Invoke(view,new PropertyChangedEventArgs(nameof(ClaudeTint)));
        }));

    public event PropertyChangedEventHandler? PropertyChanged;
    public Brush CodexTint => UseLightTheme ? Palette.BlueLight : Palette.Blue;
    public Brush ClaudeTint => UseLightTheme ? Palette.PeachLight : Palette.Peach;
    public const double FullWidth = 236, CompactWidth = 96;
    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.RegisterAttached(
        "IsActive", typeof(bool), typeof(TaskbarCombinedView), new PropertyMetadata(false));
    public static bool GetIsActive(DependencyObject button) => (bool)button.GetValue(IsActiveProperty);
    public static void SetIsActive(DependencyObject button, bool value) => button.SetValue(IsActiveProperty, value);

    private FrameworkElement? _activeButton;
    internal FrameworkElement? ActiveButton
    {
        get => _activeButton;
        set
        {
            if (_activeButton != null) SetIsActive(_activeButton, false);
            _activeButton = value;
            if (value != null) SetIsActive(value, true);
        }
    }
    public bool IsCompact { get; private set; }
    internal void SetCompact(bool compact)
    {
        if (compact == IsCompact) return;
        IsCompact = compact;
        First.Width = Second.Width = new GridLength(compact ? 32 : 72);
        Width = compact ? CompactWidth : FullWidth;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsCompact)));
    }

    public static readonly RoutedEvent OpenDetailsRequestedEvent = EventManager.RegisterRoutedEvent(
        nameof(OpenDetailsRequested), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(TaskbarCombinedView));

    public static readonly RoutedEvent ClaudeDetailsRequestedEvent = EventManager.RegisterRoutedEvent(
        nameof(ClaudeDetailsRequested), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(TaskbarCombinedView));

    public bool UseLightTheme
    {
        get => (bool)GetValue(UseLightThemeProperty);
        set => SetValue(UseLightThemeProperty, value);
    }

    public FrameworkElement CodexAnchor => CodexIndicator;
    public FrameworkElement ClaudeAnchor => ClaudeIndicator;

    public event RoutedEventHandler OpenDetailsRequested
    {
        add => AddHandler(OpenDetailsRequestedEvent, value);
        remove => RemoveHandler(OpenDetailsRequestedEvent, value);
    }

    public event RoutedEventHandler ClaudeDetailsRequested
    {
        add => AddHandler(ClaudeDetailsRequestedEvent, value);
        remove => RemoveHandler(ClaudeDetailsRequestedEvent, value);
    }

    public FrameworkElement ApiAnchor => ApiIndicator;
    public event EventHandler? ApiRequested;
    private void OnApiClick(object sender, RoutedEventArgs args) => ApiRequested?.Invoke(this,EventArgs.Empty);

    public TaskbarCombinedView() => InitializeComponent();

    private void OnCodexOpenDetailsRequested(object sender, RoutedEventArgs args)
    {
        args.Handled = true;
        RaiseEvent(new RoutedEventArgs(OpenDetailsRequestedEvent, this));
    }

    private void OnClaudeOpenDetailsRequested(object sender, RoutedEventArgs args)
    {
        args.Handled = true;
        RaiseEvent(new RoutedEventArgs(ClaudeDetailsRequestedEvent, this));
    }
}
