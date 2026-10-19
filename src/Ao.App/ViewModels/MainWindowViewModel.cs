using System.Collections.ObjectModel;
using System.Diagnostics;
using Ao.Bridge.V5;
using Ao.Core;
using Ao.Core.Editing;
using Ao.Core.Session;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Threading;

namespace Ao.App.ViewModels;

/// <summary>
/// 主窗口的视图模型：组合四个面板，把界面动作转成业务调用。
/// </summary>
/// <remarks>
/// 停靠/浮动/拖拽是这套自绘面板的核心；业务规则在 <c>Ao.Core</c>。
/// </remarks>
public sealed class MainWindowViewModel : ObservableObject, IPanelHost, IDisposable
{
    private static readonly ThemeVariant[] ThemeCycle = { ThemeVariant.Default, ThemeVariant.Light, ThemeVariant.Dark };

    private readonly ArcadeSession _session;
    private readonly EditService _editService;

    private string _statusText = "未连接";
    private bool _isConnected;
    private bool _busy;
    private int _themeIndex;
    private DockPosition? _dropTarget;

    /// <summary>创建视图模型、面板与命令。</summary>
    public MainWindowViewModel()
    {
        Log = new LogContentViewModel();

        _session = new ArcadeSession(action => Dispatcher.UIThread.Post(action));
        _session.StateChanged += OnSessionStateChanged;
        _session.Log += message => Dispatcher.UIThread.Post(() => Log.Append(message));
        _editService = new EditService(_session);

        ConnectCommand = new AsyncRelayCommand(ConnectAsync);
        DisconnectCommand = new AsyncRelayCommand(DisconnectAsync, () => _session.IsConnected);
        RefreshCommand = new AsyncRelayCommand(RefreshAsync, () => _session.IsConnected);
        UndoCommand = new AsyncRelayCommand(UndoAsync, () => _session.IsConnected);
        RedoCommand = new AsyncRelayCommand(RedoAsync, () => _session.IsConnected);

        Project = new ProjectContentViewModel(ConnectCommand, DisconnectCommand);
        Selection = new SelectionContentViewModel(RefreshCommand);
        TransformEditor = new TransformEditorViewModel(ApplyTransformEditAsync);
        SplitEditor = new SplitEditorViewModel(ApplySplitEditAsync);
        DockEditor = new DockEditorViewModel(
            ApplyDockEditAsync,
            AddReferenceAsync,
            SelectReferenceAsync);
        Edit = new EditContentViewModel(TransformEditor, SplitEditor, DockEditor);

        Panels = new ObservableCollection<PanelViewModel>
        {
            new("project", "工程", Project, DockPosition.Left, this),
            new("selection", "选中物件", Selection, DockPosition.Center, this),
            new("edit", "编辑", Edit, DockPosition.Right, this),
            new("log", "日志", Log, DockPosition.Bottom, this)
        };

        TogglePanelCommand = new RelayCommand<PanelViewModel>(TogglePanel);
        ResetLayoutCommand = new RelayCommand(ResetLayout);
        CycleThemeCommand = new RelayCommand(CycleTheme);
        OpenFolderCommand = new RelayCommand(OpenFolder);
        ExitCommand = new RelayCommand(Exit);

        Log.Append("就绪。");
    }

    /// <summary>工程面板内容。</summary>
    public ProjectContentViewModel Project { get; }

    /// <summary>选择面板内容。</summary>
    public SelectionContentViewModel Selection { get; }

    /// <summary>编辑面板内容。</summary>
    public EditContentViewModel Edit { get; }

    /// <summary>变换编辑器。</summary>
    public TransformEditorViewModel TransformEditor { get; }

    /// <summary>切分编辑器。</summary>
    public SplitEditorViewModel SplitEditor { get; }

    /// <summary>停靠编辑器。</summary>
    public DockEditorViewModel DockEditor { get; }

    /// <summary>日志面板内容。</summary>
    public LogContentViewModel Log { get; }

    /// <summary>所有面板。</summary>
    public ObservableCollection<PanelViewModel> Panels { get; }

    /// <summary>左侧面板。</summary>
    public PanelViewModel? LeftPanel => Find(DockPosition.Left);

    /// <summary>中间面板。</summary>
    public PanelViewModel? CenterPanel => Find(DockPosition.Center);

    /// <summary>右侧面板。</summary>
    public PanelViewModel? RightPanel => Find(DockPosition.Right);

    /// <summary>底部面板。</summary>
    public PanelViewModel? BottomPanel => Find(DockPosition.Bottom);

    /// <summary>左侧是否有面板。</summary>
    public bool HasLeftPanel => LeftPanel != null;

    /// <summary>中间是否有面板。</summary>
    public bool HasCenterPanel => CenterPanel != null;

    /// <summary>右侧是否有面板。</summary>
    public bool HasRightPanel => RightPanel != null;

    /// <summary>底部是否有面板。</summary>
    public bool HasBottomPanel => BottomPanel != null;

    /// <summary>连接命令。</summary>
    public AsyncRelayCommand ConnectCommand { get; }

    /// <summary>断开命令。</summary>
    public AsyncRelayCommand DisconnectCommand { get; }

    /// <summary>刷新工程与选择。</summary>
    public AsyncRelayCommand RefreshCommand { get; }

    /// <summary>A+ 撤销。</summary>
    public AsyncRelayCommand UndoCommand { get; }

    /// <summary>A+ 重做。</summary>
    public AsyncRelayCommand RedoCommand { get; }

    /// <summary>打开/关闭某个面板。</summary>
    public RelayCommand<PanelViewModel> TogglePanelCommand { get; }

    /// <summary>恢复默认布局。</summary>
    public RelayCommand ResetLayoutCommand { get; }

    /// <summary>循环切换主题：跟随系统 → 浅色 → 深色。</summary>
    public RelayCommand CycleThemeCommand { get; }

    /// <summary>打开工程文件夹。</summary>
    public RelayCommand OpenFolderCommand { get; }

    /// <summary>退出程序。</summary>
    public RelayCommand ExitCommand { get; }

    /// <summary>状态栏文字。</summary>
    public string StatusText
    {
        get => _statusText;
        private set => Set(ref _statusText, value);
    }

    /// <summary>当前是否已连接。</summary>
    public bool IsConnected
    {
        get => _isConnected;
        private set => Set(ref _isConnected, value);
    }

    /// <summary>是否有操作正在进行。</summary>
    public bool Busy
    {
        get => _busy;
        private set
        {
            if (!Set(ref _busy, value)) return;
            RefreshCommands();
        }
    }

    /// <summary>协议版本，显示在状态栏。</summary>
    public string VersionText => $"协议 {Ao.Bridge.Wire.Version}";

    /// <summary>当前主题按钮的文案。</summary>
    public string ThemeLabel => _themeIndex switch
    {
        0 => "主题：跟随系统",
        1 => "主题：浅色",
        _ => "主题：深色"
    };

    /// <summary>拖动时是否高亮左侧区域。</summary>
    public bool IsDropLeft => _dropTarget == DockPosition.Left;

    /// <summary>拖动时是否高亮中间区域。</summary>
    public bool IsDropCenter => _dropTarget == DockPosition.Center;

    /// <summary>拖动时是否高亮右侧区域。</summary>
    public bool IsDropRight => _dropTarget == DockPosition.Right;

    /// <summary>拖动时是否高亮底部区域。</summary>
    public bool IsDropBottom => _dropTarget == DockPosition.Bottom;

    /// <summary>设置当前的拖放目标区域。</summary>
    /// <param name="position">目标区域；<c>null</c> 表示没有目标。</param>
    public void SetDropTarget(DockPosition? position)
    {
        if (_dropTarget == position) return;
        _dropTarget = position;

        OnPropertyChanged(nameof(IsDropLeft));
        OnPropertyChanged(nameof(IsDropCenter));
        OnPropertyChanged(nameof(IsDropRight));
        OnPropertyChanged(nameof(IsDropBottom));
    }

    /// <summary>释放会话与订阅。</summary>
    public void Dispose()
    {
        _session.StateChanged -= OnSessionStateChanged;
        _ = _session.DisposeAsync();
    }

    // ------------------------------------------------------------ 面板布局

    /// <inheritdoc />
    public void ClosePanel(PanelViewModel panel)
    {
        panel.IsOpen = false;
        panel.IsFloating = false;
        RefreshZones();
    }

    /// <inheritdoc />
    public void ToggleFloat(PanelViewModel panel)
    {
        if (panel.IsFloating)
        {
            panel.IsFloating = false;
            EnsureDock(panel);
        }
        else
        {
            panel.IsFloating = true;
        }

        RefreshZones();
    }

    /// <inheritdoc />
    public void MovePanel(PanelViewModel panel, DockPosition position)
    {
        DockPosition old = panel.Dock;
        PanelViewModel? occupant = Panels.FirstOrDefault(p =>
            p != panel && p.IsOpen && !p.IsFloating && p.Dock == position);

        panel.IsFloating = false;
        panel.IsOpen = true;
        panel.Dock = position;

        if (occupant != null)
        {
            if (old != position && !IsDockOccupied(old, occupant))
            {
                occupant.Dock = old;
            }
            else
            {
                DockPosition? free = FindFreeDock(panel);
                if (free.HasValue) occupant.Dock = free.Value;
                else occupant.IsOpen = false;
            }
        }

        RefreshZones();
    }

    private void TogglePanel(PanelViewModel? panel)
    {
        if (panel == null) return;

        if (panel.IsOpen)
        {
            panel.IsOpen = false;
            panel.IsFloating = false;
        }
        else
        {
            panel.IsOpen = true;
            panel.IsFloating = false;
            EnsureDock(panel);
        }

        RefreshZones();
    }

    private void ResetLayout()
    {
        foreach (PanelViewModel panel in Panels)
        {
            panel.IsFloating = false;
            panel.IsOpen = true;
        }

        SetDock("project", DockPosition.Left);
        SetDock("selection", DockPosition.Center);
        SetDock("edit", DockPosition.Right);
        SetDock("log", DockPosition.Bottom);
        RefreshZones();
    }

    private void SetDock(string id, DockPosition position)
    {
        PanelViewModel? panel = Panels.FirstOrDefault(p => p.Id == id);
        if (panel != null) panel.Dock = position;
    }

    private PanelViewModel? Find(DockPosition position)
        => Panels.FirstOrDefault(p => p.IsOpen && !p.IsFloating && p.Dock == position);

    private bool IsDockOccupied(DockPosition position, PanelViewModel exclude)
        => Panels.Any(p => p != exclude && p.IsOpen && !p.IsFloating && p.Dock == position);

    private void EnsureDock(PanelViewModel panel)
    {
        if (!panel.IsOpen || panel.IsFloating) return;

        PanelViewModel? occupant = Panels.FirstOrDefault(p =>
            p != panel && p.IsOpen && !p.IsFloating && p.Dock == panel.Dock);
        if (occupant == null) return;

        DockPosition? free = FindFreeDock(panel);
        if (free.HasValue) occupant.Dock = free.Value;
        else occupant.IsOpen = false;
    }

    private DockPosition? FindFreeDock(PanelViewModel opening)
    {
        var used = Panels
            .Where(p => p != opening && p.IsOpen && !p.IsFloating)
            .Select(p => p.Dock)
            .ToHashSet();

        foreach (DockPosition position in Enum.GetValues<DockPosition>())
        {
            if (!used.Contains(position)) return position;
        }

        return null;
    }

    private void RefreshZones()
    {
        OnPropertyChanged(nameof(LeftPanel));
        OnPropertyChanged(nameof(CenterPanel));
        OnPropertyChanged(nameof(RightPanel));
        OnPropertyChanged(nameof(BottomPanel));
        OnPropertyChanged(nameof(HasLeftPanel));
        OnPropertyChanged(nameof(HasCenterPanel));
        OnPropertyChanged(nameof(HasRightPanel));
        OnPropertyChanged(nameof(HasBottomPanel));
    }

    private void CycleTheme()
    {
        _themeIndex = (_themeIndex + 1) % ThemeCycle.Length;
        if (Application.Current != null)
        {
            Application.Current.RequestedThemeVariant = ThemeCycle[_themeIndex];
        }

        OnPropertyChanged(nameof(ThemeLabel));
    }

    // ------------------------------------------------------------ 命令实现

    private async Task ConnectAsync()
    {
        if (!int.TryParse(Project.PortText, out int port) || port <= 0 || port > 65535)
        {
            Log.Append("端口无效。");
            return;
        }

        Busy = true;
        try
        {
            await _session.ConnectAsync(Project.Host.Trim(), port, CancellationToken.None);
        }
        catch (Exception ex)
        {
            Log.Append($"连接失败：{ex.Message}");
        }
        finally
        {
            Busy = false;
        }
    }

    private async Task DisconnectAsync()
    {
        Busy = true;
        try
        {
            await _session.DisconnectAsync();
        }
        finally
        {
            Busy = false;
        }
    }

    private async Task RefreshAsync()
    {
        Busy = true;
        try
        {
            await _session.RefreshProjectAsync(CancellationToken.None);
            await _session.RefreshSelectionAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            Log.Append($"刷新失败：{ex.Message}");
        }
        finally
        {
            Busy = false;
        }
    }

    private async Task UndoAsync()
    {
        if (!_session.IsConnected)
        {
            Log.Append("撤销不可用：尚未连接 Arcade-plus。");
            return;
        }

        try
        {
            string before = DescribeSelection();
            await _session.UndoAsync(CancellationToken.None);
            await _session.RefreshSelectionAsync(CancellationToken.None);
            string after = DescribeSelection();
            Log.Append(before == after
                ? "已请求 A+ 撤销；选择集未变化（撤销栈可能为空，或撤销的不是当前选中物件）。"
                : "已撤销，选择集已更新。");
        }
        catch (Exception ex)
        {
            Log.Append($"撤销失败：{ex.Message}");
        }
    }

    private async Task RedoAsync()
    {
        if (!_session.IsConnected)
        {
            Log.Append("重做不可用：尚未连接 Arcade-plus。");
            return;
        }

        try
        {
            string before = DescribeSelection();
            await _session.RedoAsync(CancellationToken.None);
            await _session.RefreshSelectionAsync(CancellationToken.None);
            string after = DescribeSelection();
            Log.Append(before == after
                ? "已请求 A+ 重做；选择集未变化（重做栈可能为空，或重做的不是当前选中物件）。"
                : "已重做，选择集已更新。");
        }
        catch (Exception ex)
        {
            Log.Append($"重做失败：{ex.Message}");
        }
    }

    private async Task ApplyTransformEditAsync(TransformEditorViewModel editor)
    {
        Busy = true;
        try
        {
            EditOutcome outcome = await _editService.ApplyTransformAsync(
                editor.SelectedKind, editor.CollectParameters(), CancellationToken.None);

            if (outcome.Success)
            {
                string verb = editor.SelectedKind == TransformEditKind.Translate ? "平移" : "缩放";
                Log.Append($"{verb}：修改 {outcome.Applied} 条 arc。");
            }
            else
            {
                Log.Append($"变换失败：{outcome.Error}");
            }
        }
        catch (Exception ex)
        {
            Log.Append($"变换失败：{ex.Message}");
        }
        finally
        {
            Busy = false;
        }
    }

    private async Task ApplySplitEditAsync(SplitEditorViewModel editor)
    {
        Busy = true;
        try
        {
            EditOutcome outcome = await _editService.ApplySplitAsync(
                editor.SelectedKind, editor.CollectParameters(), CancellationToken.None);
            if (outcome.Success)
            {
                Log.Append($"切分：处理 {outcome.Applied} 条原始 arc，生成 {outcome.Created} 条新 arc。");
            }
            else
            {
                Log.Append($"切分失败：{outcome.Error}");
            }
        }
        catch (Exception ex)
        {
            Log.Append($"切分失败：{ex.Message}");
        }
        finally
        {
            Busy = false;
        }
    }

    private async Task ApplyDockEditAsync(DockEditorViewModel editor)
    {
        Busy = true;
        try
        {
            DockRequest request = editor.CreateRequest();
            EditOutcome outcome = await _editService.ApplyDockAsync(request, CancellationToken.None);
            if (outcome.Success)
            {
                Log.Append($"停靠：修改 {outcome.Applied} 条 arc。");
            }
            else
            {
                Log.Append($"停靠失败：{outcome.Error}");
            }
        }
        catch (Exception ex)
        {
            Log.Append($"停靠失败：{ex.Message}");
        }
        finally
        {
            Busy = false;
        }
    }

    private async Task AddReferenceAsync()
    {
        Busy = true;
        try
        {
            DockReferenceGroup group = await _editService.CreateReferenceGroupAsync(
                DockEditor.NextReferenceName, CancellationToken.None);
            DockEditor.AddReference(new DockReferenceGroupViewModel(group));
            Log.Append($"已添加基准组“{group.Name}”：{group.Arcs.Count} 条 arc。");
        }
        catch (Exception ex)
        {
            Log.Append($"添加基准失败：{ex.Message}");
        }
        finally
        {
            Busy = false;
        }
    }

    private async Task SelectReferenceAsync(DockReferenceGroupViewModel reference)
    {
        try
        {
            IReadOnlyList<long> selected = await _editService.SelectReferenceAsync(
                reference.Group, CancellationToken.None);
            await _session.RefreshSelectionAsync(CancellationToken.None);
            Log.Append($"已在 A+ 中选中基准组“{reference.Name}”（{selected.Count} 个物件）。");
        }
        catch (Exception ex)
        {
            Log.Append($"选择基准失败：{ex.Message}");
        }
    }

    private void OpenFolder()
    {
        string? folder = _session.Project.Folder;
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
        {
            Log.Append("工程文件夹不存在。");
            return;
        }

        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
    }

    private static void Exit()
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.Shutdown();
        }
    }

    // ------------------------------------------------------------ 状态同步

    private void OnSessionStateChanged(object? sender, EventArgs e)
    {
        IsConnected = _session.IsConnected;
        StatusText = _session.Connection switch
        {
            ConnectionState.Connecting => "连接中…",
            ConnectionState.Connected => "已连接",
            _ => "未连接"
        };

        Project.Folder = _session.Project.Folder ?? "(未打开工程)";
        Project.Difficulty = _session.Project.DifficultyDisplay;
        Project.AffPath = _session.Project.AffPath ?? "(无)";

        Selection.SetRows(_session.Selection);
        Edit.SetConnected(_session.IsConnected);
        RefreshCommands();
    }

    private void RefreshCommands()
    {
        ConnectCommand.RaiseCanExecuteChanged();
        DisconnectCommand.RaiseCanExecuteChanged();
        RefreshCommand.RaiseCanExecuteChanged();
        UndoCommand.RaiseCanExecuteChanged();
        RedoCommand.RaiseCanExecuteChanged();
        Edit.SetConnected(_session.IsConnected);
        Edit.RefreshAvailability();
    }

    private string DescribeSelection()
        => string.Join("|", _session.Selection.Select(n =>
            $"{n.Id}:{n.Timing}:{n.GetDouble("XStart"):0.####}:{n.GetDouble("XEnd"):0.####}"));
}
