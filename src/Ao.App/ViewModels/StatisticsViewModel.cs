using Ao.Bridge;
using System.Globalization;
using Ao.Core;
using Ao.Core.Analysis;
using Avalonia;

namespace Ao.App.ViewModels;

/// <summary>统计树中的一行。</summary>
public sealed class StatisticsTreeRowViewModel : ObservableObject
{
    private readonly StatisticsTreeViewModel _tree;
    private bool _isExpanded;

    /// <summary>由报告节点创建行。</summary>
    /// <param name="node">报告节点。</param>
    /// <param name="depth">层级。</param>
    /// <param name="totalNotes">总物量，用于计算占比。</param>
    /// <param name="tree">所属树。</param>
    public StatisticsTreeRowViewModel(
        StatisticsTreeNode node,
        int depth,
        long totalNotes,
        StatisticsTreeViewModel tree)
    {
        _tree = tree;
        _node = node;
        ObjectCount = node.ObjectCount;
        NoteCount = node.NoteCount;
        Depth = depth;
        TotalNotes = totalNotes;
        _isExpanded = node.Children.Count > 0;

        Children = node.Children
            .Select(child => new StatisticsTreeRowViewModel(child, depth + 1, totalNotes, tree))
            .ToList();

        ToggleCommand = new RelayCommand(() => _tree.Toggle(this));
    }

    /// <summary>显示名。</summary>
    public string Name => _node.Name;
    private readonly StatisticsTreeNode _node;

    /// <summary>物件数。</summary>
    public long ObjectCount { get; }

    /// <summary>物量。</summary>
    public long NoteCount { get; }

    /// <summary>总物量。</summary>
    public long TotalNotes { get; }

    /// <summary>层级。</summary>
    public int Depth { get; }

    /// <summary>子行。</summary>
    public IReadOnlyList<StatisticsTreeRowViewModel> Children { get; }

    /// <summary>是否有子树。</summary>
    public bool HasChildren => Children.Count > 0;

    /// <summary>是否展开；收起后只显示当前行的合计。</summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (Set(ref _isExpanded, value)) OnPropertyChanged(nameof(Glyph));
        }
    }

    /// <summary>展开/收起标记。</summary>
    public string Glyph => !HasChildren ? "" : IsExpanded ? "▾" : "▸";

    /// <summary>左侧缩进。</summary>
    public Thickness Indent => new(Depth * 16, 0, 0, 0);

    /// <summary>物件数显示文本。</summary>
    public string ObjectCountText => ObjectCount.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>物量显示文本。</summary>
    public string NoteCountText => NoteCount.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>物量占比显示文本。</summary>
    public string NoteShareText => TotalNotes <= 0
        ? "—"
        : (NoteCount * 100.0 / TotalNotes).ToString("0.0", CultureInfo.InvariantCulture) + "%";

    /// <summary>点击行时展开/收起。</summary>
    public RelayCommand ToggleCommand { get; }
}

/// <summary>一棵可折叠的统计树。</summary>
public sealed class StatisticsTreeViewModel : ObservableObject
{
    private readonly IReadOnlyList<StatisticsTreeRowViewModel> _roots;
    private IReadOnlyList<StatisticsTreeRowViewModel> _rows;

    /// <summary>创建统计树。</summary>
    /// <param name="roots">根节点。</param>
    /// <param name="totalNotes">总物量。</param>
    public StatisticsTreeViewModel(IReadOnlyList<StatisticsTreeNode> roots, long totalNotes)
    {
        _roots = roots
            .Select(node => new StatisticsTreeRowViewModel(node, 0, totalNotes, this))
            .ToList();

        var rows = new List<StatisticsTreeRowViewModel>();
        foreach (StatisticsTreeRowViewModel root in _roots) AppendVisible(root, rows);
        _rows = rows;
    }

    /// <summary>当前可见的行。</summary>
    public IReadOnlyList<StatisticsTreeRowViewModel> Rows
    {
        get => _rows;
        private set => Set(ref _rows, value);
    }

    /// <summary>展开或收起一行。</summary>
    /// <param name="row">目标行。</param>
    public void Toggle(StatisticsTreeRowViewModel row)
    {
        if (!row.HasChildren) return;

        row.IsExpanded = !row.IsExpanded;
        var rows = new List<StatisticsTreeRowViewModel>();
        foreach (StatisticsTreeRowViewModel root in _roots) AppendVisible(root, rows);
        Rows = rows;
    }

    private static void AppendVisible(
        StatisticsTreeRowViewModel row,
        List<StatisticsTreeRowViewModel> rows)
    {
        rows.Add(row);
        if (!row.IsExpanded) return;

        foreach (StatisticsTreeRowViewModel child in row.Children) AppendVisible(child, rows);
    }
}

/// <summary>概况中的一行。</summary>
/// <param name="Label">名称。</param>
/// <param name="Value">显示值。</param>
public sealed record StatisticsDetailViewModel(string Label, string Value);

/// <summary>分布表中的一行。</summary>
/// <param name="Label">名称。</param>
/// <param name="PrimaryText">第一列。</param>
/// <param name="SecondaryText">第二列；没有第二列时为空。</param>
public sealed record StatisticsDistributionRowViewModel(
    string Label,
    string PrimaryText,
    string SecondaryText);

/// <summary>一个可折叠的分布分组。</summary>
public sealed class StatisticsDistributionViewModel : ObservableObject
{
    private bool _isExpanded = true;

    /// <summary>由报告中的分布创建。</summary>
    /// <param name="distribution">分布。</param>
    public StatisticsDistributionViewModel(StatisticsDistribution distribution)
    {
        Title = distribution.Title;
        PrimaryLabel = distribution.PrimaryLabel;
        SecondaryLabel = distribution.SecondaryLabel ?? "";
        Rows = distribution.Items
            .Select(item => new StatisticsDistributionRowViewModel(
                item.Label,
                item.Primary.ToString("N0", CultureInfo.InvariantCulture),
                item.Secondary is long secondary
                    ? secondary.ToString("N0", CultureInfo.InvariantCulture)
                    : ""))
            .ToList();

        ToggleCommand = new RelayCommand(() => IsExpanded = !IsExpanded);
    }

    /// <summary>分组标题。</summary>
    public string Title { get; }

    /// <summary>第一列标题。</summary>
    public string PrimaryLabel { get; }

    /// <summary>第二列标题；没有时为空。</summary>
    public string SecondaryLabel { get; }

    /// <summary>数据行。</summary>
    public IReadOnlyList<StatisticsDistributionRowViewModel> Rows { get; }

    /// <summary>是否展开。</summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (Set(ref _isExpanded, value)) OnPropertyChanged(nameof(Glyph));
        }
    }

    /// <summary>展开/收起标记，与树行保持一致。</summary>
    public string Glyph => IsExpanded ? "▾" : "▸";

    /// <summary>切换展开状态。</summary>
    public RelayCommand ToggleCommand { get; }
}

/// <summary>
/// 统计信息窗口的视图模型：只负责加载、切换排列和格式化。
/// </summary>
public sealed class StatisticsViewModel : ObservableObject
{
    private readonly Func<CancellationToken, Task<ChartStatisticsReport>> _load;
    private ChartStatisticsReport? _report;
    private StatisticsTreeViewModel _statementTree;
    private StatisticsTreeViewModel _featureTree;
    private IReadOnlyList<StatisticsDetailViewModel> _overview = Array.Empty<StatisticsDetailViewModel>();
    private IReadOnlyList<StatisticsDistributionViewModel> _distributions = Array.Empty<StatisticsDistributionViewModel>();
    private int _selectedTreeModeIndex;
    private bool _isBusy;
    private bool _isOverviewExpanded = true;
    private bool _isTreeExpanded = true;
    private string _errorMessage = "";
    private string _statusKey = "Statistics.NotLoaded";
    private DateTime _updated;
    private Exception? _lastError;

    /// <summary>创建统计窗口视图模型。</summary>
    /// <param name="load">读取并计算统计报告。</param>
    public StatisticsViewModel(Func<CancellationToken, Task<ChartStatisticsReport>> load)
    {
        _load = load;
        _statementTree = new StatisticsTreeViewModel(Array.Empty<StatisticsTreeNode>(), 0);
        _featureTree = new StatisticsTreeViewModel(Array.Empty<StatisticsTreeNode>(), 0);
        RefreshCommand = new AsyncRelayCommand(RefreshAsync);
        ToggleOverviewCommand = new RelayCommand(() => IsOverviewExpanded = !IsOverviewExpanded);
        ToggleTreeCommand = new RelayCommand(() => IsTreeExpanded = !IsTreeExpanded);
    }

    /// <summary>排列方式选项。</summary>
    public IReadOnlyList<string> TreeModes => new[] { Loc.Get("Statistics.ByStatement"), Loc.Get("Statistics.ByFeature") };

    /// <summary>排列方式索引：0 按语句，1 按特征。</summary>
    public int SelectedTreeModeIndex
    {
        get => _selectedTreeModeIndex;
        set
        {
            int normalized = value is 0 or 1 ? value : 0;
            if (!Set(ref _selectedTreeModeIndex, normalized)) return;
            OnPropertyChanged(nameof(Tree));
        }
    }

    /// <summary>当前排列方式对应的树。</summary>
    public StatisticsTreeViewModel Tree => _selectedTreeModeIndex == 1 ? _featureTree : _statementTree;

    /// <summary>谱面概况是否展开。</summary>
    public bool IsOverviewExpanded
    {
        get => _isOverviewExpanded;
        set
        {
            if (Set(ref _isOverviewExpanded, value)) OnPropertyChanged(nameof(OverviewGlyph));
        }
    }

    /// <summary>谱面概况的展开/收起标记。</summary>
    public string OverviewGlyph => IsOverviewExpanded ? "▾" : "▸";

    /// <summary>切换谱面概况。</summary>
    public RelayCommand ToggleOverviewCommand { get; }

    /// <summary>物件统计是否展开。</summary>
    public bool IsTreeExpanded
    {
        get => _isTreeExpanded;
        set
        {
            if (Set(ref _isTreeExpanded, value)) OnPropertyChanged(nameof(TreeGlyph));
        }
    }

    /// <summary>物件统计的展开/收起标记。</summary>
    public string TreeGlyph => IsTreeExpanded ? "▾" : "▸";

    /// <summary>切换物件统计。</summary>
    public RelayCommand ToggleTreeCommand { get; }

    /// <summary>谱面概况。</summary>
    public IReadOnlyList<StatisticsDetailViewModel> Overview
    {
        get => _overview;
        private set => Set(ref _overview, value);
    }

    /// <summary>附加分布。</summary>
    public IReadOnlyList<StatisticsDistributionViewModel> Distributions
    {
        get => _distributions;
        private set => Set(ref _distributions, value);
    }

    /// <summary>是否已有数据。</summary>
    public bool HasData => _report != null;

    /// <summary>是否正在读取。</summary>
    public bool IsBusy
    {
        get => _isBusy;
        private set => Set(ref _isBusy, value);
    }

    /// <summary>错误提示。</summary>
    public string ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (Set(ref _errorMessage, value)) OnPropertyChanged(nameof(HasError));
        }
    }

    /// <summary>是否显示错误提示。</summary>
    public bool HasError => _errorMessage.Length > 0;

    /// <summary>顶部状态文本。</summary>
    public string StatusText => Loc.Format(_statusKey, _updated);

    private void SetStatus(string key, Exception? error = null)
    {
        _statusKey = key;
        _lastError = error;
        ErrorMessage = error == null ? "" : FriendlyError(error);
        OnPropertyChanged(nameof(StatusText));
    }

    internal void RefreshLanguage()
    {
        int mode = SelectedTreeModeIndex;
        OnPropertyChanged(nameof(TreeModes));
        SelectedTreeModeIndex = mode;
        SetStatus(_statusKey, _lastError);
        if (_report == null) return;
        Overview = BuildOverview(_report);
        foreach (var row in _statementTree.Rows.Concat(_featureTree.Rows))
            row.NotifyLanguage(nameof(row.Name));
        Distributions = _report.Distributions.Select((d, index) => new StatisticsDistributionViewModel(d)
        {
            IsExpanded = Distributions[index].IsExpanded
        }).ToList();
    }

    /// <summary>刷新命令。</summary>
    public AsyncRelayCommand RefreshCommand { get; }

    private int _generation;

    internal void ResetChart(bool loaded)
    {
        ++_generation;
        _report = null;
        _statementTree = new StatisticsTreeViewModel(Array.Empty<StatisticsTreeNode>(), 0);
        _featureTree = new StatisticsTreeViewModel(Array.Empty<StatisticsTreeNode>(), 0);
        Overview = Array.Empty<StatisticsDetailViewModel>();
        Distributions = Array.Empty<StatisticsDistributionViewModel>();
        SetStatus("Overview.NoChartOpen");
        OnPropertyChanged(nameof(HasData));
        OnPropertyChanged(nameof(Tree));
        IsBusy = false;
        if (loaded) _ = RefreshAsync();
    }

    /// <summary>重新读取当前谱面。</summary>
    public async Task RefreshAsync()
    {
        if (IsBusy) return;

        int generation = _generation;
        IsBusy = true;
        SetStatus("Statistics.Loading");
        try
        {
            ChartStatisticsReport report = await _load(CancellationToken.None);
            if (_generation != generation) return;
            Apply(report);
            _updated = DateTime.Now;
            SetStatus("Statistics.Updated");
        }
        catch (Exception ex)
        {
            if (_generation != generation) return;
            SetStatus("Statistics.CouldNotLoad", ex);
        }
        finally
        {
            if (_generation == generation) IsBusy = false;
        }
    }

    private void Apply(ChartStatisticsReport report)
    {
        _report = report;
        _statementTree = new StatisticsTreeViewModel(report.StatementTree, report.TotalNotes);
        _featureTree = new StatisticsTreeViewModel(report.FeatureTree, report.TotalNotes);
        Overview = BuildOverview(report);
        Distributions = report.Distributions
            .Select(distribution => new StatisticsDistributionViewModel(distribution))
            .ToList();

        OnPropertyChanged(nameof(HasData));
        OnPropertyChanged(nameof(Tree));
    }

    private static IReadOnlyList<StatisticsDetailViewModel> BuildOverview(ChartStatisticsReport report)
    {
        var rows = new List<StatisticsDetailViewModel>();

        if (!string.IsNullOrWhiteSpace(report.Title)) rows.Add(new(Loc.Get("Statistics.Title"), report.Title!));
        if (!string.IsNullOrWhiteSpace(report.Artist)) rows.Add(new(Loc.Get("Slst.Artist"), report.Artist!));
        if (!string.IsNullOrWhiteSpace(report.ChartDesigner)) rows.Add(new(Loc.Get("Library.Charter"), report.ChartDesigner!));

        rows.Add(new(Loc.Get("Project.Difficulty"), report.Difficulty < 0
            ? "-"
            : $"{report.Difficulty} ({ProjectState.Name(report.Difficulty)})"));
        rows.Add(new(Loc.Get("Statistics.Duration"), FormatDuration(report.ChartLength)));
        rows.Add(new("BPM", FormatBpm(report.BpmMin, report.BpmMax)));
        rows.Add(new(Loc.Get("Statistics.TimingPoints"), report.TimingPointCount.ToString("N0", CultureInfo.InvariantCulture)));
        rows.Add(new(Loc.Get("Statistics.TimingGroups"), report.TimingGroupCount.ToString("N0", CultureInfo.InvariantCulture)));
        rows.Add(new(Loc.Get("Statistics.Notes"), report.TotalNotes.ToString("N0", CultureInfo.InvariantCulture)));
        rows.Add(new(Loc.Get("Statistics.Objects"), Loc.Format("Statistics.JudgedTotal", report.TotalNoteObjects, report.TotalObjects)));
        rows.Add(new(Loc.Get("Statistics.AverageDensity"), $"{report.AverageNotesPerSecond:0.00} /s"));
        rows.Add(new(Loc.Get("Statistics.PeakDensity"), report.PeakNotesPerSecond <= 0
            ? "-"
            : $"{report.PeakNotesPerSecond:N0} /s @ {FormatTime(report.PeakWindowStart)}"));
        rows.Add(new(Loc.Get("Statistics.FirstObject"), FormatTime(report.FirstObjectTiming)));
        rows.Add(new(Loc.Get("Statistics.LastObjectEnds"), FormatTime(report.LastObjectEndTiming)));
        rows.Add(new(Loc.Get("Statistics.AudioOffset"), $"{report.AudioOffset:N0} ms"));
        rows.Add(new(Loc.Get("Statistics.TimingDensityFactor"), report.TimingPointDensityFactor.ToString("0.###", CultureInfo.InvariantCulture)));
        rows.Add(new(Loc.Get("Statistics.ExcludedNotes"), Loc.Format("Statistics.NoteCount", report.ExcludedNoteCount)));
        if (!string.IsNullOrWhiteSpace(report.AffPath)) rows.Add(new(Loc.Get("Project.ChartFile"), report.AffPath!));

        return rows;
    }

    private static string FriendlyError(Exception exception) => exception switch
    {
        BridgeException { Code: BridgeErrorCode.NotConnected or BridgeErrorCode.ChartNotLoaded
            or BridgeErrorCode.UnknownMethod or BridgeErrorCode.ProtocolMismatch } => BridgeText.Describe(exception),
        _ => Loc.Format("Statistics.CouldNotLoadStatistics", BridgeText.Describe(exception))
    };

    private static string FormatDuration(int milliseconds) => milliseconds <= 0
        ? "-"
        : FormatTime(milliseconds);

    private static string FormatTime(int? milliseconds)
    {
        if (milliseconds is not int value) return "-";

        TimeSpan time = TimeSpan.FromMilliseconds(Math.Max(0, value));
        return time.TotalHours >= 1
            ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}.{time.Milliseconds:000}"
            : $"{time.Minutes}:{time.Seconds:00}.{time.Milliseconds:000}";
    }

    private static string FormatBpm(double? minimum, double? maximum)
    {
        if (minimum is not double min || maximum is not double max) return "-";
        return Math.Abs(max - min) < 0.0001
            ? min.ToString("0.##", CultureInfo.InvariantCulture)
            : $"{min:0.##} – {max:0.##}";
    }
}
