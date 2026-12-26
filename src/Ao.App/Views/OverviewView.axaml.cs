using Ao.App.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Ao.App.Views;

/// <summary>谱面导览视图，管理可见期间的订阅与播放动画。</summary>
public partial class OverviewView : UserControl
{
    private OverviewViewModel? _model;
    private bool _subscribed;
    private bool _updatingScroll;
    private readonly List<Visual> _visibilityAncestors = new();
    private readonly DispatcherTimer _animation = new() { Interval = TimeSpan.FromMilliseconds(16) };
    /// <summary>谱面导览视图，管理可见期间的订阅与播放动画。</summary>
    public OverviewView()
    {
        InitializeComponent();
        AddHandler(PointerWheelChangedEvent, (_, e) => Canvas.HandleNavigationWheel(e), RoutingStrategies.Tunnel);
        ChartScroll.ValueChanged += (_, _) =>
        {
            if (!_updatingScroll) _model?.SetScrollValue(ChartScroll.Value);
        };
        ChartScroll.AddHandler(PointerPressedEvent, (_, _) => { Canvas.Focus(); _model?.BeginViewDrag(); }, RoutingStrategies.Tunnel, true);
        ChartScroll.AddHandler(PointerReleasedEvent, (_, _) => _model?.EndViewDrag(), RoutingStrategies.Bubble, true);
        ChartScroll.PointerCaptureLost += (_, _) => _model?.EndViewDrag();
        _animation.Tick += (_, _) =>
        {
            if (!IsEffectivelyVisible) return;
            Canvas.AdvanceDrag(0.016);
            if (_model?.State?.Playing == true) OnChanged();
        };
        DataContextChanged += (_, _) => Bind();
        PropertyChanged += OnVisibilityChanged;
    }
    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        foreach (Visual ancestor in this.GetVisualAncestors())
        { _visibilityAncestors.Add(ancestor); ancestor.PropertyChanged += OnVisibilityChanged; }
        Bind();
    }
    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        foreach (Visual ancestor in _visibilityAncestors) ancestor.PropertyChanged -= OnVisibilityChanged;
        _visibilityAncestors.Clear();
        Unbind(); base.OnDetachedFromVisualTree(e);
    }
    private void OnVisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property == IsVisibleProperty || change.Property == Window.WindowStateProperty)
            Dispatcher.UIThread.Post(Bind);
    }
    private void Bind()
    {
        bool visible = IsEffectivelyVisible && this.GetVisualRoot() != null &&
            (TopLevel.GetTopLevel(this) is not Window window || window.WindowState != WindowState.Minimized);
        if (_subscribed && visible && _model == DataContext) return;
        Unbind();
        if (!visible || DataContext is not OverviewViewModel model) return;
        _model = model; Canvas.Model = model; _subscribed = true;
        model.Changed += OnChanged; model.Attach(); _animation.Start(); Canvas.InvalidateVisual();
    }
    private void Unbind()
    {
        Canvas.CancelRangeDrag();
        _animation.Stop();
        if (_subscribed && _model != null) { _model.Changed -= OnChanged; _model.Detach(); }
        _subscribed = false; _model = null; Canvas.Model = null;
    }
    private void OnChanged()
    {
        Canvas.InvalidateVisual();
        if (_model == null) return;
        _updatingScroll = true;
        try
        {
            ChartScroll.Maximum = _model.ScrollMaximum;
            ChartScroll.ViewportSize = _model.ScrollViewport;
            ChartScroll.SmallChange = _model.ScrollViewport / 12;
            ChartScroll.LargeChange = _model.ScrollViewport * 0.9;
            ChartScroll.Value = _model.ScrollValue;
            ChartScroll.IsEnabled = _model.Scene != null;
        }
        finally { _updatingScroll = false; }
    }
}
