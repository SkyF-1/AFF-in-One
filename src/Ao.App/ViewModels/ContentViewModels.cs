using System.Collections.ObjectModel;
using System.Globalization;
using Ao.Bridge.V6;

namespace Ao.App.ViewModels;

/// <summary>工程面板：文件夹、难度、文件路径与连接信息。</summary>
/// <remarks>连接地址与端口在首选项中修改，这里只展示当前目标。</remarks>
public sealed class ProjectContentViewModel : ObservableObject
{
    private string? _folder;
    private string _difficulty = "-";
    private string? _affPath;
    private string _host;
    private string _portText;

    /// <summary>创建面板内容。</summary>
    /// <param name="connect">连接命令。</param>
    /// <param name="disconnect">断开命令。</param>
    /// <param name="openPreferences">打开首选项命令。</param>
    /// <param name="host">当前连接地址。</param>
    /// <param name="port">当前连接端口。</param>
    public ProjectContentViewModel(
        AsyncRelayCommand connect,
        AsyncRelayCommand disconnect,
        RelayCommand openPreferences,
        string host,
        int port)
    {
        ConnectCommand = connect;
        DisconnectCommand = disconnect;
        OpenPreferencesCommand = openPreferences;
        _host = host;
        _portText = port.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>工程文件夹。</summary>
    public string? Folder
    {
        get => _folder;
        set
        {
            if (!Set(ref _folder, value)) return;
            OnPropertyChanged(nameof(FolderText));
            OnPropertyChanged(nameof(DisplayName));
        }
    }

    /// <summary>工程文件夹显示文本。</summary>
    public string FolderText => Folder ?? Loc.Get("Project.NoProjectOpen");

    /// <summary>当前难度。</summary>
    public string Difficulty
    {
        get => _difficulty;
        set { if (Set(ref _difficulty, value)) OnPropertyChanged(nameof(DisplayName)); }
    }

    /// <summary>工具栏中只显示最后一级工程名和难度。</summary>
    public string DisplayName => Folder == null ? Loc.Get("Common.Library") :
        $"{Path.GetFileName(Path.TrimEndingDirectorySeparator(Folder))}  ·  {Difficulty}";

    /// <summary>当前 aff 路径。</summary>
    public string? AffPath
    {
        get => _affPath;
        set { if (Set(ref _affPath, value)) OnPropertyChanged(nameof(AffPathText)); }
    }

    /// <summary>当前 aff 路径显示文本。</summary>
    public string AffPathText => AffPath ?? Loc.Get("Common.None");

    /// <summary>连接地址（只读；在首选项中修改）。</summary>
    public string Host => _host;

    /// <summary>连接端口（只读；在首选项中修改）。</summary>
    public string PortText => _portText;

    /// <summary>连接目标的显示文本。</summary>
    public string ConnectionText => $"{_host}:{_portText}";

    /// <summary>连接命令。</summary>
    public AsyncRelayCommand ConnectCommand { get; }

    /// <summary>断开命令。</summary>
    public AsyncRelayCommand DisconnectCommand { get; }

    /// <summary>打开首选项命令。</summary>
    public RelayCommand OpenPreferencesCommand { get; }

    /// <summary>更新展示的连接目标。</summary>
    /// <param name="host">地址。</param>
    /// <param name="port">端口。</param>
    public void SetConnection(string host, int port)
    {
        _host = host;
        _portText = port.ToString(CultureInfo.InvariantCulture);
        OnPropertyChanged(nameof(Host));
        OnPropertyChanged(nameof(PortText));
        OnPropertyChanged(nameof(ConnectionText));
    }
}

/// <summary>选择面板：A+ 当前选中的物件。</summary>
public sealed class SelectionContentViewModel : ObservableObject
{
    /// <summary>创建面板内容。</summary>
    /// <param name="refresh">刷新命令。</param>
    public SelectionContentViewModel(AsyncRelayCommand refresh)
    {
        RefreshCommand = refresh;
    }

    /// <summary>列表行。</summary>
    public ObservableCollection<NoteRowViewModel> Rows { get; } = new();

    /// <summary>当前可用于批量编辑的 Arc 数量。</summary>
    public int ArcCount { get; private set; }

    /// <summary>统计摘要。</summary>
    public string Summary => Rows.Count == 0 ? Loc.Get("Selection.Empty")
        : Loc.Format("Selection.SelectedArcs", Rows.Count, ArcCount);

    /// <summary>刷新命令。</summary>
    public AsyncRelayCommand RefreshCommand { get; }

    /// <summary>用新的选择集替换列表。</summary>
    /// <param name="notes">选择集。</param>
    /// <returns>选择的物件是否发生变化。</returns>
    public bool SetRows(IReadOnlyList<AffObjectDto> notes)
    {
        // 定时轮询中未变化的行保持原对象，避免打断列表选择和滚动。
        bool changed = Rows.Count != notes.Count;
        while (Rows.Count > notes.Count) Rows.RemoveAt(Rows.Count - 1);
        for (int i = 0; i < notes.Count; i++)
        {
            if (i == Rows.Count) Rows.Add(new NoteRowViewModel(notes[i]));
            else if (!Rows[i].Matches(notes[i]))
            {
                changed |= Rows[i].Id != notes[i].Id;
                Rows[i] = new NoteRowViewModel(notes[i]);
            }
        }
        ArcCount = notes.Count(n => n.Kind == "arc" && n.Timing.HasValue && n.EndTiming.HasValue);
        OnPropertyChanged(nameof(Summary));
        return changed;
    }
}

/// <summary>日志面板。</summary>
public sealed class LogContentViewModel : ObservableObject
{
    private readonly List<string> _lines = new();
    private string _text = "";
    private int _maxLines;

    /// <summary>创建面板内容。</summary>
    /// <param name="maxLines">保留的最大行数。</param>
    public LogContentViewModel(int maxLines = 500)
    {
        _maxLines = Math.Clamp(maxLines, 100, 10000);
        ClearCommand = new RelayCommand(Clear);
    }

    /// <summary>日志全文。</summary>
    public string Text
    {
        get => _text;
        private set => Set(ref _text, value);
    }

    /// <summary>折叠日志栏中的最后一条记录。</summary>
    public string Latest => _lines.LastOrDefault() ?? "";

    /// <summary>保留的最大行数；调小时立即截断。</summary>
    public int MaxLines
    {
        get => _maxLines;
        set
        {
            int clamped = Math.Clamp(value, 100, 10000);
            if (_maxLines == clamped) return;

            _maxLines = clamped;
            Trim();
            Text = string.Join(Environment.NewLine, _lines);
        }
    }

    /// <summary>清空命令。</summary>
    public RelayCommand ClearCommand { get; }

    /// <summary>追加一行。</summary>
    /// <param name="message">内容。</param>
    public void Append(string message)
    {
        _lines.Add($"[{DateTime.Now:HH:mm:ss}] {message}");
        OnPropertyChanged(nameof(Latest));
        Trim();
        Text = string.Join(Environment.NewLine, _lines);
    }

    /// <summary>清空日志。</summary>
    public void Clear()
    {
        _lines.Clear();
        OnPropertyChanged(nameof(Latest));
        Text = "";
    }

    private void Trim()
    {
        if (_lines.Count > _maxLines) _lines.RemoveRange(0, _lines.Count - _maxLines);
    }
}
