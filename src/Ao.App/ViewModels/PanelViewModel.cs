using Ao.App.Settings;

namespace Ao.App.ViewModels;

/// <summary>面板的停靠区域。</summary>
public enum DockPosition
{
    /// <summary>左侧。</summary>
    Left,

    /// <summary>中间主区域。</summary>
    Center,

    /// <summary>右侧。</summary>
    Right,

    /// <summary>底部。</summary>
    Bottom,

    /// <summary>主工作区右侧的窄导航区域。</summary>
    FarRight
}

/// <summary>面板状态的宿主：负责浮动、停靠与关闭时的布局调整。</summary>
public interface IPanelHost
{
    /// <summary>关闭面板。</summary>
    /// <param name="panel">面板。</param>
    void ClosePanel(PanelViewModel panel);

    /// <summary>在浮动与停靠之间切换。</summary>
    /// <param name="panel">面板。</param>
    void ToggleFloat(PanelViewModel panel);

    /// <summary>把面板移动到指定停靠区域。</summary>
    /// <param name="panel">面板。</param>
    /// <param name="position">目标区域。</param>
    void MovePanel(PanelViewModel panel, DockPosition position);
}

/// <summary>
/// 一个可停靠/可浮动的面板：标题栏 + 内容。
/// </summary>
public sealed class PanelViewModel : ObservableObject
{
    private readonly IPanelHost _host;
    private bool _isOpen = true;
    private bool _isFloating;
    private bool _isTopmost;
    private DockPosition _dock;

    /// <summary>创建面板。</summary>
    /// <param name="id">稳定标识。</param>
    /// <param name="title">标题。</param>
    /// <param name="content">内容视图模型。</param>
    /// <param name="dock">默认停靠区域。</param>
    /// <param name="host">布局宿主。</param>
    public PanelViewModel(string id, string title, object content, DockPosition dock, IPanelHost host)
    {
        Id = id;
        _titleKey = title;
        Content = content;
        _dock = dock;
        DefaultDock = dock;
        _host = host;

        CloseCommand = new RelayCommand(() => _host.ClosePanel(this));
        ToggleFloatCommand = new RelayCommand(() => _host.ToggleFloat(this));
    }

    /// <summary>稳定标识。</summary>
    public string Id { get; }

    /// <summary>标题。</summary>
    public string Title => Loc.Get(_titleKey);
    private readonly string _titleKey;

    /// <summary>内容视图模型。</summary>
    public object Content { get; }

    internal FloatingWindowState? FloatingWindow { get; set; }
    internal DockPosition DefaultDock { get; }

    /// <summary>当前停靠区域。</summary>
    public DockPosition Dock
    {
        get => _dock;
        internal set => Set(ref _dock, value);
    }

    /// <summary>是否处于打开状态。</summary>
    public bool IsOpen
    {
        get => _isOpen;
        internal set
        {
            if (Set(ref _isOpen, value)) OnPropertyChanged(nameof(CheckMark));
        }
    }

    /// <summary>是否浮动为独立窗口。</summary>
    public bool IsFloating
    {
        get => _isFloating;
        internal set
        {
            if (Set(ref _isFloating, value)) OnPropertyChanged(nameof(FloatLabel));
        }
    }

    /// <summary>标题栏按钮的下一步操作。</summary>
    public string FloatLabel => IsFloating ? Loc.Get("Overview.DockToMainWindow") : Loc.Get("Overview.FloatPanel");

    /// <summary>浮动时是否始终置顶。</summary>
    public bool IsTopmost
    {
        get => _isTopmost;
        set => Set(ref _isTopmost, value);
    }

    /// <summary>“窗口”菜单里的勾选标记。</summary>
    public string CheckMark => _isOpen ? "✓" : " ";

    /// <summary>关闭。</summary>
    public RelayCommand CloseCommand { get; }

    /// <summary>浮动/停靠切换。</summary>
    public RelayCommand ToggleFloatCommand { get; }
}
