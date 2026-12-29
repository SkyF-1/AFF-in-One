using System.Collections.ObjectModel;
using System.Globalization;
using Ao.Bridge.V6;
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
        _titleKey = title;
        Content = content;
    }

    /// <summary>标签文字。</summary>
    public string Title => Loc.Get(_titleKey);
    private readonly string _titleKey;

    /// <summary>标签内容。</summary>
    public object Content { get; }
}

internal enum EditBlockReason { None, Disconnected, Synchronizing, Loading, NoChart }

/// <summary>
/// “编辑”面板：变换、批量细分、批量吸附共用同一套标签框架。
/// </summary>
public sealed class EditContentViewModel : ObservableObject
{
    private EditCategoryViewModel? _selectedCategory;
    private bool _busy;
    private int _arcCount;
    private Func<string>? _feedback;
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
            new("Edit.Transform", transform),
            new("Edit.Split", split),
            new("Edit.Snap", dock)
        };
        SelectedCategory = Categories[0];
        foreach (var editor in new ObservableObject[] { Transform, Split, Dock })
            editor.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(Transform.SelectedOperation)) Report(null, false);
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
            Report(null, false);
        }
    }

    /// <summary>当前标签内容。</summary>
    public object? CurrentContent => _selectedCategory?.Content;

    /// <summary>连接到 A+。</summary>
    public AsyncRelayCommand ConnectCommand { get; }
    /// <summary>当前已连接。</summary>
    public bool Connected => _blockReason != EditBlockReason.Disconnected;
    /// <summary>执行期间锁定参数。</summary>
    public bool CanEdit => !_busy && _blockReason == EditBlockReason.None;
    private EditBlockReason _blockReason = EditBlockReason.Disconnected;
    /// <summary>当前操作的目标数。</summary>
    public string ApplyLabel
    {
        get
        {
            if (_busy) return Loc.Get("Common.Working");
            var verb = CurrentContent == Transform ? Loc.Format("Edit.Apply", Transform.SelectedOperation?.DisplayName) :
                CurrentContent == Split ? Loc.Get("Edit.ApplySplit") : Loc.Get("Edit.ApplySnap");
            return _arcCount == 0 ? verb : Loc.Format("Edit.ActionWithCount", verb, _arcCount);
        }
    }

    /// <summary>当前操作结果或缺少的必要条件。</summary>
    public string Hint
    {
        get
        {
            if (!Connected || _busy) return "";
            if (_blockReason != EditBlockReason.None) return _blockReason switch
            {
                EditBlockReason.Synchronizing => Loc.Get("Edit.WaitingForChartSync"),
                EditBlockReason.Loading => Loc.Get("Edit.LoadingChart"),
                _ => Loc.Get("Edit.OpenChartHint")
            };
            if (_failed) return _feedback?.Invoke() ?? "";
            if (_arcCount == 0) return Loc.Get("Edit.SelectArcsHint");
            if (CurrentContent == Dock)
            {
                if (Dock.ReferenceA == null) return Loc.Get("Edit.AddOrSelectTheFirstReference");
                if (Dock.IsDual && Dock.ReferenceB == null) return Loc.Get("Edit.SelectTheSecondReference");
                if (!Dock.IsDual && Dock.Parameters.Any(p => p.Key == "endpoints" && p.ToDouble() == 0))
                    return Loc.Get("Edit.SelectTheEndpointsToSnap");
            }
            return _feedback?.Invoke() ?? "";
        }
    }

    /// <summary>以错误颜色显示反馈。</summary>
    public bool Failed => _failed;

    internal void Report(Func<string>? message, bool failed)
    {
        _feedback = message;
        _failed = failed;
        OnPropertyChanged(nameof(Failed));
        OnPropertyChanged(nameof(Hint));
        OnPropertyChanged(nameof(ApplyLabel));
    }

    internal void SetContext(bool busy, int arcCount, EditBlockReason reason)
    {
        if (_busy == busy && _arcCount == arcCount && _blockReason == reason) return;
        bool wasConnected = Connected;
        _blockReason = reason;
        if (Connected != wasConnected || busy || _arcCount != arcCount)
        {
            _feedback = null;
            _failed = false;
        }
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
public sealed class EditOperationOption(string nameKey, string descriptionKey, object kind,
    IReadOnlyList<TransformParameter> parameters) : ObservableObject
{
    /// <summary>显示名称。</summary>
    public string DisplayName => Loc.Get(nameKey);
    /// <summary>效果说明。</summary>
    public string Description => Loc.Get(descriptionKey);
    /// <summary>业务枚举值。</summary>
    public object Kind => kind;
    /// <summary>参数定义。</summary>
    public IReadOnlyList<TransformParameter> Parameters => parameters;
}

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
                "Edit.Move",
                "Edit.MoveDescription",
                TransformEditKind.Translate,
                new[]
                {
                    new TransformParameter(EditService.TranslateXKey, "Edit.XOffset", 0, -10, 10, 2),
                    new TransformParameter(EditService.TranslateYKey, "Edit.YOffset", 0, -10, 10, 2)
                }),
            new(
                "Edit.Scale",
                "Edit.ScaleDescription",
                TransformEditKind.ScaleTime,
                new[]
                {
                    new TransformParameter(EditService.ScaleFactorKey, "Preferences.ScaleFactor", 1, 0.01, 10, 2),
                    new TransformParameter(EditService.ScaleCenterKey, "Preferences.CenterMs", -1, -1, 10000000, 0, TransformParameterKind.Integer)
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
                "Edit.SplitByBeat",
                "Edit.SplitSelectedArcsAtTheBeatlines",
                SplitEditKind.BeatSubdivision,
                Array.Empty<TransformParameter>()),
            new(
                "Edit.ByInterval",
                "Edit.SplitEachArcAtRegularIntervals",
                SplitEditKind.ByInterval,
                new[]
                {
                    new TransformParameter(EditService.IntervalKey, "Edit.IntervalMs", 200, 1, 600000, 0, TransformParameterKind.Integer)
                }),
            new(
                "Edit.EqualParts",
                "Edit.SplitByPartsDescription",
                SplitEditKind.ByParts,
                new[]
                {
                    new TransformParameter(EditService.PartsKey, "Edit.Parts", 2, 2, 1000, 0, TransformParameterKind.Integer)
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
    public string Summary => Arcs.Count == 0 ? Loc.Get("Edit.Empty") :
        Loc.Format("Edit.ArcsMs", Arcs.Count, Arcs[0].Timing, Arcs[^1].EndTiming);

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
                "Edit.OneReference",
                "Edit.SingleReferenceDescription",
                DockEditKind.Single,
                new[]
                {
                    new TransformParameter(
                        "endpoints",
                        "Edit.Endpoints",
                        (double)ArcEndpoint.Both,
                        0,
                        3,
                        0,
                        TransformParameterKind.Flags,
                        new[]
                        {
                            new TransformChoice("Edit.Start", (double)ArcEndpoint.Start, "Edit.SnapTheStartOfTheArc"),
                            new TransformChoice("Edit.End", (double)ArcEndpoint.End, "Edit.SnapTheEndOfTheArc")
                        })
                }),
            new(
                "Edit.TwoReferences",
                "Edit.SampleEachReferenceAtTheEndpoints",
                DockEditKind.Dual,
                new[]
                {
                    new TransformParameter(
                        "cycle",
                        "Edit.Direction",
                        0,
                        0,
                        1,
                        0,
                        TransformParameterKind.Choice,
                        new[]
                        {
                            new TransformChoice("Edit.Alternate", 0, "Edit.AlternateBetween12And2"),
                            new TransformChoice("Edit.OneWay", 1, "Edit.MoveAllArcsFromReference1")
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
    public string NextReferenceName => Loc.Format("Edit.Reference", _nextReferenceNumber++);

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
        if (ReferenceA == null) throw new InvalidOperationException(Loc.Get("Edit.SelectTheFirstReference"));
        if (IsDual && ReferenceB == null) throw new InvalidOperationException(Loc.Get("Edit.SecondReferenceRequired"));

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
