using System.Collections.ObjectModel;
using System.Globalization;
using Ao.Bridge.V5;
using Ao.Core.Editing;
using Ao.Core.Preferences;
using Ao.Core.Transforms;

namespace Ao.App.ViewModels;

/// <summary>编辑面板顶部的标签。</summary>
public sealed class EditCategoryViewModel : ObservableObject
{
    /// <summary>创建标签。</summary>
    /// <param name="title">标签文字。</param>
    /// <param name="content">标签内容。</param>
    public EditCategoryViewModel(string title, object content)
    {
        Title = title;
        Content = content;
    }

    /// <summary>标签文字。</summary>
    public string Title { get; }

    /// <summary>标签内容。</summary>
    public object Content { get; }
}

/// <summary>
/// “编辑”面板：变换、批量细分、批量吸附共用同一套标签框架。
/// </summary>
public sealed class EditContentViewModel : ObservableObject
{
    private EditCategoryViewModel? _selectedCategory;
    private bool _busy;
    private int _arcCount;
    private string _feedback = "";
    private bool _failed;

    /// <summary>创建编辑面板。</summary>
    /// <param name="transform">变换编辑器。</param>
    /// <param name="split">切分编辑器。</param>
    /// <param name="dock">批量吸附编辑器。</param>
    /// <param name="connect">独立浮窗也可以连接 A+。</param>
    public EditContentViewModel(
        TransformEditorViewModel transform,
        SplitEditorViewModel split,
        DockEditorViewModel dock,
        AsyncRelayCommand connect)
    {
        ConnectCommand = connect;
        Transform = transform;
        Split = split;
        Dock = dock;
        Categories = new ObservableCollection<EditCategoryViewModel>
        {
            new("变换", transform),
            new("批量细分", split),
            new("批量吸附", dock)
        };
        SelectedCategory = Categories[0];
        foreach (var editor in new ObservableObject[] { Transform, Split, Dock })
            editor.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(Transform.SelectedOperation)) Report("", false);
            };
        Dock.ApplyCommand.CanExecuteChanged += (_, _) => OnPropertyChanged(nameof(Hint));
    }

    /// <summary>所有编辑操作标签。</summary>
    public ObservableCollection<EditCategoryViewModel> Categories { get; }

    /// <summary>变换编辑器。</summary>
    public TransformEditorViewModel Transform { get; }

    /// <summary>切分编辑器。</summary>
    public SplitEditorViewModel Split { get; }

    /// <summary>批量吸附编辑器。</summary>
    public DockEditorViewModel Dock { get; }

    /// <summary>当前标签。</summary>
    public EditCategoryViewModel? SelectedCategory
    {
        get => _selectedCategory;
        set
        {
            if (!Set(ref _selectedCategory, value)) return;
            OnPropertyChanged(nameof(CurrentContent));
            Report("", false);
        }
    }

    /// <summary>当前标签内容。</summary>
    public object? CurrentContent => _selectedCategory?.Content;

    /// <summary>连接到 A+。</summary>
    public AsyncRelayCommand ConnectCommand { get; }
    /// <summary>当前已连接。</summary>
    public bool Connected { get; private set; }
    /// <summary>执行期间锁定参数。</summary>
    public bool CanEdit => Connected && !_busy && _unavailable == null;
    private string? _unavailable;
    /// <summary>当前操作的目标数。</summary>
    public string ApplyLabel
    {
        get
        {
            if (_busy) return "处理中…";
            var verb = CurrentContent == Transform ? $"应用{Transform.SelectedOperation?.DisplayName}" :
                CurrentContent == Split ? "执行细分" : "执行吸附";
            return _arcCount == 0 ? verb : $"{verb}（{_arcCount}）";
        }
    }

    /// <summary>当前操作结果或缺少的必要条件。</summary>
    public string Hint
    {
        get
        {
            if (!Connected || _busy) return "";
            if (_unavailable != null) return _unavailable;
            if (_failed) return _feedback;
            if (_arcCount == 0) return "请在 A+ 中选择 Arc";
            if (CurrentContent == Dock)
            {
                if (Dock.ReferenceA == null) return "请添加或选择第一基准";
                if (Dock.IsDual && Dock.ReferenceB == null) return "请选择第二基准";
                if (!Dock.IsDual && Dock.Parameters.Any(p => p.Key == "endpoints" && p.ToDouble() == 0))
                    return "请选择要吸附的端点";
            }
            return _feedback;
        }
    }

    /// <summary>以错误颜色显示反馈。</summary>
    public bool Failed => _failed;

    internal void Report(string message, bool failed)
    {
        _feedback = message;
        _failed = failed;
        OnPropertyChanged(nameof(Failed));
        OnPropertyChanged(nameof(Hint));
        OnPropertyChanged(nameof(ApplyLabel));
    }

    internal void SetContext(bool connected, bool busy, int arcCount, string? unavailable)
    {
        if (Connected == connected && _busy == busy && _arcCount == arcCount && _unavailable == unavailable) return;
        _unavailable = unavailable;
        if (Connected != connected || busy || _arcCount != arcCount)
        {
            _feedback = "";
            _failed = false;
        }
        Connected = connected;
        _busy = busy;
        _arcCount = arcCount;
        Transform.SetConnected(CanEdit && arcCount > 0);
        Split.SetConnected(CanEdit && arcCount > 0);
        Dock.SetContext(CanEdit, arcCount > 0);
        OnPropertyChanged(nameof(Connected));
        OnPropertyChanged(nameof(CanEdit));
        Report(_feedback, _failed);
    }
}

/// <summary>一个可选的编辑子操作。</summary>
/// <param name="DisplayName">显示名称。</param>
/// <param name="Description">效果说明。</param>
/// <param name="Kind">业务枚举值。</param>
/// <param name="Parameters">该子操作的参数定义。</param>
public sealed record EditOperationOption(
    string DisplayName,
    string Description,
    object Kind,
    IReadOnlyList<TransformParameter> Parameters);

/// <summary>变换编辑器。</summary>
public sealed class TransformEditorViewModel : ObservableObject
{
    private readonly Func<TransformEditorViewModel, Task> _apply;
    private readonly Func<AoPreferences> _preferences;
    private EditOperationOption? _selectedOperation;
    private bool _isConnected;

    /// <summary>创建变换编辑器。</summary>
    /// <param name="apply">应用动作。</param>
    /// <param name="preferences">读取当前首选项，用于提供参数默认值。</param>
    public TransformEditorViewModel(
        Func<TransformEditorViewModel, Task> apply,
        Func<AoPreferences> preferences)
    {
        _apply = apply;
        _preferences = preferences;
        Operations = new ObservableCollection<EditOperationOption>
        {
            new(
                "平移",
                "把选中 Arc 的起点和终点按 X/Y 偏移向量移动。",
                TransformEditKind.Translate,
                new[]
                {
                    new TransformParameter(EditService.TranslateXKey, "X 偏移量", 0, -10, 10, 2),
                    new TransformParameter(EditService.TranslateYKey, "Y 偏移量", 0, -10, 10, 2)
                }),
            new(
                "缩放",
                "以指定毫秒时间为中心缩放 Arc 的时间长度；中心填 -1 时使用选中 Arc 的最早起点。",
                TransformEditKind.ScaleTime,
                new[]
                {
                    new TransformParameter(EditService.ScaleFactorKey, "缩放倍率", 1, 0.01, 10, 2),
                    new TransformParameter(EditService.ScaleCenterKey, "缩放中心 (ms)", -1, -1, 10000000, 0, TransformParameterKind.Integer)
                })
        };
        Parameters = new ObservableCollection<OperationParameterViewModel>();
        ApplyCommand = new AsyncRelayCommand(() => _apply(this), CanApply);
        SelectedOperation = Operations[0];
    }

    /// <summary>可选变换。</summary>
    public ObservableCollection<EditOperationOption> Operations { get; }

    /// <summary>当前参数。</summary>
    public ObservableCollection<OperationParameterViewModel> Parameters { get; }

    /// <summary>当前变换。</summary>
    public EditOperationOption? SelectedOperation
    {
        get => _selectedOperation;
        set
        {
            if (!Set(ref _selectedOperation, value)) return;
            RebuildParameters();
            OnPropertyChanged(nameof(Description));
            RefreshAvailability();
        }
    }

    /// <summary>当前变换说明。</summary>
    public string Description => _selectedOperation?.Description ?? "";

    /// <summary>应用命令。</summary>
    public AsyncRelayCommand ApplyCommand { get; }

    /// <summary>当前业务类型。</summary>
    public TransformEditKind SelectedKind =>
        _selectedOperation?.Kind is TransformEditKind kind ? kind : TransformEditKind.Translate;

    /// <summary>收集参数。</summary>
    public IReadOnlyDictionary<string, double> CollectParameters()
        => Parameters.ToDictionary(parameter => parameter.Key, parameter => parameter.ToDouble());

    /// <summary>更新连接状态。</summary>
    public void SetConnected(bool connected)
    {
        _isConnected = connected;
        RefreshAvailability();
    }

    /// <summary>刷新按钮状态。</summary>
    public void RefreshAvailability() => ApplyCommand.RaiseCanExecuteChanged();

    private bool CanApply() => _isConnected && _selectedOperation != null;

    private void RebuildParameters()
    {
        Parameters.Clear();
        if (_selectedOperation == null) return;
        foreach (TransformParameter parameter in _selectedOperation.Parameters)
        {
            Parameters.Add(new OperationParameterViewModel(WithPreferenceDefault(parameter)));
        }
    }

    private TransformParameter WithPreferenceDefault(TransformParameter parameter)
    {
        AoPreferences preferences = _preferences();
        double value = parameter.Key switch
        {
            EditService.TranslateXKey => preferences.Editing.TranslateX,
            EditService.TranslateYKey => preferences.Editing.TranslateY,
            EditService.ScaleFactorKey => preferences.Editing.ScaleFactor,
            EditService.ScaleCenterKey => preferences.Editing.ScaleCenterMs,
            _ => parameter.DefaultValue
        };

        return parameter with { DefaultValue = value };
    }
}

/// <summary>切分编辑器。</summary>
public sealed class SplitEditorViewModel : ObservableObject
{
    private readonly Func<SplitEditorViewModel, Task> _apply;
    private readonly Func<AoPreferences> _preferences;
    private EditOperationOption? _selectedOperation;
    private bool _isConnected;

    /// <summary>创建切分编辑器。</summary>
    /// <param name="apply">应用动作。</param>
    /// <param name="preferences">读取当前首选项，用于提供参数默认值。</param>
    public SplitEditorViewModel(
        Func<SplitEditorViewModel, Task> apply,
        Func<AoPreferences> preferences)
    {
        _apply = apply;
        _preferences = preferences;
        Operations = new ObservableCollection<EditOperationOption>
        {
            new(
                "按节拍细分",
                "对每个选中的 Arc，按 A+ 当前时间组显示的节拍细分（Beatline Density）位置一次切开。",
                SplitEditKind.BeatSubdivision,
                Array.Empty<TransformParameter>()),
            new(
                "按时间间隔",
                "从每个 Arc 的起点开始，每隔指定的毫秒数记录一个切点，然后一次性切开。",
                SplitEditKind.ByInterval,
                new[]
                {
                    new TransformParameter(EditService.IntervalKey, "间隔 (ms)", 200, 1, 600000, 0, TransformParameterKind.Integer)
                }),
            new(
                "按份数",
                "按每个 Arc 的持续时间均匀切分为指定份数。",
                SplitEditKind.ByParts,
                new[]
                {
                    new TransformParameter(EditService.PartsKey, "份数", 2, 2, 1000, 0, TransformParameterKind.Integer)
                })
        };
        Parameters = new ObservableCollection<OperationParameterViewModel>();
        ApplyCommand = new AsyncRelayCommand(() => _apply(this), CanApply);
        SelectedOperation = Operations[0];
    }

    /// <summary>可选切分方式。</summary>
    public ObservableCollection<EditOperationOption> Operations { get; }

    /// <summary>当前参数。</summary>
    public ObservableCollection<OperationParameterViewModel> Parameters { get; }

    /// <summary>当前切分方式。</summary>
    public EditOperationOption? SelectedOperation
    {
        get => _selectedOperation;
        set
        {
            if (!Set(ref _selectedOperation, value)) return;
            Parameters.Clear();
            if (value != null)
            {
                foreach (TransformParameter parameter in value.Parameters)
                {
                    Parameters.Add(new OperationParameterViewModel(WithPreferenceDefault(parameter)));
                }
            }
            OnPropertyChanged(nameof(Description));
            RefreshAvailability();
        }
    }

    /// <summary>当前说明。</summary>
    public string Description => _selectedOperation?.Description ?? "";

    /// <summary>应用命令。</summary>
    public AsyncRelayCommand ApplyCommand { get; }

    /// <summary>当前业务类型。</summary>
    public SplitEditKind SelectedKind =>
        _selectedOperation?.Kind is SplitEditKind kind ? kind : SplitEditKind.BeatSubdivision;

    /// <summary>收集参数。</summary>
    public IReadOnlyDictionary<string, double> CollectParameters()
        => Parameters.ToDictionary(parameter => parameter.Key, parameter => parameter.ToDouble());

    /// <summary>更新连接状态。</summary>
    public void SetConnected(bool connected)
    {
        _isConnected = connected;
        RefreshAvailability();
    }

    /// <summary>刷新按钮状态。</summary>
    public void RefreshAvailability() => ApplyCommand.RaiseCanExecuteChanged();

    private bool CanApply() => _isConnected && _selectedOperation != null;

    private TransformParameter WithPreferenceDefault(TransformParameter parameter)
    {
        AoPreferences preferences = _preferences();
        double value = parameter.Key switch
        {
            EditService.IntervalKey => preferences.Editing.SplitIntervalMs,
            EditService.PartsKey => preferences.Editing.SplitParts,
            _ => parameter.DefaultValue
        };

        return parameter with { DefaultValue = value };
    }
}

/// <summary>列表中的一组基准物件。</summary>
public sealed class DockReferenceGroupViewModel : ObservableObject
{
    /// <summary>创建列表项。</summary>
    /// <param name="group">基准组数据。</param>
    public DockReferenceGroupViewModel(DockReferenceGroup group)
    {
        Group = group;
    }

    /// <summary>基准组数据。</summary>
    public DockReferenceGroup Group { get; }

    /// <summary>名称。</summary>
    public string Name => Group.Name;

    /// <summary>摘要。</summary>
    public string Summary => Group.Summary;

    /// <summary>包含的 Arc。</summary>
    public IReadOnlyList<ArcObjectData> Arcs => Group.Arcs;
}

/// <summary>批量吸附编辑器。</summary>
public sealed class DockEditorViewModel : ObservableObject
{
    private readonly Func<DockEditorViewModel, Task> _apply;
    private readonly Func<Task> _addReference;
    private readonly Func<DockReferenceGroupViewModel, Task> _selectReference;
    private EditOperationOption? _selectedOperation;
    private DockReferenceGroupViewModel? _selectedReference;
    private DockReferenceGroupViewModel? _referenceA;
    private DockReferenceGroupViewModel? _referenceB;
    private bool _isConnected;
    private bool _hasArc;
    private int _nextReferenceNumber = 1;

    /// <summary>创建批量吸附编辑器。</summary>
    /// <param name="apply">应用动作。</param>
    /// <param name="addReference">把当前选择加入基准列表。</param>
    /// <param name="selectReference">在 A+ 中选中基准组。</param>
    public DockEditorViewModel(
        Func<DockEditorViewModel, Task> apply,
        Func<Task> addReference,
        Func<DockReferenceGroupViewModel, Task> selectReference)
    {
        _apply = apply;
        _addReference = addReference;
        _selectReference = selectReference;
        Operations = new ObservableCollection<EditOperationOption>
        {
            new(
                "单基准",
                "按端点时间从基准路径采样，落在间隙时吸附到最近端点。",
                DockEditKind.Single,
                new[]
                {
                    new TransformParameter(
                        "endpoints",
                        "吸附端点",
                        (double)ArcEndpoint.Both,
                        0,
                        3,
                        0,
                        TransformParameterKind.Flags,
                        new[]
                        {
                            new TransformChoice("起点", (double)ArcEndpoint.Start, "吸附 Arc 的起始坐标"),
                            new TransformChoice("终点", (double)ArcEndpoint.End, "吸附 Arc 的结束坐标")
                        })
                }),
            new(
                "双基准",
                "起点和终点分别在各自时间戳上从两条基准路径采样。单向固定“第一基准 → 第二基准”；乒乓让相邻操作 Arc 的方向对调。",
                DockEditKind.Dual,
                new[]
                {
                    new TransformParameter(
                        "cycle",
                        "轮换模式",
                        0,
                        0,
                        1,
                        0,
                        TransformParameterKind.Choice,
                        new[]
                        {
                            new TransformChoice("乒乓", 0, "相邻 Arc 方向对调：第一基准→第二基准、第二基准→第一基准……"),
                            new TransformChoice("单向", 1, "所有操作 Arc 都从第一基准到第二基准")
                        })
                })
        };
        Parameters = new ObservableCollection<OperationParameterViewModel>();
        ReferenceGroups = new ObservableCollection<DockReferenceGroupViewModel>();
        ApplyCommand = new AsyncRelayCommand(() => _apply(this), CanApply);
        AddReferenceCommand = new AsyncRelayCommand(_addReference, () => _isConnected && _hasArc);
        SelectReferenceCommand = new AsyncRelayCommand(SelectSelectedReferenceAsync, () => _selectedReference != null && _isConnected);
        RemoveReferenceCommand = new RelayCommand(RemoveSelectedReference, () => _selectedReference != null);
        SelectedOperation = Operations[0];
    }

    /// <summary>可选吸附方式。</summary>
    public ObservableCollection<EditOperationOption> Operations { get; }

    /// <summary>当前参数。</summary>
    public ObservableCollection<OperationParameterViewModel> Parameters { get; }

    /// <summary>基准组列表。</summary>
    public ObservableCollection<DockReferenceGroupViewModel> ReferenceGroups { get; }

    /// <summary>当前吸附方式。</summary>
    public EditOperationOption? SelectedOperation
    {
        get => _selectedOperation;
        set
        {
            if (!Set(ref _selectedOperation, value)) return;
            Parameters.Clear();
            if (value != null)
            {
                foreach (TransformParameter parameter in value.Parameters)
                {
                    OperationParameterViewModel parameterViewModel = new(parameter);
                    parameterViewModel.ValueChanged += OnParameterChanged;
                    Parameters.Add(parameterViewModel);
                }
            }
            OnPropertyChanged(nameof(Description));
            OnPropertyChanged(nameof(IsDual));
            RefreshAvailability();
        }
    }

    /// <summary>当前说明。</summary>
    public string Description => _selectedOperation?.Description ?? "";

    /// <summary>是否双基准。</summary>
    public bool IsDual => SelectedKind == DockEditKind.Dual;

    /// <summary>当前业务类型。</summary>
    public DockEditKind SelectedKind =>
        _selectedOperation?.Kind is DockEditKind kind ? kind : DockEditKind.Single;

    /// <summary>列表中当前高亮的基准组。</summary>
    public DockReferenceGroupViewModel? SelectedReference
    {
        get => _selectedReference;
        set
        {
            if (!Set(ref _selectedReference, value)) return;
            SelectReferenceCommand.RaiseCanExecuteChanged();
            RemoveReferenceCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>第一基准。</summary>
    public DockReferenceGroupViewModel? ReferenceA
    {
        get => _referenceA;
        set
        {
            if (Set(ref _referenceA, value)) RefreshAvailability();
        }
    }

    /// <summary>第二基准。</summary>
    public DockReferenceGroupViewModel? ReferenceB
    {
        get => _referenceB;
        set
        {
            if (Set(ref _referenceB, value)) RefreshAvailability();
        }
    }

    /// <summary>添加基准命令。</summary>
    public AsyncRelayCommand AddReferenceCommand { get; }

    /// <summary>在 A+ 中选中当前基准组。</summary>
    public AsyncRelayCommand SelectReferenceCommand { get; }

    /// <summary>删除当前基准组。</summary>
    public RelayCommand RemoveReferenceCommand { get; }

    /// <summary>应用命令。</summary>
    public AsyncRelayCommand ApplyCommand { get; }

    /// <summary>下一个基准组的默认名称。</summary>
    public string NextReferenceName => $"基准 {_nextReferenceNumber++}";

    internal void ClearReferences()
    {
        SelectedReference = ReferenceA = ReferenceB = null;
        ReferenceGroups.Clear();
        _nextReferenceNumber = 1;
    }

    /// <summary>把新建的基准组加入列表。</summary>
    public void AddReference(DockReferenceGroupViewModel group)
    {
        ReferenceGroups.Add(group);
        if (ReferenceA == null) ReferenceA = group;
        else if (ReferenceB == null) ReferenceB = group;
        SelectedReference = group;
        RefreshAvailability();
    }

    /// <summary>从列表中移除一个基准组。</summary>
    public void RemoveReference(DockReferenceGroupViewModel group)
    {
        if (!ReferenceGroups.Remove(group)) return;
        if (ReferenceA == group) ReferenceA = ReferenceGroups.FirstOrDefault();
        if (ReferenceB == group) ReferenceB = ReferenceGroups.Skip(1).FirstOrDefault();
        if (SelectedReference == group) SelectedReference = null;
        RefreshAvailability();
    }

    /// <summary>构造批量吸附请求。</summary>
    public DockRequest CreateRequest()
    {
        if (ReferenceA == null) throw new InvalidOperationException("请先选择第一基准。");
        if (IsDual && ReferenceB == null) throw new InvalidOperationException("请先选择第二基准。");

        ArcEndpoint endpoints = ArcEndpoint.Both;
        DockCycleMode cycle = DockCycleMode.PingPong;
        foreach (OperationParameterViewModel parameter in Parameters)
        {
            if (parameter.Key == "endpoints") endpoints = (ArcEndpoint)(int)parameter.ToDouble();
            if (parameter.Key == "cycle") cycle = (DockCycleMode)(int)parameter.ToDouble();
        }

        var references = new List<DockReferenceGroup> { ReferenceA.Group };
        if (IsDual) references.Add(ReferenceB!.Group);
        return new DockRequest(SelectedKind, endpoints, cycle, references);
    }

    internal void SetContext(bool connected, bool hasArc)
    {
        _isConnected = connected;
        _hasArc = hasArc;
        RefreshAvailability();
    }

    /// <summary>刷新按钮状态。</summary>
    public void RefreshAvailability()
    {
        ApplyCommand.RaiseCanExecuteChanged();
        AddReferenceCommand.RaiseCanExecuteChanged();
        SelectReferenceCommand.RaiseCanExecuteChanged();
        RemoveReferenceCommand.RaiseCanExecuteChanged();
    }

    private bool CanApply()
    {
        if (!_isConnected || !_hasArc || ReferenceA == null) return false;
        if (SelectedKind == DockEditKind.Dual) return ReferenceB != null;
        return Parameters.All(parameter => parameter.Key != "endpoints" || parameter.ToDouble() > 0);
    }

    private async Task SelectSelectedReferenceAsync()
    {
        if (_selectedReference != null) await _selectReference(_selectedReference);
    }

    private void RemoveSelectedReference()
    {
        if (_selectedReference != null) RemoveReference(_selectedReference);
    }

    private void OnParameterChanged(object? sender, EventArgs e) => RefreshAvailability();
}
