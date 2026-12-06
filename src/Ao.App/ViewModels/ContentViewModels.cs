using System.Collections.ObjectModel;
using System.Globalization;
using Ao.Bridge.V5;

namespace Ao.App.ViewModels;

/// <summary>工程面板：文件夹、难度、文件路径与连接信息。</summary>
/// <remarks>连接地址与端口在首选项中修改，这里只展示当前目标。</remarks>
public sealed class ProjectContentViewModel : ObservableObject
{
    private string _folder = "(未打开工程)";
    private string _difficulty = "-";
    private string _affPath = "(无)";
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
    public string Folder
    {
        get => _folder;
        set => Set(ref _folder, value);
    }

    /// <summary>当前难度。</summary>
    public string Difficulty
    {
        get => _difficulty;
        set => Set(ref _difficulty, value);
    }

    /// <summary>当前 aff 路径。</summary>
    public string AffPath
    {
        get => _affPath;
        set => Set(ref _affPath, value);
    }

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
    private string _summary = "0 个物件";

    /// <summary>创建面板内容。</summary>
    /// <param name="refresh">刷新命令。</param>
    public SelectionContentViewModel(AsyncRelayCommand refresh)
    {
        RefreshCommand = refresh;
    }

    /// <summary>列表行。</summary>
    public ObservableCollection<NoteRowViewModel> Rows { get; } = new();

    /// <summary>统计摘要。</summary>
    public string Summary
    {
        get => _summary;
        private set => Set(ref _summary, value);
    }

    /// <summary>刷新命令。</summary>
    public AsyncRelayCommand RefreshCommand { get; }

    /// <summary>用新的选择集替换列表。</summary>
    /// <param name="notes">选择集。</param>
    public void SetRows(IReadOnlyList<AffObjectDto> notes)
    {
        Rows.Clear();
        foreach (AffObjectDto note in notes) Rows.Add(new NoteRowViewModel(note));

        int arcCount = notes.Count(n => n.Kind == "arc");
        Summary = $"{notes.Count} 个物件（{arcCount} 个 Arc）";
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
        Trim();
        Text = string.Join(Environment.NewLine, _lines);
    }

    /// <summary>清空日志。</summary>
    public void Clear()
    {
        _lines.Clear();
        Text = "";
    }

    private void Trim()
    {
        if (_lines.Count > _maxLines) _lines.RemoveRange(0, _lines.Count - _maxLines);
    }
}
