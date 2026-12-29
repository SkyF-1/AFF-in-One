using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using Ao.App.Settings;
using Ao.App.Shortcuts;
using Ao.Bridge;
using Ao.Bridge.V6;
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
    private bool _isConnected;
    private bool _busy;
    private DockPosition? _dropTarget;

    /// <summary>创建视图模型、面板与命令。</summary>
    public MainWindowViewModel()
    {
        _stopping = _lifetime.Token;
        _preferencesStore = new PreferencesStore(SettingsPaths.PreferencesFile);
        _preferences = _preferencesStore.Load(out string? preferencesWarning);
        ApplyLanguage(_preferences.Appearance.Language);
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
            new("project", "Workspace.Project", Project, DockPosition.Left, this),
            new("selection", "Workspace.Selection", Selection, DockPosition.Center, this),
            new("edit", "Common.Edit", Edit, DockPosition.Right, this),
            new("log", "Toolbar.Log", Log, DockPosition.Bottom, this),
            new("overview", "Shortcuts.Overview", Overview, DockPosition.FarRight, this)
        };

        TogglePanelCommand = new RelayCommand<PanelViewModel>(TogglePanel);
        ResetLayoutCommand = new RelayCommand(() => ApplyLayout(LayoutPreset.Standard));
        CycleThemeCommand = new RelayCommand(CycleTheme);
        OpenFolderCommand = new RelayCommand(OpenFolder);
        ExitCommand = new RelayCommand(() => ExitRequested?.Invoke(this, EventArgs.Empty));

        RestorePanels(_workspace);
        RefreshRecentMenus();
        RefreshEditShortcuts();

        Log.Append(Loc.Get("Workspace.Ready"));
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

    private void OnSessionLog(SessionNotice notice) => PostWhileRunning(() => Log.Append(BridgeText.Describe(notice)));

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
        catch (Exception ex) { Log.Append(Loc.Format("Workspace.CouldNotSwitchTools", BridgeText.Describe(ex))); }
    }

    private async Task ApplyPointerSplitAsync(PointerSplitRequest request)
    {
        if (!await TryEnterEditAsync()) return;
        string? errorCode = null;
        string? error = null;
        try
        {
            EditOutcome outcome = Busy ? EditOutcome.Fail(EditErrorCode.Busy)
                : await _editService.ApplyPointerSplitAsync(request, _stopping);
            if (!outcome.Success)
            {
                errorCode = outcome.ErrorCode.ToString();
                error = EditMessages.Describe(outcome.Error);
                if (outcome.ErrorCode == EditErrorCode.Busy) return;
            }
            Log.Append(outcome.Success
                ? Loc.Format("Workspace.SplitCompleteObjectsSegments", outcome.Applied, outcome.Created)
                : Loc.Format("Workspace.SplitFailed", error));
        }
        catch (Exception ex)
        {
            errorCode = ex switch
            {
                EditValidationException validation => validation.Error.Code.ToString(),
                BridgeException bridge => bridge.Code.ToString(),
                _ => nameof(BridgeErrorCode.Unknown)
            };
            error = EditMessages.Describe(ex);
            Log.Append(ex is UnknownEditResultException ? error : Loc.Format("Workspace.SplitFailed", error));
        }
        finally
        {
            _editGate.Release();
            try
            {
                if (!_stopping.IsCancellationRequested && request.Snapshot.ChartId == _session.CurrentChart?.ChartId)
                    await _session.CompletePointerSplitAsync(request.RequestId, errorCode, error, _stopping);
            }
            catch (Exception ex) { Log.Append(Loc.Format("Workspace.CouldNotSyncSplitStatus", BridgeText.Describe(ex))); }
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
    public string StatusText => _session.Connection switch
    {
        ConnectionState.Connecting => Loc.Get("Workspace.Connecting"),
        ConnectionState.Reconnecting => Loc.Get("Workspace.Reconnecting"),
        ConnectionState.Connected when _session.IsSynchronizing => Loc.Get("Workspace.Syncing"),
        ConnectionState.Connected when _session.IsLoading => Loc.Get("Workspace.Loading"),
        ConnectionState.Connected => Loc.Get("Workspace.Connected"),
        _ => Loc.Get("Workspace.Disconnected")
    };

    /// <summary>工具栏连接按钮。</summary>
    public string ConnectLabel => _session.Connection == ConnectionState.Connecting ? StatusText : Loc.Get("Workspace.ConnectArcade");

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
    public string VersionText => Loc.Format("Workspace.Protocol", Ao.Bridge.Wire.Version);

    /// <summary>当前主题按钮的文案。</summary>
    public string ThemeLabel => _preferences.Appearance.Theme switch
    {
        ThemePreference.Light => Loc.Get("Workspace.ThemeLight"),
        ThemePreference.Dark => Loc.Get("Workspace.ThemeDark"),
        _ => Loc.Get("Workspace.ThemeSystem")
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
            OnPropertyChanged(nameof(StatusText));
            OnPropertyChanged(nameof(ConnectLabel));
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

        if (Ao.Core.Navigation.NavigationShortcutCatalog.FindConflict(updated.Shortcuts.Navigation) is { } conflict)
            return ShortcutSettingsViewModel.DescribeConflict(conflict);
        string? error = _preferencesStore.Save(updated);
        if (error != null) return Loc.Format("Workspace.CouldNotSavePreferences", error);

        _preferences = updated;
        if (ApplyLanguage(updated.Appearance.Language)) RefreshLanguage();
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
        if (logSuccess) Log.Append(Loc.Get("Workspace.PreferencesSaved"));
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
        if (error != null) Log.Append(Loc.Format("Workspace.CouldNotSaveWindowLayout", error));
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
            Log.Append(Loc.Get("Startup.ArcadePlusIsAlreadyRunning"));
            return ArcadeStartState.AlreadyRunning;
        }

        if (!IsValidArcadePath(path))
        {
            Log.Append(Loc.Format("Startup.InvalidExecutablePath", path));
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
                Log.Append(Loc.Get("Startup.MissingProcess"));
                return ArcadeStartState.NotRunning;
            }

            Log.Append(Loc.Format("Startup.StartedArcadePlusPIDMs", process.Id, stopwatch.ElapsedMilliseconds, path));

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

                    Log.Append(Loc.Format("Startup.ArcadePlusExitedImmediatelyCodeCheck", exitCode));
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
            Log.Append(Loc.Format("Startup.CouldNotStartArcadePlus", BridgeText.Describe(ex)));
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
            Log.Append(Loc.Format("Startup.WaitingForConnection", host, port));

        PingInfo? ping;
        try { ping = await BridgeProbe.WaitForReadyAsync(host, port, timeout, cancellationToken); }
        catch (BridgeException ex) when (ex.Code == BridgeErrorCode.ProtocolMismatch)
        {
            Log.Append(BridgeText.Describe(ex));
            return;
        }
        if (cancellationToken.IsCancellationRequested) return;

        if (ping == null)
        {
            Log.Append(Loc.Format("Startup.NoResponseFromArcadePlusAfter", timeout.TotalSeconds));
            return;
        }

        string readyNote = ping.Ready ? Loc.Get("Startup.EditorReady") : Loc.Get("Startup.EditorNotReady");
        Log.Append(Loc.Format("Startup.ArcadePlusRespondedMs", stopwatch.ElapsedMilliseconds, readyNote));

        if (_session.IsConnected) return;

        const int startupTimeoutMs = 10000;
        Exception? lastError = null;

        for (int attempt = 1; attempt <= 3 && !cancellationToken.IsCancellationRequested; attempt++)
        {
            if (_session.IsConnected) return;

            lastError = await TryConnectAsync(startupTimeoutMs);
            if (lastError == null)
            {
                Log.Append(Loc.Format("Startup.StartupConnectionEstablishedMs", stopwatch.ElapsedMilliseconds));
                return;
            }

            if (lastError is BridgeException { Code: BridgeErrorCode.ProtocolMismatch }) break;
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
            Log.Append(Loc.Format("Startup.StartupConnectionFailed", BridgeText.Describe(lastError)));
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
            Log.Append(Loc.Get("Startup.NoRecentChartToReopen"));
            return;
        }

        if (!TryParseDifficulty(last.AffPath, out int difficulty))
        {
            Log.Append(Loc.Format("Startup.TheLastChartIsNotNamed", last.AffPath));
            return;
        }

        string folder = Path.GetDirectoryName(last.AffPath)!;
        Log.Append(Loc.Format("Startup.ReopeningTheLastChart", last.AffPath));

        const int maxAttempts = 20;
        var libraryBpm = await LibraryBpmAsync(folder);
        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            if (cancellationToken.IsCancellationRequested) return;

            try
            {
                OpenChartResult result = await _session.OpenChartAsync(folder, difficulty, cancellationToken, libraryBpm);
                Log.Append(Loc.Format("Startup.AskedArcadePlusToOpen", result.AffPath ?? last.AffPath));
                return;
            }
            catch (UnknownEditResultException ex)
            {
                Log.Append(BridgeText.Describe(ex));
                return;
            }
            catch (BridgeException ex) when (attempt < maxAttempts && IsEditorPending(ex))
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
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                Log.Append(Loc.Format("Startup.CouldNotReopenTheLastChart", BridgeText.Describe(ex)));
                return;
            }
        }
    }

    internal static bool IsEditorPending(BridgeException error) =>
        error is not UnknownEditResultException && error.TransactionState != TransactionState.Unknown &&
        error.Code is BridgeErrorCode.EditorNotReady or BridgeErrorCode.ChartLoading;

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
        Exception? error = await TryConnectAsync(_preferences.Connection.TimeoutMs);
        if (error != null)
            Log.Append(error is TimeoutException ? error.Message : Loc.Format("Startup.ConnectionFailed", BridgeText.Describe(error)));
    }

    private async Task<Exception?> TryConnectAsync(int timeoutMs)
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
            return new TimeoutException(Loc.Format("Startup.ConnectionToTimedOutAfterMs", host, port, timeoutMs));
        }
        catch (Exception ex)
        {
            return ex;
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
            Log.Append(Loc.Format("Startup.CouldNotSyncPasteMode", BridgeText.Describe(ex)));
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
            Log.Append(Loc.Format("Startup.CouldNotSyncShortcuts", BridgeText.Describe(ex)));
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
            Log.Append(Loc.Format("Startup.RefreshFailed", BridgeText.Describe(ex)));
        }
        finally
        {
            Busy = false;
        }
    }

    private static string DescribeEditError(string operation, Exception error)
        => error is UnknownEditResultException ? BridgeText.Describe(error) : Loc.Format("Actions.Failed", operation, EditMessages.Describe(error));

    private async Task UndoAsync()
    {
        if (!_session.IsConnected)
        {
            Log.Append(Loc.Get("Actions.ConnectToArcadePlusBeforeUndoing"));
            return;
        }

        try
        {
            var before = CaptureSelection();
            await _session.UndoAsync(_stopping);
            if (_session.IsSynchronizing) return;
            Log.Append(before.SequenceEqual(CaptureSelection())
                ? Loc.Get("Actions.UndoRequestedSelectionUnchangedHistoryMay")
                : Loc.Get("Actions.UndoneSelectionUpdated"));
        }
        catch (Exception ex)
        {
            Log.Append(DescribeEditError(Loc.Get("Actions.Undo"), ex));
        }
    }

    private async Task RedoAsync()
    {
        if (!_session.IsConnected)
        {
            Log.Append(Loc.Get("Actions.ConnectToArcadePlusBeforeRedoing"));
            return;
        }

        try
        {
            var before = CaptureSelection();
            await _session.RedoAsync(_stopping);
            if (_session.IsSynchronizing) return;
            Log.Append(before.SequenceEqual(CaptureSelection())
                ? Loc.Get("Actions.RedoRequestedSelectionUnchangedHistoryMay")
                : Loc.Get("Actions.RedoneSelectionUpdated"));
        }
        catch (Exception ex)
        {
            Log.Append(DescribeEditError(Loc.Get("Toolbar.Redo"), ex));
        }
    }

    private async Task CutAsync()
    {
        if (!_session.IsConnected)
        {
            Log.Append(Loc.Get("Actions.ConnectToArcadePlusBeforeCutting"));
            return;
        }

        try
        {
            if (UsesClipboardPaste)
            {
                _clipboardEdit = _session.CutSelectionAsync(_stopping);
                ClipboardResult result = await _clipboardEdit;
                Log.Append(result.Count > 0
                    ? Loc.Format("Actions.ObjectsCut", result.Count)
                    : Loc.Get("Actions.NothingToCutClipboardUnchanged"));
            }
            else
            {
                await _session.NativeCutAsync(_stopping);
                Log.Append(Loc.Get("Actions.CutRequestedClickTheTargetTime"));
            }
        }
        catch (Exception ex)
        {
            Log.Append(DescribeEditError(Loc.Get("Actions.Cut"), ex));
        }
    }

    private async Task CopyAsync()
    {
        if (!_session.IsConnected)
        {
            Log.Append(Loc.Get("Actions.ConnectToArcadePlusBeforeCopying"));
            return;
        }

        try
        {
            if (UsesClipboardPaste)
            {
                ClipboardResult result = await _session.CopySelectionAsync(_stopping);
                Log.Append(result.Count > 0
                    ? Loc.Format("Actions.ObjectsCopied", result.Count)
                    : Loc.Get("Actions.NothingToCopyClipboardUnchanged"));
            }
            else
            {
                await _session.NativeCopyAsync(_stopping);
                Log.Append(Loc.Get("Actions.CopyRequestedClickTheTargetTime"));
            }
        }
        catch (Exception ex)
        {
            Log.Append(Loc.Format("Actions.CopyFailed", BridgeText.Describe(ex)));
        }
    }

    private async Task PasteAsync()
    {
        if (!_session.IsConnected)
        {
            Log.Append(Loc.Get("Actions.ConnectToArcadePlusBeforePasting"));
            return;
        }

        if (!UsesClipboardPaste)
        {
            Log.Append(Loc.Get("Actions.NativeCopyHint"));
            return;
        }

        try
        {
            _clipboardEdit = _session.PasteSelectionAsync(_stopping);
            ClipboardResult result = await _clipboardEdit;
            Log.Append(result.Count > 0
                ? Loc.Format("Actions.PastedAtMsObjects", result.Timing, result.Count)
                : Loc.Get("Actions.NothingToPasteFromTheClipboard"));
        }
        catch (Exception ex)
        {
            Log.Append(DescribeEditError(Loc.Get("Actions.Paste"), ex));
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

            if (EditMessages.ShouldLogStep(outcome))
            {
                Log.Append(Loc.Format("Actions.MoveFailed", EditMessages.Describe(outcome.Error!)));
            }
        }
        catch (Exception ex)
        {
            Log.Append(DescribeEditError(Loc.Get("Edit.Move"), ex));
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
                ? Loc.Format("Actions.QuickSplitCompleteOriginalArcsNew", outcome.Applied, outcome.Created)
                : Loc.Format("Actions.QuickSplitFailed", EditMessages.Describe(outcome.Error)));
        }
        catch (Exception ex)
        {
            Log.Append(DescribeEditError(Loc.Get("Actions.QuickSplit"), ex));
        }
        finally
        {
            _editGate.Release();
        }
    }

    private async Task<T> RunEditExclusiveAsync<T>(Func<Task<T>> action)
    {
        if (!await TryEnterEditAsync()) throw new BridgeException(BridgeErrorCode.ChartChanged);
        try
        {
            return await action();
        }
        finally
        {
            _editGate.Release();
        }
    }

    private void ReportEdit(Func<string> message, bool failed = false)
    {
        // 面板按当前语言显示最近一次操作，日志只记录当时的文本。
        Edit.Report(message, failed);
        Log.Append(message());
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
                string verbKey = editor.SelectedKind == TransformEditKind.Translate ? "Edit.Move" : "Edit.Scale";
                ReportEdit(() => Loc.Format("Actions.ArcsModified", Loc.Get(verbKey), outcome.Applied));
            }
            else
            {
                ReportEdit(() => Loc.Format("Actions.TransformFailed", EditMessages.Describe(outcome.Error)), failed: true);
            }
        }
        catch (Exception ex)
        {
            ReportEdit(() => DescribeEditError(Loc.Get("Edit.Transform"), ex), failed: true);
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
                ReportEdit(() => Loc.Format("Actions.SplitCompleteOriginalArcsNewArcs", outcome.Applied, outcome.Created));
            }
            else
            {
                ReportEdit(() => Loc.Format("Workspace.SplitFailed", EditMessages.Describe(outcome.Error)), failed: true);
            }
        }
        catch (Exception ex)
        {
            ReportEdit(() => DescribeEditError(Loc.Get("Menu.Split"), ex), failed: true);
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
                ReportEdit(() => Loc.Format("Actions.SnapCompleteArcsModified", outcome.Applied));
            }
            else
            {
                ReportEdit(() => Loc.Format("Actions.SnapFailed", EditMessages.Describe(outcome.Error)), failed: true);
            }
        }
        catch (Exception ex)
        {
            ReportEdit(() => DescribeEditError(Loc.Get("Edit.Snap"), ex), failed: true);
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
            ReportEdit(() => Loc.Format("Actions.AddedReferenceGroupArcs", group.Name, group.Arcs.Count));
        }
        catch (Exception ex)
        {
            ReportEdit(() => Loc.Format("Actions.CouldNotAddReference", EditMessages.Describe(ex)), failed: true);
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
            ReportEdit(() => Loc.Format("Actions.SelectedReferenceGroupInAObjects", reference.Name, selected.Count));
        }
        catch (Exception ex)
        {
            ReportEdit(() => Loc.Format("Actions.CouldNotSelectReference", EditMessages.Describe(ex)), failed: true);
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
            Log.Append(Loc.Get("Actions.SelectAChartFileToOpen"));
            return;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(affPath);
        }
        catch (Exception ex)
        {
            Log.Append(Loc.Format("Actions.CouldNotOpenChart", BridgeText.Describe(ex)));
            return;
        }

        if (!TryParseDifficulty(fullPath, out int difficulty))
        {
            Log.Append(Loc.Get("Actions.ArcadePlusCanOnlyOpenDifficulty"));
            return;
        }

        if (!File.Exists(fullPath))
        {
            Log.Append(Loc.Format("Actions.ChartFileNotFound", fullPath));
            return;
        }

        if (!_session.IsConnected)
        {
            Log.Append(Loc.Get("Actions.ConnectToArcadePlusBeforeOpening"));
            return;
        }

        string folder = Path.GetDirectoryName(fullPath)!;
        try
        {
            float? bpm = confirmedBpm ?? await LibraryBpmAsync(folder);
            OpenChartResult result = await _session.OpenChartAsync(folder, difficulty, _stopping, bpm, replaceBpm, separateAudio);
            Log.Append(Loc.Format("Startup.AskedArcadePlusToOpen", result.AffPath ?? fullPath));
        }
        catch (UnknownEditResultException ex) { Log.Append(BridgeText.Describe(ex)); }
        catch (Exception ex)
        {
            Log.Append(Loc.Format("Actions.CouldNotOpenChart", BridgeText.Describe(ex)));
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
        if (error != null) Log.Append(Loc.Format("Actions.CouldNotSaveRecentCharts", error));
        RefreshRecentMenus();
    }

    private void OpenFolder()
    {
        string? folder = _session.Project.Folder;
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
        {
            Log.Append(Loc.Get("Actions.ProjectFolderNotFound"));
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
            Edit.Report(null, false);
            Overview.ResetChart();
            OnPropertyChanged(nameof(DisplayedChart));
        }
        if (!IsConnected) Tool = PointerToolMode.Select;
        SynchronizeFingeringPreview();
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(ConnectLabel));

        var project = IsConnected ? _session.Project : null;
        Project.Folder = project?.Folder;
        Project.Difficulty = project?.DifficultyDisplay ?? "-";
        Project.AffPath = project?.AffPath;
        if (IsConnected) RecordRecentChart();

        if (Selection.SetRows(IsConnected ? _session.Selection : Array.Empty<AffObjectDto>()))
            Edit.Report(null, false);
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
        var reason = !_session.IsConnected ? EditBlockReason.Disconnected
            : _session.IsSynchronizing ? EditBlockReason.Synchronizing
            : _session.IsLoading ? EditBlockReason.Loading
            : EditingCurrentChart ? EditBlockReason.None : EditBlockReason.NoChart;
        Edit.SetContext(Busy, Selection.ArcCount, reason);
    }

    // 撤销提示比较原始值，不使用按当前区域格式化的显示字符串。
    private (long Id, int? Timing, double XStart, double XEnd)[] CaptureSelection()
        => _session.Selection.Select(n => (n.Id, n.Timing, n.GetDouble("XStart"), n.GetDouble("XEnd"))).ToArray();
}
