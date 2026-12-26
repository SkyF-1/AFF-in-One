using Ao.App.ViewModels;
using Avalonia.Controls;

namespace Ao.App.Views;

/// <summary>独立展示完整谱面，共享导览的快照和皮肤订阅。</summary>
public partial class FullChartWindow : Window
{
    private OverviewViewModel? _model;

    /// <summary>创建只读全谱窗口。</summary>
    public FullChartWindow()
    {
        InitializeComponent();
        Opened += (_, _) => Bind();
        DataContextChanged += (_, _) => Bind();
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty || e.Property == IsVisibleProperty) Bind();
        };
        Closed += (_, _) => Unbind();
    }

    private void Bind()
    {
        var next = IsVisible && WindowState != WindowState.Minimized ? DataContext as OverviewViewModel : null;
        if (next == _model) return;
        Unbind();
        if (next == null) return;
        _model = next;
        _model.Changed += RefreshChart;
        _model.Attach();
        RefreshChart();
    }

    private void RefreshChart() => Chart.SetContent(_model?.Scene, _model?.Skin);

    private void Unbind()
    {
        if (_model == null) return;
        _model.Changed -= RefreshChart;
        _model.Detach();
        _model = null;
        Chart.SetContent(null, null);
    }
}
