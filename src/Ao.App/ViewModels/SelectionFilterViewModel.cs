using Ao.Core.Editing;
using Ao.Core.Session;

namespace Ao.App.ViewModels;

/// <summary>选择菜单的即时类型筛选。</summary>
public sealed class SelectionFilterViewModel : ObservableObject
{
    private readonly ArcadeSession _session;
    private readonly CancellationToken _stopping;
    private readonly Action<string> _log;
    private readonly SelectionFilterState _state = new();
    private bool _appBusy;
    private bool _applying;

    /// <summary>绑定 A+ 会话与日志。</summary>
    public SelectionFilterViewModel(ArcadeSession session, Action<string> log, CancellationToken stopping = default)
    {
        _session = session;
        _stopping = stopping;
        _log = log;
        ToggleTapCommand = new AsyncRelayCommand(() => ToggleAsync("tap"), () => CanFilter);
        ToggleHoldCommand = new AsyncRelayCommand(() => ToggleAsync("hold"), () => CanFilter);
        ToggleArcCommand = new AsyncRelayCommand(() => ToggleAsync("arc"), () => CanFilter);
        SelectBeforeCommand = new AsyncRelayCommand(() => ApplyOperationAsync(SelectionOperation.Before), () => CanExtend);
        SelectAfterCommand = new AsyncRelayCommand(() => ApplyOperationAsync(SelectionOperation.After), () => CanExtend);
        InvertCommand = new AsyncRelayCommand(() => ApplyOperationAsync(SelectionOperation.Invert), () => CanInvert);
        SelectAllCommand = new AsyncRelayCommand(() => ApplyOperationAsync(SelectionOperation.All), () => CanSelect);
        SelectSameTypesCommand = new AsyncRelayCommand(() => ApplyOperationAsync(SelectionOperation.SameTypes), () => CanInvert);
        ClearSelectionCommand = new AsyncRelayCommand(() => ApplyOperationAsync(SelectionOperation.Clear),
            () => CanSelect && _session.Selection.Count > 0);
    }

    /// <summary>Tap 的勾选状态。</summary>
    public bool TapChecked => _state.Kinds.Contains("tap");
    /// <summary>Hold 的勾选状态。</summary>
    public bool HoldChecked => _state.Kinds.Contains("hold");
    /// <summary>Arc 的勾选状态。</summary>
    public bool ArcChecked => _state.Kinds.Contains("arc");
    /// <summary>当前是否可以执行筛选。</summary>
    public bool CanFilter => _session.CanEdit && _state.HasRange && !_appBusy && !_applying;
    /// <summary>切换 Tap 筛选。</summary>
    public AsyncRelayCommand ToggleTapCommand { get; }
    /// <summary>切换 Hold 筛选。</summary>
    public AsyncRelayCommand ToggleHoldCommand { get; }
    /// <summary>切换 Arc 筛选。</summary>
    public AsyncRelayCommand ToggleArcCommand { get; }

    /// <summary>向前选择。</summary>
    public AsyncRelayCommand SelectBeforeCommand { get; }
    /// <summary>向后选择。</summary>
    public AsyncRelayCommand SelectAfterCommand { get; }
    /// <summary>反选。</summary>
    public AsyncRelayCommand InvertCommand { get; }
    /// <summary>全选。</summary>
    public AsyncRelayCommand SelectAllCommand { get; }
    /// <summary>选中全谱同类型物件。</summary>
    public AsyncRelayCommand SelectSameTypesCommand { get; }
    /// <summary>取消选择。</summary>
    public AsyncRelayCommand ClearSelectionCommand { get; }
    private bool CanSelect => _session.CanEdit && !_appBusy && !_applying;
    private bool CanInvert => CanSelect && _state.Kinds.Count > 0;
    private bool CanExtend => CanInvert && _session.Selection.Any(n => SelectionFilterState.IsNote(n) && n.Timing.HasValue);

    /// <summary>在主窗口状态更新时同步选择。</summary>
    public void Synchronize(bool appBusy)
    {
        _appBusy = appBusy;
        if (!_applying || !_session.CanEdit || _state.ChartId != _session.ChartId)
            _state.Observe(_session.CanEdit, _session.ChartId, _session.Selection);
        Notify();
    }

    /// <summary>打开菜单时立即拉取手动选择。</summary>
    public async Task RefreshAsync()
    {
        if (!_session.CanEdit || _applying) return;
        try
        {
            await _session.RefreshSelectionAsync(_stopping);
            Synchronize(_appBusy);
        }
        catch (Exception ex)
        {
            _log(Loc.Format("Selection.CouldNotRefreshFilters", BridgeText.Describe(ex)));
        }
    }

    private async Task ToggleAsync(string kind)
    {
        if (!CanFilter) return;
        _applying = true;
        Notify();
        try
        {
            // 点击前再读取一次，避免使用上一次轮询到的手动选择。
            ChartSession? source = _session.CurrentChart;
            await _session.RefreshSelectionAsync(_stopping);
            if (!_session.CanEdit || source != _session.CurrentChart) return;
            _state.Observe(_session.CanEdit, _session.ChartId, _session.Selection);
            if (!_state.HasRange) return;
            var kinds = _state.Kinds.ToHashSet();
            if (!kinds.Remove(kind)) kinds.Add(kind);
            string chartId = _state.ChartId;
            var selected = await _session.FilterSelectionAsync(chartId,
                _state.TimingFrom!.Value, _state.TimingTo!.Value, kinds,
                _session.Selection.ToList(), _stopping);
            if (_session.CanEdit && _session.ChartId == chartId && _state.ChartId == chartId)
            {
                _state.AcceptFilteredSelection(selected, kinds);
                _log(Loc.Format("Selection.FilterMsObjectsSelected", _state.TimingFrom, _state.TimingTo, selected.Count));
            }
        }
        catch (Exception ex)
        {
            _log(Loc.Format("Selection.FilterFailed", BridgeText.Describe(ex)));
            await RefreshAfterFailureAsync();
        }
        finally
        {
            _applying = false;
            Synchronize(_appBusy);
        }
    }

    private async Task ApplyOperationAsync(SelectionOperation operation)
    {
        bool canExecute = operation switch
        {
            SelectionOperation.All or SelectionOperation.Clear => CanSelect,
            SelectionOperation.Invert or SelectionOperation.SameTypes => CanInvert,
            _ => CanExtend
        };
        if (!canExecute) return;
        _applying = true;
        Notify();
        string name = operation switch
        {
            SelectionOperation.Before => Loc.Get("Selection.SelectBefore"), SelectionOperation.After => Loc.Get("Selection.SelectAfter"),
            SelectionOperation.All => Loc.Get("Selection.SelectAll"), SelectionOperation.SameTypes => Loc.Get("Selection.SelectSameTypes"),
            SelectionOperation.Clear => Loc.Get("Selection.DeselectAll"), _ => Loc.Get("Selection.InvertSelection")
        };
        try
        {
            ChartSession? source = _session.CurrentChart;
            await _session.RefreshSelectionAsync(_stopping);
            if (!_session.CanEdit || source != _session.CurrentChart) return;
            _state.Observe(_session.CanEdit, _session.ChartId, _session.Selection);
            if (_state.Kinds.Count == 0 && operation is not (SelectionOperation.All or SelectionOperation.Clear)) return;
            var kinds = operation == SelectionOperation.All
                ? new[] { "tap", "hold", "arc" }.ToHashSet() : _state.Kinds.ToHashSet();
            string chartId = _state.ChartId;
            var selected = await _session.ChangeSelectionAsync(chartId, operation, kinds,
                _session.Selection.ToList(), _stopping);
            if (_session.CanEdit && _session.ChartId == chartId && _state.ChartId == chartId)
            {
                if (operation == SelectionOperation.Clear) _state.AcceptFilteredSelection(selected, kinds);
                else _state.AcceptOperationSelection(selected, kinds);
                _log(Loc.Format("Selection.ObjectsSelected", name, selected.Count));
            }
        }
        catch (Exception ex)
        {
            _log(Loc.Format("Selection.Failed", name, BridgeText.Describe(ex)));
            await RefreshAfterFailureAsync();
        }
        finally
        {
            _applying = false;
            Synchronize(_appBusy);
        }
    }

    private async Task RefreshAfterFailureAsync()
    {
        if (_stopping.IsCancellationRequested) return;
        try { await _session.RefreshSelectionAsync(_stopping); }
        catch { /* 连接中断时由会话状态清理筛选范围。 */ }
        _state.Observe(_session.CanEdit, _session.ChartId, _session.Selection);
    }

    private void Notify()
    {
        OnPropertyChanged(nameof(TapChecked));
        OnPropertyChanged(nameof(HoldChecked));
        OnPropertyChanged(nameof(ArcChecked));
        OnPropertyChanged(nameof(CanFilter));
        ToggleTapCommand.RaiseCanExecuteChanged();
        ToggleHoldCommand.RaiseCanExecuteChanged();
        ToggleArcCommand.RaiseCanExecuteChanged();
        SelectBeforeCommand.RaiseCanExecuteChanged();
        SelectAfterCommand.RaiseCanExecuteChanged();
        InvertCommand.RaiseCanExecuteChanged();
        SelectAllCommand.RaiseCanExecuteChanged();
        SelectSameTypesCommand.RaiseCanExecuteChanged();
        ClearSelectionCommand.RaiseCanExecuteChanged();
    }
}
