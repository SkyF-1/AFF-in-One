using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using Ao.App.Settings;
using Ao.App.Shortcuts;
using Ao.Bridge;
using Ao.Bridge.V5;
using Ao.Core;
using Ao.Core.Analysis;
using Ao.Core.Editing;
using Ao.Core.Preferences;
using Ao.Core.Session;
using Avalonia;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Threading;

namespace Ao.App.ViewModels;

/// <summary>
/// 主窗口的视图模型：组合工作面板和谱面导览，把界面动作转成业务调用。
/// </summary>
/// <remarks>
/// 停靠/浮动/拖拽是这套自绘面板的核心；业务规则在 <c>Ao.Core</c>。
/// </remarks>
public sealed partial class MainWindowViewModel : ObservableObject, IPanelHost, IAsyncDisposable
{
    private readonly ArcadeSession _session;
    internal ChartSession? DisplayedChart { get; private set; }
    private string? _dockChartId;
    private bool EditingCurrentChart => _session.CanEdit && DisplayedChart == _session.CurrentChart;
    internal ArcadeSession? ShortcutSession => EditingCurrentChart && !Busy && !_stopping.IsCancellationRequested ? _session : null;
    private Task<ClipboardResult>? _clipboardEdit;

    // 原生快捷键不经过编辑队列。只等已经发起的选择变更，防止镜像抢在粘贴之前处理原物件。
    internal async Task<bool> WaitForSelectionAsync()
    {
        try
        {
            if (_clipboardEdit is { IsCompleted: false } edit) return (await edit).Count > 0;
            if (Overview.PendingRangeSelection is { IsCompleted: false } range) await range;
            return true;
        }
        catch (Exception)
        {
            // 发起操作的命令已负责报告失败。跳过依赖本次选择的按键。
            return false;
        }
    }

    private readonly EditService _editService;
    private readonly ChartStatisticsService _statisticsService;
    private readonly PreferencesStore _preferencesStore;
    private readonly WorkspaceState _workspace;
    private readonly RecentChartsState _recentCharts;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly CancellationToken _stopping;
    private Task? _startupTask;
    private Task? _shutdownTask;
    private readonly SemaphoreSlim _editGate = new(1, 1);
    private readonly List<(string Action, KeyGesture Gesture)> _editShortcuts = new();

    private AoPreferences _preferences;
    private string? _lastRecordedAffPath;
    private string _statusText = "未连接";
    private bool _isConnected;
    private bool _busy;
    private DockPosition? _dropTarget;

    /// <summary>创建视图模型、面板与命令。</summary>
    public MainWindowViewModel()
    {
        _stopping = _lifetime.Token;
        _preferencesStore = new PreferencesStore(SettingsPaths.PreferencesFile);
        _preferences = _preferencesStore.Load(out string? preferencesWarning);
        ApplyTheme(_preferences.Appearance.Theme);

        _workspace = WorkspaceStore.Load(SettingsPaths.WorkspaceFile, out string? workspaceWarning);
        _recentCharts = RecentChartsStore.Load(SettingsPaths.RecentChartsFile, out string? recentWarning);

        Log = new LogContentViewModel(_preferences.Logs.MaxLines);
        if (!ApplySkin(_preferences.Appearance.Skin))
            _preferences.Appearance.Skin = string.Empty;

        _session = new ArcadeSession(PostWhileRunning);
        _session.StateChanged += OnSessionStateChanged;
        _session.Log += OnSessionLog;
        _session.Reconnected += OnReconnected;
        _session.ShortcutInvoked += OnShortcutInvoked;
        _session.PointerSplitRequested += OnPointerSplitRequested;
        _session.PointerToolChanged += OnPointerToolChanged;
        _session.FingeringPreviewFailed += OnFingeringPreviewFailed;
        _editService = new EditService(_session);
        _statisticsService = new ChartStatisticsService(_session);
        SelectionFilter = new SelectionFilterViewModel(_session, Log.Append, _stopping);

        ConnectCommand = new AsyncRelayCommand(ConnectAsync, () => !Busy && !_stopping.IsCancellationRequested);
        bool SessionReady() => _session.IsConnected && !Busy && !_stopping.IsCancellationRequested;
        DisconnectCommand = new AsyncRelayCommand(DisconnectAsync,
            () => SessionReady() || _session.Connection == ConnectionState.Reconnecting);
        RefreshCommand = new AsyncRelayCommand(RefreshAsync, SessionReady);
        bool EditReady() => SessionReady() && EditingCurrentChart;
        UndoCommand = new AsyncRelayCommand(UndoAsync, EditReady);
        RedoCommand = new AsyncRelayCommand(RedoAsync, EditReady);
        CutCommand = new AsyncRelayCommand(CutAsync, EditReady);
        CopyCommand = new AsyncRelayCommand(CopyAsync, EditReady);
        PasteCommand = new AsyncRelayCommand(
            PasteAsync,
            () => EditReady() && UsesClipboardPaste);
        OpenPreferencesCommand = new RelayCommand(RequestPreferences);
        OpenShortcutSettingsCommand = new RelayCommand(RequestShortcutSettings);
        OpenStatisticsCommand = new RelayCommand(RequestStatistics);
        ToggleFingeringPreviewCommand = new RelayCommand(ToggleFingeringPreview, CanToggleFingeringPreview);
        SplitToolCommand = new AsyncRelayCommand(() => SetPointerToolAsync(PointerToolMode.Split), EditReady);
        SelectToolCommand = new AsyncRelayCommand(() => SetPointerToolAsync(PointerToolMode.Select), EditReady);
        EndpointToolCommand = new AsyncRelayCommand(() => SetPointerToolAsync(PointerToolMode.Endpoint), EditReady);

        Project = new ProjectContentViewModel(
            ConnectCommand,
            DisconnectCommand,
            OpenPreferencesCommand,
            _preferences.Connection.Host,
            _preferences.Connection.Port);
        Selection = new SelectionContentViewModel(RefreshCommand);
        TransformEditor = new TransformEditorViewModel(ApplyTransformEditAsync, () => _preferences);
        SplitEditor = new SplitEditorViewModel(ApplySplitEditAsync, () => _preferences);
        DockEditor = new DockEditorViewModel(
            ApplyDockEditAsync,
            AddReferenceAsync,
            SelectReferenceAsync);
        Edit = new EditContentViewModel(TransformEditor, SplitEditor, DockEditor, ConnectCommand);
        Overview = new OverviewViewModel(_session);
        Overview.ConfigureNavigation(_preferences.Shortcuts.Navigation);
        Overview.OperationFailed += Log.Append;

        Panels = new ObservableCollection<PanelViewModel>
        {
            new("project", "工程", Project, DockPosition.Left, this),
            new("selection", "选中物件", Selection, DockPosition.Center, this),
            new("edit", "编辑", Edit, DockPosition.Right, this),
            new("log", "日志", Log, DockPosition.Bottom, this),
            new("overview", "谱面导览", Overview, DockPosition.FarRight, this)
        };

        TogglePanelCommand = new RelayCommand<PanelViewModel>(TogglePanel);
        ResetLayoutCommand = new RelayCommand(() => ApplyLayout(StandardLayout));
        CycleThemeCommand = new RelayCommand(CycleTheme);
        OpenFolderCommand = new RelayCommand(OpenFolder);
        ExitCommand = new RelayCommand(() => ExitRequested?.Invoke(this, EventArgs.Empty));

        RestorePanels(_workspace);
        RefreshRecentMenus();
        RefreshEditShortcuts();

        Log.Append("就绪。");
        if (preferencesWarning != null) Log.Append(preferencesWarning);
        if (workspaceWarning != null) Log.Append(workspaceWarning);
        if (recentWarning != null) Log.Append(recentWarning);
    }

    /// <summary>工程面板内容。</summary>
    public ProjectContentViewModel Project { get; }

    /// <summary>选择面板内容。</summary>
    public SelectionContentViewModel Selection { get; }

    /// <summary>类型筛选菜单。</summary>
    public SelectionFilterViewModel SelectionFilter { get; }

    /// <summary>Tap 筛选当前快捷键的菜单提示。</summary>
    public KeyGesture? FilterTapGesture => GetShortcutGesture(EditShortcutCatalog.FilterTap);

    /// <summary>Hold 筛选当前快捷键的菜单提示。</summary>
    public KeyGesture? FilterHoldGesture => GetShortcutGesture(EditShortcutCatalog.FilterHold);

    /// <summary>Arc 筛选当前快捷键的菜单提示。</summary>
    public KeyGesture? FilterArcGesture => GetShortcutGesture(EditShortcutCatalog.FilterArc);

    /// <summary>全选的菜单快捷键提示。</summary>
    public KeyGesture? SelectAllGesture => GetShortcutGesture(EditShortcutCatalog.SelectAll);

    /// <summary>同类型全选的菜单快捷键提示。</summary>
    public KeyGesture? SelectSameTypesGesture => GetShortcutGesture(EditShortcutCatalog.SelectSameTypes);

    /// <summary>切分工具快捷键。</summary>
    public KeyGesture? SplitToolGesture => GetShortcutGesture(EditShortcutCatalog.SplitTool);
    /// <summary>端点编辑快捷键。</summary>
    public KeyGesture? EndpointToolGesture => GetShortcutGesture(EditShortcutCatalog.EndpointTool);
    /// <summary>普通选择快捷键。</summary>
    public KeyGesture? SelectToolGesture => GetShortcutGesture(EditShortcutCatalog.SelectTool);
    /// <summary>切换切分工具。</summary>
    public AsyncRelayCommand SplitToolCommand { get; }
    /// <summary>切换普通选择。</summary>
    public AsyncRelayCommand SelectToolCommand { get; }
    /// <summary>切换端点编辑。</summary>
    public AsyncRelayCommand EndpointToolCommand { get; }
    private PointerToolMode _tool;
    private PointerToolMode Tool
    {
        get => _tool;
        set
        {
            if (!Set(ref _tool, value)) return;
            OnPropertyChanged(nameof(IsSplitTool));
            OnPropertyChanged(nameof(IsSelectTool));
            OnPropertyChanged(nameof(IsEndpointTool));
        }
    }
    /// <summary>A+ 当前使用切分工具。</summary>
    public bool IsSplitTool => Tool == PointerToolMode.Split;
    /// <summary>A+ 当前使用端点编辑。</summary>
    public bool IsEndpointTool => Tool == PointerToolMode.Endpoint;
    /// <summary>A+ 当前使用普通操作。</summary>
    public bool IsSelectTool => Tool == PointerToolMode.Select;

    private void PostWhileRunning(Action action)
        => Dispatcher.UIThread.Post(() => { if (!_stopping.IsCancellationRequested) action(); });

    private void OnReconnected()
    {
        if (_stopping.IsCancellationRequested) return;
        _ = PushClipboardModeAsync();
        _ = PushShortcutConfigAsync();
    }

    private void OnSessionLog(string message) => PostWhileRunning(() => Log.Append(message));

    private void PostChartAction(Action action)
    {
        ChartSession? source = _session.CurrentChart;
        PostWhileRunning(() =>
        {
            if (source != null && source == _session.CurrentChart && EditingCurrentChart) action();
        });
    }

    private void OnPointerToolChanged(object? sender, PointerToolState state)
        => PostChartAction(() => Tool = state.Mode);

    private void OnPointerSplitRequested(object? sender, PointerSplitRequest request)
        => PostChartAction(() => _ = ApplyPointerSplitAsync(request));

    private async Task SetPointerToolAsync(PointerToolMode mode)
    {
        try { await _session.SetPointerToolAsync(mode, _stopping); }
        catch (Exception ex) { Log.Append($"切换操作方式失败：{ex.Message}"); }
    }

    private async Task ApplyPointerSplitAsync(PointerSplitRequest request)
    {
        if (!await TryEnterEditAsync()) return;
        string? error = null;
        try
        {
            if (Busy) { error = "请先结束当前编辑操作。"; return; }
            EditOutcome outcome = await _editService.ApplyPointerSplitAsync(request, _stopping);
            error = outcome.Error;
            Log.Append(outcome.Success
                ? $"切分：处理 {outcome.Applied} 个物件，生成 {outcome.Created} 段。"
                : $"切分失败：{outcome.Error}");
        }
        catch (UnknownEditResultException ex) { error = ex.Message; Log.Append(error); }
        catch (Exception ex) { error = ex.Message; Log.Append($"切分失败：{error}"); }
        finally
        {
            _editGate.Release();
            try
            {
                if (!_stopping.IsCancellationRequested && request.Snapshot.ChartId == _session.CurrentChart?.ChartId)
                    await _session.CompletePointerSplitAsync(request.RequestId, error, _stopping);
            }
            catch (Exception ex) { Log.Append($"切分状态同步失败：{ex.Message}"); }
        }
    }

    private KeyGesture? GetShortcutGesture(string action)
        => _preferences.Shortcuts.Edit.TryGetValue(action, out string? text) &&
            ShortcutGestureHelper.TryParse(text, out KeyGesture? gesture) ? gesture : null;

    /// <summary>编辑面板内容。</summary>
    public EditContentViewModel Edit { get; }

    /// <summary>变换编辑器。</summary>
    public TransformEditorViewModel TransformEditor { get; }

    /// <summary>切分编辑器。</summary>
    public SplitEditorViewModel SplitEditor { get; }

    /// <summary>批量吸附编辑器。</summary>
    public DockEditorViewModel DockEditor { get; }

    /// <summary>日志面板内容。</summary>
    public LogContentViewModel Log { get; }

    /// <summary>谱面导览的同步与浏览状态。</summary>
    public OverviewViewModel Overview { get; }
    /// <summary>工作区最右侧的面板。</summary>
    public PanelViewModel? FarRightPanel => Find(DockPosition.FarRight);
    /// <summary>最右侧是否有停靠面板。</summary>
    public bool HasFarRightPanel => FarRightPanel != null;
    /// <summary>最右侧停靠区域是否为当前拖放目标。</summary>
    public bool IsDropFarRight => _dropTarget == DockPosition.FarRight;

    /// <summary>所有面板。</summary>
    public ObservableCollection<PanelViewModel> Panels { get; }

    /// <summary>“最近所用谱面”的文件夹列表；打开菜单前会重新扫描。</summary>
    public ObservableCollection<RecentFolderMenuItemViewModel> RecentFolders { get; } = new();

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

    /// <summary>剪切当前选择。</summary>
    public AsyncRelayCommand CutCommand { get; }

    /// <summary>拷贝当前选择。</summary>
    public AsyncRelayCommand CopyCommand { get; }

    /// <summary>粘贴 AO 剪贴板（仅“剪贴版”偏好下可用）。</summary>
    public AsyncRelayCommand PasteCommand { get; }

    /// <summary>打开/关闭某个面板。</summary>
    public RelayCommand<PanelViewModel> TogglePanelCommand { get; }

    /// <summary>恢复默认布局。</summary>
    public RelayCommand ResetLayoutCommand { get; }

    /// <summary>循环切换主题：跟随系统 → 浅色 → 深色。</summary>
    public RelayCommand CycleThemeCommand { get; }

    /// <summary>打开首选项。</summary>
    public RelayCommand OpenPreferencesCommand { get; }

    /// <summary>打开快捷键设置。</summary>
    public RelayCommand OpenShortcutSettingsCommand { get; }

    /// <summary>打开谱面统计信息。</summary>
    public RelayCommand OpenStatisticsCommand { get; }

    /// <summary>打开工程文件夹。</summary>
    public RelayCommand OpenFolderCommand { get; }

    /// <summary>退出程序。</summary>
    public RelayCommand ExitCommand { get; }

    /// <summary>请求主窗口按正常关闭流程退出。</summary>
    public event EventHandler? ExitRequested;

    /// <summary>请求打开首选项对话框；由主窗口负责创建对话框。</summary>
    public event EventHandler? PreferencesRequested;

    /// <summary>请求打开快捷键设置对话框；由主窗口负责创建对话框。</summary>
    public event EventHandler? ShortcutSettingsRequested;

    /// <summary>请求打开统计信息窗口；由主窗口负责创建窗口。</summary>
    public event EventHandler? StatisticsRequested;

    /// <summary>请求选择 aff 文件；由主窗口负责弹出文件选择器。</summary>
    public event EventHandler? OpenChartFileRequested;

    /// <summary>当前生效的首选项（只读使用；修改请通过 <see cref="CommitPreferences"/>）。</summary>
    public AoPreferences Preferences => _preferences;

    /// <summary>是否使用 AO 剪贴板完成剪切/拷贝/粘贴。</summary>
    private bool UsesClipboardPaste => _preferences.Clipboard.PasteMode == PastePreference.Clipboard;

    /// <summary>启动时恢复的工作区状态。</summary>
    public WorkspaceState Workspace => _workspace;

    /// <summary>状态栏文字。</summary>
    public string StatusText
    {
        get => _statusText;
        private set { if (Set(ref _statusText, value)) OnPropertyChanged(nameof(ConnectLabel)); }
    }

    /// <summary>工具栏连接按钮。</summary>
    public string ConnectLabel => StatusText == "连接中…" ? StatusText : "连接 A+";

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
    public string ThemeLabel => _preferences.Appearance.Theme switch
    {
        ThemePreference.Light => "主题：浅色",
        ThemePreference.Dark => "主题：深色",
        _ => "主题：跟随系统"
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
        OnPropertyChanged(nameof(IsDropFarRight));
    }

    /// <summary>停止接收命令，等待正在使用编辑锁的操作和连接任务退出后再释放会话。</summary>
    public ValueTask DisposeAsync() => new(_shutdownTask ??= ShutdownAsync());

    private async Task ShutdownAsync()
    {
        _session.StateChanged -= OnSessionStateChanged;
        _session.Log -= OnSessionLog;
        _session.Reconnected -= OnReconnected;
        _session.ShortcutInvoked -= OnShortcutInvoked;
        _session.PointerSplitRequested -= OnPointerSplitRequested;
        _session.PointerToolChanged -= OnPointerToolChanged;
        _session.FingeringPreviewFailed -= OnFingeringPreviewFailed;
        _lifetime.Cancel();
        ResetFingeringPreview();
        try
        {
            await Task.WhenAll(Overview.DisposeAsync().AsTask(), _startupTask ?? Task.CompletedTask,
                ConnectCommand.Execution, DisconnectCommand.Execution, _fingeringTask, _editGate.WaitAsync());
        }
        finally
        {
            _editGate.Dispose();
            _lifetime.Dispose();
            await _session.DisposeAsync();
            IsConnected = false;
            Tool = PointerToolMode.Select;
            StatusText = "未连接";
        }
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
        if (!panel.IsOpen) return;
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
            ClosePanel(panel);
            return;
        }
        panel.IsOpen = true;
        EnsureDock(panel);
        RefreshZones();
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
        OnPropertyChanged(nameof(FarRightPanel));
        OnPropertyChanged(nameof(HasFarRightPanel));
        OnPropertyChanged(nameof(LeftPanel));
        OnPropertyChanged(nameof(CenterPanel));
        OnPropertyChanged(nameof(RightPanel));
        OnPropertyChanged(nameof(BottomPanel));
        OnPropertyChanged(nameof(HasLeftPanel));
        OnPropertyChanged(nameof(HasCenterPanel));
        OnPropertyChanged(nameof(HasRightPanel));
        OnPropertyChanged(nameof(HasBottomPanel));
    }

    // ------------------------------------------------------------ 首选项与工作区

    private void CycleTheme()
    {
        ThemePreference next = _preferences.Appearance.Theme switch
        {
            ThemePreference.System => ThemePreference.Light,
            ThemePreference.Light => ThemePreference.Dark,
            _ => ThemePreference.System
        };

        AoPreferences updated = _preferences.Clone();
        updated.Appearance.Theme = next;
        string? error = SavePreferences(updated, logSuccess: false);
        if (error != null) Log.Append(error);
    }

    private void RequestPreferences() => PreferencesRequested?.Invoke(this, EventArgs.Empty);

    private void RequestShortcutSettings() => ShortcutSettingsRequested?.Invoke(this, EventArgs.Empty);

    private void RequestStatistics() => StatisticsRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>读取当前谱面的统计报告。</summary>
    /// <param name="ct">取消标记。</param>
    /// <returns>统计报告。</returns>
    public async Task<ChartStatisticsReport> LoadChartStatisticsAsync(CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _stopping);
        return await _statisticsService.LoadAsync(linked.Token);
    }

    /// <summary>请求主窗口弹出 aff 文件选择器（供快捷键调用）。</summary>
    public void RequestOpenChartFile() => OpenChartFileRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>提交首选项：保存成功后才生效。</summary>
    /// <param name="preferences">新的首选项。</param>
    /// <returns>成功时为 <c>null</c>，否则为错误说明。</returns>
    public string? CommitPreferences(AoPreferences preferences) => SavePreferences(preferences, logSuccess: true);

    /// <summary>提交编辑快捷键：保存成功后才生效。</summary>
    /// <param name="shortcuts">新的快捷键配置。</param>
    /// <returns>成功时为 <c>null</c>，否则为错误说明。</returns>
    public string? CommitShortcutSettings(ShortcutPreferences shortcuts)
    {
        AoPreferences updated = _preferences.Clone();
        updated.Shortcuts = new ShortcutPreferences
        {
            Edit = new Dictionary<string, string>(shortcuts.Edit, StringComparer.Ordinal),
            Navigation = new Dictionary<string, string>(shortcuts.Navigation, StringComparer.Ordinal)
        };
        return SavePreferences(updated, logSuccess: true);
    }

    private string? SavePreferences(AoPreferences preferences, bool logSuccess)
    {
        AoPreferences updated = preferences.Clone();
        updated.Normalize();

        string? navigationConflict = Ao.Core.Navigation.NavigationShortcutCatalog.FindConflict(updated.Shortcuts.Navigation);
        if (navigationConflict != null) return navigationConflict;
        string? error = _preferencesStore.Save(updated);
        if (error != null) return $"保存首选项失败：{error}";

        _preferences = updated;
        Overview.ConfigureNavigation(updated.Shortcuts.Navigation);
        ApplyTheme(updated.Appearance.Theme);
        ApplySkin(updated.Appearance.Skin);
        Log.MaxLines = updated.Logs.MaxLines;
        Project.SetConnection(updated.Connection.Host, updated.Connection.Port);
        OnPropertyChanged(nameof(ThemeLabel));
        OnPropertyChanged(nameof(Preferences));
        PasteCommand.RaiseCanExecuteChanged();
        RefreshEditShortcuts();
        _ = PushClipboardModeAsync();
        _ = PushShortcutConfigAsync();
        if (logSuccess) Log.Append("首选项已保存。");
        return null;
    }

    /// <summary>即时预览主题，不写入配置。</summary>
    /// <param name="theme">主题。</param>
    public void PreviewTheme(ThemePreference theme) => ApplyTheme(theme);

    // 同 ID 的包也可能刚刚被用户更新。
    internal void PreviewSkin(string id) => ApplySkin(id, reload: true);

    // 文件移除立即生效，只清理已提交的皮肤选择，保留对话框内其他尚未应用的编辑。
    internal string? ForgetRemovedSkin(string id)
    {
        if (_preferences.Appearance.Skin != id) return null;
        _preferences.Appearance.Skin = "";
        OnPropertyChanged(nameof(Preferences));
        return _preferencesStore.Save(_preferences.Clone());
    }

    private bool ApplySkin(string id, bool reload = false)
    {
        if (Application.Current is not App app) return true;
        string? warning = app.InterfaceSkins.Apply(id, reload);
        if (warning == null) return true;
        Log.Append(warning);
        return false;
    }

    private static void ApplyTheme(ThemePreference theme)
    {
        if (Application.Current == null) return;

        Application.Current.RequestedThemeVariant = theme switch
        {
            ThemePreference.Light => ThemeVariant.Light,
            ThemePreference.Dark => ThemeVariant.Dark,
            _ => ThemeVariant.Default
        };
    }

    /// <summary>保存窗口与面板布局；由主窗口在关闭时调用。</summary>
    /// <param name="leftWidth">左侧面板宽度。</param>
    /// <param name="rightWidth">右侧面板宽度。</param>
    /// <param name="bottomHeight">底部面板高度。</param>
    /// <param name="windowWidth">主窗口宽度。</param>
    /// <param name="windowHeight">主窗口高度。</param>
    /// <param name="windowX">主窗口 X 坐标。</param>
    /// <param name="windowY">主窗口 Y 坐标。</param>
    /// <param name="maximized">主窗口是否最大化。</param>
    /// <param name="overviewWidth">右侧导航区域宽度。</param>
    public void SaveWorkspace(
        double leftWidth,
        double rightWidth,
        double bottomHeight,
        double windowWidth,
        double windowHeight,
        int windowX,
        int windowY,
        bool maximized,
        double overviewWidth = 240)
    {
        _workspace.LeftWidth = leftWidth;
        _workspace.RightWidth = rightWidth;
        _workspace.OverviewWidth = overviewWidth;
        _workspace.BottomHeight = bottomHeight;
        _workspace.WindowWidth = windowWidth;
        _workspace.WindowHeight = windowHeight;
        _workspace.WindowX = windowX;
        _workspace.WindowY = windowY;
        _workspace.WindowMaximized = maximized;
        _workspace.Panels = CapturePanels();

        string? error = WorkspaceStore.Save(SettingsPaths.WorkspaceFile, _workspace);
        if (error != null) Log.Append($"保存窗口布局失败：{error}");
    }

    private enum ArcadeStartState
    {
        NotRunning,
        AlreadyRunning,
        Launched
    }

    /// <summary>启动序列：按需启动 Arcade-plus，等主线程就绪后再连接。</summary>
    public Task StartupSequenceAsync() => _startupTask ??= StartAsync();

    private async Task StartAsync()
    {
        var stopwatch = Stopwatch.StartNew();
        CancellationToken cancellationToken = _stopping;

        ArcadeStartState state = ArcadeStartState.NotRunning;
        if (_preferences.Connection.LaunchArcadeOnStartup)
            state = await LaunchArcadeIfNeededAsync(stopwatch, cancellationToken);

        if (!_preferences.Connection.LaunchArcadeOnStartup && !_preferences.Connection.AutoConnect) return;

        await ConnectWhenBridgeReadyAsync(state, stopwatch, cancellationToken);

        if (state == ArcadeStartState.Launched &&
            _preferences.Connection.LaunchArcadeOnStartup &&
            _preferences.Connection.OpenLastChartOnStartup &&
            _session.IsConnected &&
            !cancellationToken.IsCancellationRequested)
        {
            await OpenLastChartOnStartupAsync(cancellationToken);
        }
    }

    private async Task<ArcadeStartState> LaunchArcadeIfNeededAsync(
        Stopwatch stopwatch,
        CancellationToken cancellationToken)
    {
        if (_session.IsConnected) return ArcadeStartState.AlreadyRunning;

        string path = _preferences.Connection.ArcadePlusPath;
        string processName = GetArcadeProcessName(path);

        if (IsBridgePortListening(_preferences.Connection.Port) || IsProcessRunning(processName))
        {
            Log.Append("检测到 Arcade-plus 已在运行，跳过启动。");
            return ArcadeStartState.AlreadyRunning;
        }

        if (!IsValidArcadePath(path))
        {
            Log.Append($"未启动 Arcade-plus：路径无效或不存在（{path}）。请在“文件 → 首选项…”中重新选择。");
            return ArcadeStartState.NotRunning;
        }

        try
        {
            var info = new ProcessStartInfo
            {
                FileName = path,
                WorkingDirectory = Path.GetDirectoryName(path)!,
                UseShellExecute = false,
                CreateNoWindow = true,
                // BepInEx 5 在 Unity 6 上退出时可能在 Mono 清理阶段崩溃；
                // 数据已保存，这里只抑制 Unity 的崩溃对话框。
                Arguments = $"--ao-bridge={_preferences.Connection.Port} -silent-crashes"
            };

            using Process? process = Process.Start(info);
            if (process == null)
            {
                Log.Append("启动 Arcade-plus 失败：系统没有返回进程信息。");
                return ArcadeStartState.NotRunning;
            }

            Log.Append($"已启动 Arcade-plus（PID {process.Id}，+{stopwatch.ElapsedMilliseconds} ms）：{path}");

            // 只做一次很短的崩溃检查；正常初始化交给后续 ping 等待。
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(300), cancellationToken);

                bool exited;
                try
                {
                    exited = process.HasExited;
                }
                catch
                {
                    // 进程可能以更高权限运行，无法查询状态；这不影响后续连接尝试。
                    exited = false;
                }

                if (exited)
                {
                    int exitCode = 0;
                    try
                    {
                        exitCode = process.ExitCode;
                    }
                    catch
                    {
                        // 忽略退出码读取失败。
                    }

                    Log.Append($"Arcade-plus 启动后立即退出（退出码 {exitCode}）。请检查运行环境或安全软件拦截。");
                    return ArcadeStartState.NotRunning;
                }
            }
            catch (OperationCanceledException)
            {
                return ArcadeStartState.NotRunning;
            }

            return ArcadeStartState.Launched;
        }
        catch (Exception ex)
        {
            Log.Append($"启动 Arcade-plus 失败：{ex.Message}");
            return ArcadeStartState.NotRunning;
        }
    }

    private async Task ConnectWhenBridgeReadyAsync(
        ArcadeStartState state,
        Stopwatch stopwatch,
        CancellationToken cancellationToken)
    {
        if (_session.IsConnected || cancellationToken.IsCancellationRequested) return;

        string host = _preferences.Connection.Host;
        int port = _preferences.Connection.Port;

        // 已启动或已在运行的 A+ 给足初始化时间；完全没检测到进程时不必空等。
        TimeSpan timeout = state is ArcadeStartState.Launched or ArcadeStartState.AlreadyRunning
            ? TimeSpan.FromSeconds(60)
            : TimeSpan.FromSeconds(8);

        if (state == ArcadeStartState.Launched)
            Log.Append($"等待 Arcade-plus 主线程就绪（{host}:{port}，最多 60 秒）…");

        PingInfo? ping = await BridgeProbe.WaitForReadyAsync(host, port, timeout, cancellationToken);
        if (cancellationToken.IsCancellationRequested) return;

        if (ping == null)
        {
            Log.Append($"Arcade-plus 未在 {timeout.TotalSeconds:0} 秒内响应。请确认选择的是带 BepInEx 补丁的目录，且日志中出现 “AO bridge listening”。");
            return;
        }

        string readyNote = ping.Ready switch
        {
            true => "，编辑器已就绪",
            false => "，编辑器尚未就绪（连接后打开工程会自动刷新）",
            null => "（旧版补丁，无就绪标志）"
        };
        Log.Append($"Arcade-plus 主线程已响应（+{stopwatch.ElapsedMilliseconds} ms{readyNote}）。");

        if (_session.IsConnected) return;

        const int startupTimeoutMs = 10000;
        string? lastError = null;

        for (int attempt = 1; attempt <= 3 && !cancellationToken.IsCancellationRequested; attempt++)
        {
            if (_session.IsConnected) return;

            lastError = await TryConnectAsync(startupTimeoutMs);
            if (lastError == null)
            {
                Log.Append($"启动连接完成（+{stopwatch.ElapsedMilliseconds} ms）。");
                return;
            }

            if (attempt < 3)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }

        if (!cancellationToken.IsCancellationRequested && lastError != null)
            Log.Append($"启动后连接失败：{lastError}");
    }

    /// <summary>
    /// 启动序列的最后一步：让刚由 AO 启动的 A+ 打开最近使用的谱面。
    /// A+ 的编辑器可能晚于桥接就绪，因此“尚未就绪”会短暂重试。
    /// </summary>
    private async Task OpenLastChartOnStartupAsync(CancellationToken cancellationToken)
    {
        RecentChartEntry? last = _recentCharts.Entries
            .OrderByDescending(entry => entry.LastUsed)
            .FirstOrDefault(entry => File.Exists(entry.AffPath));

        if (last == null)
        {
            Log.Append("启动设置：没有可打开的上次谱面。");
            return;
        }

        if (!TryParseDifficulty(last.AffPath, out int difficulty))
        {
            Log.Append($"启动设置：上次谱面不是可打开的 0.aff–4.aff（{last.AffPath}）。");
            return;
        }

        string folder = Path.GetDirectoryName(last.AffPath)!;
        Log.Append($"启动设置：正在打开上次编辑的谱面 {last.AffPath}…");

        const int maxAttempts = 20;
        var libraryBpm = await LibraryBpmAsync(folder);
        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            if (cancellationToken.IsCancellationRequested) return;

            try
            {
                OpenChartResult result = await _session.OpenChartAsync(folder, difficulty, cancellationToken, libraryBpm);
                Log.Append($"已请求 Arcade-plus 打开 {result.AffPath ?? last.AffPath}。");
                return;
            }
            catch (UnknownEditResultException ex)
            {
                Log.Append(ex.Message);
                return;
            }
            catch (BridgeException ex) when (attempt < maxAttempts && IsEditorPending(ex.Message))
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
            catch (BridgeException ex)
            {
                Log.Append(ex.Message.Contains("unknown method", StringComparison.OrdinalIgnoreCase)
                    ? "打开上次谱面失败：Arcade-plus 的桥接补丁版本过旧，请更新 BepInEx 插件。"
                    : $"打开上次谱面失败：{ex.Message}");
                return;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                Log.Append($"打开上次谱面失败：{ex.Message}");
                return;
            }
        }
    }

    private static bool IsEditorPending(string message)
        => message.Contains("尚未就绪", StringComparison.Ordinal) ||
           message.Contains("正在加载谱面", StringComparison.Ordinal);

    private static bool IsValidArcadePath(string path)
        => !string.IsNullOrWhiteSpace(path)
           && File.Exists(path)
           && string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase);

    private static string GetArcadeProcessName(string path)
    {
        string? name = string.IsNullOrWhiteSpace(path) ? null : Path.GetFileNameWithoutExtension(path);
        return string.IsNullOrWhiteSpace(name) ? "Arcade-plus" : name;
    }

    private static bool IsProcessRunning(string processName)
    {
        try
        {
            Process[] processes = Process.GetProcessesByName(processName);
            try
            {
                foreach (Process process in processes)
                {
                    try
                    {
                        if (process.HasExited) continue;

                        // 退出崩溃可能留下没有线程的僵尸进程；不能让它阻止新的启动。
                        if (process.Threads.Count > 0) return true;
                    }
                    catch
                    {
                        // 无法读取状态时忽略该进程。
                    }
                }

                return false;
            }
            finally
            {
                foreach (Process process in processes) process.Dispose();
            }
        }
        catch
        {
            return false;
        }
    }

    private static bool IsBridgePortListening(int port)
    {
        try
        {
            return IPGlobalProperties.GetIPGlobalProperties()
                .GetActiveTcpListeners()
                .Any(endpoint => endpoint.Port == port && IPAddress.IsLoopback(endpoint.Address));
        }
        catch
        {
            return false;
        }
    }

    // ------------------------------------------------------------ 命令实现

    private async Task ConnectAsync()
    {
        string? error = await TryConnectAsync(_preferences.Connection.TimeoutMs);
        if (error != null) Log.Append(error);
    }

    private async Task<string?> TryConnectAsync(int timeoutMs)
    {
        string host = _preferences.Connection.Host;
        int port = _preferences.Connection.Port;

        Busy = true;
        try
        {
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_stopping);
            cancellation.CancelAfter(timeoutMs);
            await _session.ConnectAsync(host, port, cancellation.Token);
            await PushClipboardModeAsync();
            await PushShortcutConfigAsync();
            return null;
        }
        catch (OperationCanceledException)
        {
            return $"连接超时：{host}:{port}（{timeoutMs} ms）。";
        }
        catch (Exception ex)
        {
            return $"连接失败：{ex.Message}";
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

    /// <summary>把当前粘贴偏好推送给桥接插件；失败只记日志，不影响连接。</summary>
    private async Task PushClipboardModeAsync()
    {
        if (!_session.IsConnected) return;

        try
        {
            await _session.ConfigureClipboardAsync(
                UsesClipboardPaste ? "clipboard" : "native",
                _stopping);
        }
        catch (Exception ex)
        {
            Log.Append($"同步粘贴偏好失败：{ex.Message}");
        }
    }

    /// <summary>把编辑快捷键推送给桥接插件；失败只记日志。</summary>
    private async Task PushShortcutConfigAsync()
    {
        if (!_session.IsConnected) return;

        var bindings = new List<ShortcutBindingDto>();
        foreach (EditShortcutDefinition definition in EditShortcutCatalog.All)
        {
            string text = _preferences.Shortcuts.Edit.TryGetValue(definition.Id, out string? value)
                ? value ?? ""
                : "";
            if (!ShortcutGestureHelper.TryParse(text, out KeyGesture? gesture) || gesture == null) continue;

            string? unityKey = ShortcutGestureHelper.ToUnityKeyName(gesture.Key);
            if (unityKey == null) continue;

            bindings.Add(new ShortcutBindingDto
            {
                Action = definition.Id,
                Key = unityKey,
                Ctrl = (gesture.KeyModifiers & KeyModifiers.Control) != 0,
                Shift = (gesture.KeyModifiers & KeyModifiers.Shift) != 0,
                Alt = (gesture.KeyModifiers & KeyModifiers.Alt) != 0
            });
        }

        try
        {
            await _session.ConfigureShortcutsAsync(bindings, _stopping);
        }
        catch (Exception ex)
        {
            Log.Append($"同步快捷键失败：{ex.Message}");
        }
    }

    private async Task RefreshAsync()
    {
        Busy = true;
        try
        {
            await _session.RefreshProjectAsync(_stopping);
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

    private static string DescribeEditError(string operation, Exception error)
        => error is UnknownEditResultException ? error.Message : $"{operation}失败，{error.Message}";

    private async Task UndoAsync()
    {
        if (!_session.IsConnected)
        {
            Log.Append("还原不可用：尚未连接 Arcade-plus。");
            return;
        }

        try
        {
            string before = DescribeSelection();
            await _session.UndoAsync(_stopping);
            if (_session.IsSynchronizing) return;
            string after = DescribeSelection();
            Log.Append(before == after
                ? "已请求 A+ 还原；选择集未变化（撤销栈可能为空，或还原的不是当前选中物件）。"
                : "已还原，选择集已更新。");
        }
        catch (Exception ex)
        {
            Log.Append(DescribeEditError("还原", ex));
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
            await _session.RedoAsync(_stopping);
            if (_session.IsSynchronizing) return;
            string after = DescribeSelection();
            Log.Append(before == after
                ? "已请求 A+ 重做；选择集未变化（重做栈可能为空，或重做的不是当前选中物件）。"
                : "已重做，选择集已更新。");
        }
        catch (Exception ex)
        {
            Log.Append(DescribeEditError("重做", ex));
        }
    }

    private async Task CutAsync()
    {
        if (!_session.IsConnected)
        {
            Log.Append("剪切不可用：尚未连接 Arcade-plus。");
            return;
        }

        try
        {
            if (UsesClipboardPaste)
            {
                _clipboardEdit = _session.CutSelectionAsync(_stopping);
                ClipboardResult result = await _clipboardEdit;
                Log.Append(result.Count > 0
                    ? $"已剪切 {result.Count} 个物件。"
                    : "没有可剪切的物件，剪贴板未变。");
            }
            else
            {
                await _session.NativeCutAsync(_stopping);
                Log.Append("已请求 A+ 剪切：请在 A+ 中点击目标时间落点。");
            }
        }
        catch (Exception ex)
        {
            Log.Append(DescribeEditError("剪切", ex));
        }
    }

    private async Task CopyAsync()
    {
        if (!_session.IsConnected)
        {
            Log.Append("拷贝不可用：尚未连接 Arcade-plus。");
            return;
        }

        try
        {
            if (UsesClipboardPaste)
            {
                ClipboardResult result = await _session.CopySelectionAsync(_stopping);
                Log.Append(result.Count > 0
                    ? $"已复制 {result.Count} 个物件。"
                    : "没有可复制的物件，剪贴板未变。");
            }
            else
            {
                await _session.NativeCopyAsync(_stopping);
                Log.Append("已请求 A+ 复制：请在 A+ 中点击目标时间落点。");
            }
        }
        catch (Exception ex)
        {
            Log.Append($"拷贝失败：{ex.Message}");
        }
    }

    private async Task PasteAsync()
    {
        if (!_session.IsConnected)
        {
            Log.Append("粘贴不可用：尚未连接 Arcade-plus。");
            return;
        }

        if (!UsesClipboardPaste)
        {
            Log.Append("原版粘贴偏好下没有独立粘贴：请先在 A+ 中复制并点击时间线，或在首选项切换为剪贴版。");
            return;
        }

        try
        {
            _clipboardEdit = _session.PasteSelectionAsync(_stopping);
            ClipboardResult result = await _clipboardEdit;
            Log.Append(result.Count > 0
                ? $"已在 {result.Timing} ms 粘贴 {result.Count} 个物件。"
                : "剪贴板中没有可粘贴的物件。");
        }
        catch (Exception ex)
        {
            Log.Append(DescribeEditError("粘贴", ex));
        }
    }

    /// <summary>按当前偏好重新解析编辑快捷键。</summary>
    private void RefreshEditShortcuts()
    {
        _editShortcuts.Clear();
        foreach (EditShortcutDefinition definition in EditShortcutCatalog.All)
        {
            string text = _preferences.Shortcuts.Edit.TryGetValue(definition.Id, out string? value)
                ? value ?? ""
                : "";
            if (ShortcutGestureHelper.TryParse(text, out KeyGesture? gesture) && gesture != null)
            {
                _editShortcuts.Add((definition.Id, gesture));
            }
        }
        OnPropertyChanged(nameof(FilterTapGesture));
        OnPropertyChanged(nameof(FilterHoldGesture));
        OnPropertyChanged(nameof(FilterArcGesture));
        OnPropertyChanged(nameof(SelectAllGesture));
        OnPropertyChanged(nameof(SelectSameTypesGesture));
        OnPropertyChanged(nameof(SplitToolGesture));
        OnPropertyChanged(nameof(EndpointToolGesture));
        OnPropertyChanged(nameof(SelectToolGesture));
    }

    /// <summary>按当前命令键匹配编辑快捷键；命中时执行并返回 <c>true</c>。</summary>
    /// <param name="key">按键。</param>
    /// <param name="modifiers">修饰键，必须完全一致。</param>
    public bool TryHandleEditShortcut(Key key, KeyModifiers modifiers)
    {
        // 新菜单的访问符优先于旧配置中可能存在的 Alt+S 编辑绑定。
        if (key == Key.S && modifiers == KeyModifiers.Alt) return false;
        foreach ((string action, KeyGesture gesture) in _editShortcuts)
        {
            if (gesture.Key != key || gesture.KeyModifiers != modifiers) continue;
            ExecuteEditShortcut(action);
            return true;
        }

        return false;
    }

    private void OnShortcutInvoked(object? sender, string action)
        => PostChartAction(() => ExecuteEditShortcut(action));

    private void ExecuteEditShortcut(string action)
    {
        if (_stopping.IsCancellationRequested || !EditingCurrentChart || Busy) return;

        double step = _preferences.Editing.TranslateStep;
        switch (action)
        {
            case EditShortcutCatalog.TranslateLeft:
                _ = TranslateStepAsync(-step, 0);
                break;
            case EditShortcutCatalog.TranslateRight:
                _ = TranslateStepAsync(step, 0);
                break;
            case EditShortcutCatalog.TranslateUp:
                _ = TranslateStepAsync(0, step);
                break;
            case EditShortcutCatalog.TranslateDown:
                _ = TranslateStepAsync(0, -step);
                break;
            case EditShortcutCatalog.QuickSplit:
                _ = QuickSplitAsync();
                break;
            case EditShortcutCatalog.SplitTool:
                _ = SetPointerToolAsync(PointerToolMode.Split);
                break;
            case EditShortcutCatalog.EndpointTool:
                _ = SetPointerToolAsync(PointerToolMode.Endpoint);
                break;
            case EditShortcutCatalog.SelectTool:
                _ = SetPointerToolAsync(PointerToolMode.Select);
                break;
            case EditShortcutCatalog.FilterTap:
                if (SelectionFilter.ToggleTapCommand.CanExecute(null)) SelectionFilter.ToggleTapCommand.Execute(null);
                break;
            case EditShortcutCatalog.FilterHold:
                if (SelectionFilter.ToggleHoldCommand.CanExecute(null)) SelectionFilter.ToggleHoldCommand.Execute(null);
                break;
            case EditShortcutCatalog.FilterArc:
                if (SelectionFilter.ToggleArcCommand.CanExecute(null)) SelectionFilter.ToggleArcCommand.Execute(null);
                break;
            case EditShortcutCatalog.SelectAll:
                if (SelectionFilter.SelectAllCommand.CanExecute(null)) SelectionFilter.SelectAllCommand.Execute(null);
                break;
            case EditShortcutCatalog.SelectSameTypes:
                if (SelectionFilter.SelectSameTypesCommand.CanExecute(null)) SelectionFilter.SelectSameTypesCommand.Execute(null);
                break;
        }
    }

    private async Task<bool> TryEnterEditAsync()
    {
        if (_stopping.IsCancellationRequested || !EditingCurrentChart) return false;
        ChartSession? source = DisplayedChart;
        try
        {
            await _editGate.WaitAsync(_stopping);
            if (source == _session.CurrentChart && EditingCurrentChart) return true;
            _editGate.Release();
            return false;
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
        {
            return false;
        }
    }

    private async Task TranslateStepAsync(double dx, double dy)
    {
        if (!await TryEnterEditAsync()) return;
        try
        {
            if (Busy) return;

            var parameters = new Dictionary<string, double>
            {
                [EditService.TranslateXKey] = dx,
                [EditService.TranslateYKey] = dy
            };

            EditOutcome outcome = await _editService.ApplyTransformAsync(
                TransformEditKind.Translate, parameters, _stopping);

            // 没有选中 Arc 是快捷键的常态，静默忽略；其他失败记日志。
            if (!outcome.Success &&
                !string.IsNullOrEmpty(outcome.Error) &&
                !outcome.Error.Contains("没有 Arc", StringComparison.Ordinal))
            {
                Log.Append($"平移失败：{outcome.Error}");
            }
        }
        catch (Exception ex)
        {
            Log.Append(DescribeEditError("平移", ex));
        }
        finally
        {
            _editGate.Release();
        }
    }

    private async Task QuickSplitAsync()
    {
        if (!await TryEnterEditAsync()) return;
        try
        {
            if (Busy) return;

            EditOutcome outcome = await _editService.ApplySplitAsync(
                SplitEditKind.BeatSubdivision,
                new Dictionary<string, double>(),
                _stopping);

            Log.Append(outcome.Success
                ? $"快速切分：处理 {outcome.Applied} 条原始 arc，生成 {outcome.Created} 条新 arc。"
                : $"快速切分失败：{outcome.Error}");
        }
        catch (Exception ex)
        {
            Log.Append(DescribeEditError("快速切分", ex));
        }
        finally
        {
            _editGate.Release();
        }
    }

    private async Task<T> RunEditExclusiveAsync<T>(Func<Task<T>> action)
    {
        if (!await TryEnterEditAsync()) throw new BridgeException("谱面已变化，请重新操作。");
        try
        {
            return await action();
        }
        finally
        {
            _editGate.Release();
        }
    }

    private void ReportEdit(string message, bool failed = false)
    {
        Edit.Report(message, failed);
        Log.Append(message);
    }

    private async Task ApplyTransformEditAsync(TransformEditorViewModel editor)
    {
        Busy = true;
        try
        {
            EditOutcome outcome = await RunEditExclusiveAsync(() => _editService.ApplyTransformAsync(
                editor.SelectedKind, editor.CollectParameters(), _stopping));

            if (outcome.Success)
            {
                string verb = editor.SelectedKind == TransformEditKind.Translate ? "平移" : "缩放";
                ReportEdit($"{verb}：修改 {outcome.Applied} 条 arc。");
            }
            else
            {
                ReportEdit($"变换失败：{outcome.Error}", failed: true);
            }
        }
        catch (Exception ex)
        {
            ReportEdit(DescribeEditError("变换", ex), failed: true);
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
            EditOutcome outcome = await RunEditExclusiveAsync(() => _editService.ApplySplitAsync(
                editor.SelectedKind, editor.CollectParameters(), _stopping));
            if (outcome.Success)
            {
                ReportEdit($"切分：处理 {outcome.Applied} 条原始 arc，生成 {outcome.Created} 条新 arc。");
            }
            else
            {
                ReportEdit($"切分失败：{outcome.Error}", failed: true);
            }
        }
        catch (Exception ex)
        {
            ReportEdit(DescribeEditError("切分", ex), failed: true);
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
            EditOutcome outcome = await RunEditExclusiveAsync(() =>
                _editService.ApplyDockAsync(request, _stopping));
            if (outcome.Success)
            {
                ReportEdit($"批量吸附：修改 {outcome.Applied} 条 arc。");
            }
            else
            {
                ReportEdit($"批量吸附失败：{outcome.Error}", failed: true);
            }
        }
        catch (Exception ex)
        {
            ReportEdit(DescribeEditError("批量吸附", ex), failed: true);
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
            if (!EditingCurrentChart) return;
            ChartSession? source = DisplayedChart;
            DockReferenceGroup group = await _editService.CreateReferenceGroupAsync(
                DockEditor.NextReferenceName, _stopping);
            if (source != _session.CurrentChart || group.ChartId != source?.ChartId) return;
            DockEditor.AddReference(new DockReferenceGroupViewModel(group));
            ReportEdit($"已添加基准组“{group.Name}”：{group.Arcs.Count} 条 arc。");
        }
        catch (Exception ex)
        {
            ReportEdit($"添加基准失败：{ex.Message}", failed: true);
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
                reference.Group, _stopping);
            await _session.RefreshSelectionAsync(_stopping);
            ReportEdit($"已在 A+ 中选中基准组“{reference.Name}”（{selected.Count} 个物件）。");
        }
        catch (Exception ex)
        {
            ReportEdit($"选择基准失败：{ex.Message}", failed: true);
        }
    }

    /// <summary>
    /// 重新扫描“最近所用谱面”的文件夹，让菜单反映磁盘上新增或删除的 aff 文件。
    /// </summary>
    public void RefreshRecentMenus()
    {
        RecentFolders.Clear();

        foreach (string folder in RecentChartsStore.FolderOrder(_recentCharts))
        {
            var item = new RecentFolderMenuItemViewModel(folder, OpenChartFromMenu);
            if (item.HasCharts) RecentFolders.Add(item);
        }
    }

    /// <summary>让 Arcade-plus 打开一个 aff 文件。</summary>
    /// <param name="affPath">aff 文件路径；文件名必须是 <c>0.aff</c>–<c>4.aff</c>。</param>
    /// <returns>请求发送完成的任务。</returns>
    public Task OpenChartAsync(string affPath) => OpenLibraryChartAsync(affPath);

    internal async Task OpenLibraryChartAsync(string affPath, float? confirmedBpm = null, float? replaceBpm = null,
        bool separateAudio = false)
    {
        if (string.IsNullOrWhiteSpace(affPath))
        {
            Log.Append("打开谱面失败：没有选择文件。");
            return;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(affPath);
        }
        catch (Exception ex)
        {
            Log.Append($"打开谱面失败：{ex.Message}");
            return;
        }

        if (!TryParseDifficulty(fullPath, out int difficulty))
        {
            Log.Append("打开谱面失败：Arcade-plus 只能打开以难度编号命名的文件（0.aff–4.aff）。");
            return;
        }

        if (!File.Exists(fullPath))
        {
            Log.Append($"打开谱面失败：文件不存在（{fullPath}）。");
            return;
        }

        if (!_session.IsConnected)
        {
            Log.Append("打开谱面失败：尚未连接 Arcade-plus。");
            return;
        }

        string folder = Path.GetDirectoryName(fullPath)!;
        try
        {
            float? bpm = confirmedBpm ?? await LibraryBpmAsync(folder);
            OpenChartResult result = await _session.OpenChartAsync(folder, difficulty, _stopping, bpm, replaceBpm, separateAudio);
            if (bpm != null && !result.SupportsBaseBpm)
                Log.Append("当前桥接不支持基准 BPM 同步，请更新至 1.16.0 或更高版本。");
            Log.Append($"已请求 Arcade-plus 打开 {result.AffPath ?? fullPath}。");
        }
        catch (UnknownEditResultException ex) { Log.Append(ex.Message); }
        catch (BridgeException ex)
        {
            Log.Append(ex.Message.Contains("unknown method", StringComparison.OrdinalIgnoreCase)
                ? "打开谱面失败：Arcade-plus 的桥接补丁版本过旧，请更新 BepInEx 插件。"
                : $"打开谱面失败：{ex.Message}");
        }
        catch (Exception ex)
        {
            Log.Append($"打开谱面失败：{ex.Message}");
        }
    }

    /// <summary>判断文件是否是可被 A+ 打开的 <c>{0-4}.aff</c>。</summary>
    private static bool TryParseDifficulty(string affPath, out int difficulty)
    {
        difficulty = -1;
        string name = Path.GetFileName(affPath);
        string stem = Path.GetFileNameWithoutExtension(name);
        if (!int.TryParse(stem, out int parsed)) return false;
        if (parsed < 0 || parsed > 4) return false;
        if (!string.Equals(name, parsed + ".aff", StringComparison.OrdinalIgnoreCase)) return false;

        difficulty = parsed;
        return true;
    }

    private void OpenChartFromMenu(string affPath) => _ = OpenChartAsync(affPath);

    /// <summary>把当前谱面路径记入最近列表；同一路径只在切换后更新。</summary>
    private void RecordRecentChart()
    {
        string? affPath = _session.Project.AffPath;
        if (string.IsNullOrEmpty(affPath)) return;
        if (string.Equals(affPath, _lastRecordedAffPath, StringComparison.OrdinalIgnoreCase)) return;

        _lastRecordedAffPath = affPath;
        if (!RecentChartsStore.Touch(_recentCharts, affPath, DateTimeOffset.Now)) return;

        string? error = RecentChartsStore.Save(SettingsPaths.RecentChartsFile, _recentCharts);
        if (error != null) Log.Append($"保存最近谱面失败：{error}");
        RefreshRecentMenus();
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

    // ------------------------------------------------------------ 状态同步

    private void OnSessionStateChanged(object? sender, EventArgs e)
    {
        IsConnected = _session.IsConnected;
        ChartSession? current = _session.CurrentChart;
        // 预检失败时 A+ 仍保留原谱，恢复相同身份的基准。加载中暂停使用。
        if (!_session.IsLoading && _dockChartId != current?.ChartId)
        {
            DockEditor.ClearReferences();
            _dockChartId = current?.ChartId;
        }
        if (DisplayedChart != current)
        {
            DisplayedChart = current;
            Tool = PointerToolMode.Select;
            Selection.SetRows(Array.Empty<AffObjectDto>());
            Edit.Report("", false);
            Overview.ResetChart();
            OnPropertyChanged(nameof(DisplayedChart));
        }
        if (!IsConnected) Tool = PointerToolMode.Select;
        SynchronizeFingeringPreview();
        StatusText = _session.Connection switch
        {
            ConnectionState.Connecting => "连接中…",
            ConnectionState.Reconnecting => "正在重连…",
            ConnectionState.Connected when _session.IsSynchronizing => "正在重新同步…",
            ConnectionState.Connected when _session.IsLoading => "加载中…",
            ConnectionState.Connected when !_session.SupportsSessionIsolation => "只读，请更新桥接补丁",
            ConnectionState.Connected => "已连接",
            _ => "未连接"
        };

        var project = IsConnected ? _session.Project : null;
        Project.Folder = project?.Folder ?? "(未打开工程)";
        Project.Difficulty = project?.DifficultyDisplay ?? "-";
        Project.AffPath = project?.AffPath ?? "(无)";
        if (IsConnected) RecordRecentChart();

        if (Selection.SetRows(IsConnected ? _session.Selection : Array.Empty<AffObjectDto>()))
            Edit.Report("", false);
        RefreshCommands();
    }

    private void RefreshCommands()
    {
        SelectionFilter.Synchronize(Busy);
        ConnectCommand.RaiseCanExecuteChanged();
        DisconnectCommand.RaiseCanExecuteChanged();
        RefreshCommand.RaiseCanExecuteChanged();
        ToggleFingeringPreviewCommand.RaiseCanExecuteChanged();
        SplitToolCommand.RaiseCanExecuteChanged();
        EndpointToolCommand.RaiseCanExecuteChanged();
        SelectToolCommand.RaiseCanExecuteChanged();
        UndoCommand.RaiseCanExecuteChanged();
        RedoCommand.RaiseCanExecuteChanged();
        CutCommand.RaiseCanExecuteChanged();
        CopyCommand.RaiseCanExecuteChanged();
        PasteCommand.RaiseCanExecuteChanged();
        string? unavailable = EditingCurrentChart ? null : _session.IsSynchronizing ? "等待重新同步谱面…" : _session.IsLoading ? "正在加载谱面…" :
            !_session.SupportsSessionIsolation ? "请更新桥接补丁至 1.11.0 并重启 A+" : "请在 A+ 中打开谱面";
        Edit.SetContext(_session.IsConnected, Busy, Selection.ArcCount, unavailable);
    }

    private string DescribeSelection()
        => string.Join("|", _session.Selection.Select(n =>
            $"{n.Id}:{n.Timing}:{n.GetDouble("XStart"):0.####}:{n.GetDouble("XEnd"):0.####}"));
}
