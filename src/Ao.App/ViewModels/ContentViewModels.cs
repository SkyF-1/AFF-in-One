using System.Collections.ObjectModel;
using System.Globalization;
using Ao.Bridge;
using Ao.Core.Transforms;

namespace Ao.App.ViewModels;

/// <summary>工程面板：文件夹、难度、文件路径与连接参数。</summary>
public sealed class ProjectContentViewModel : ObservableObject
{
    private string _folder = "(未打开工程)";
    private string _difficulty = "-";
    private string _affPath = "(无)";
    private string _host = "127.0.0.1";
    private string _portText = Wire.DefaultPort.ToString(CultureInfo.InvariantCulture);

    /// <summary>创建面板内容。</summary>
    /// <param name="connect">连接命令。</param>
    /// <param name="disconnect">断开命令。</param>
    public ProjectContentViewModel(AsyncRelayCommand connect, AsyncRelayCommand disconnect)
    {
        ConnectCommand = connect;
        DisconnectCommand = disconnect;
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

    /// <summary>连接地址。</summary>
    public string Host
    {
        get => _host;
        set => Set(ref _host, value);
    }

    /// <summary>连接端口。</summary>
    public string PortText
    {
        get => _portText;
        set => Set(ref _portText, value);
    }

    /// <summary>连接命令。</summary>
    public AsyncRelayCommand ConnectCommand { get; }

    /// <summary>断开命令。</summary>
    public AsyncRelayCommand DisconnectCommand { get; }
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
    public void SetRows(IReadOnlyList<NoteRef> notes)
    {
        Rows.Clear();
        foreach (NoteRef note in notes) Rows.Add(new NoteRowViewModel(note));

        int arcCount = notes.Count(n => n.Kind == "arc");
        Summary = $"{notes.Count} 个物件（{arcCount} 个 Arc）";
    }
}

/// <summary>变换面板：选择变换、填参数、应用。</summary>
public sealed class TransformContentViewModel : ObservableObject
{
    private readonly Func<Task> _apply;
    private IArcTransform? _selectedTransform;

    /// <summary>创建面板内容。</summary>
    /// <param name="apply">应用变换的异步动作。</param>
    public TransformContentViewModel(Func<Task> apply)
    {
        _apply = apply;
        Transforms = new ObservableCollection<IArcTransform>(TransformCatalog.All);
        Parameters = new ObservableCollection<TransformParameterViewModel>();
        ApplyCommand = new AsyncRelayCommand(_apply, () => _selectedTransform != null);

        SelectedTransform = Transforms.FirstOrDefault();
    }

    /// <summary>可用变换。</summary>
    public ObservableCollection<IArcTransform> Transforms { get; }

    /// <summary>当前变换的参数。</summary>
    public ObservableCollection<TransformParameterViewModel> Parameters { get; }

    /// <summary>当前选中的变换。</summary>
    public IArcTransform? SelectedTransform
    {
        get => _selectedTransform;
        set
        {
            if (!Set(ref _selectedTransform, value)) return;

            Parameters.Clear();
            if (value != null)
            {
                foreach (TransformParameter parameter in value.Parameters)
                {
                    Parameters.Add(new TransformParameterViewModel(parameter));
                }
            }

            OnPropertyChanged(nameof(Description));
            ApplyCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>当前变换的说明。</summary>
    public string Description => _selectedTransform?.Description ?? "";

    /// <summary>应用命令。</summary>
    public AsyncRelayCommand ApplyCommand { get; }

    /// <summary>收集当前参数值。</summary>
    /// <returns>参数键到数值的映射。</returns>
    public IReadOnlyDictionary<string, double> CollectParameters()
        => Parameters.ToDictionary(p => p.Key, p => p.ToDouble());
}

/// <summary>日志面板。</summary>
public sealed class LogContentViewModel : ObservableObject
{
    private readonly List<string> _lines = new();
    private string _text = "";

    /// <summary>创建面板内容。</summary>
    public LogContentViewModel()
    {
        ClearCommand = new RelayCommand(Clear);
    }

    /// <summary>日志全文。</summary>
    public string Text
    {
        get => _text;
        private set => Set(ref _text, value);
    }

    /// <summary>清空命令。</summary>
    public RelayCommand ClearCommand { get; }

    /// <summary>追加一行。</summary>
    /// <param name="message">内容。</param>
    public void Append(string message)
    {
        _lines.Add($"[{DateTime.Now:HH:mm:ss}] {message}");
        if (_lines.Count > 500) _lines.RemoveRange(0, _lines.Count - 500);
        Text = string.Join(Environment.NewLine, _lines);
    }

    /// <summary>清空日志。</summary>
    public void Clear()
    {
        _lines.Clear();
        Text = "";
    }
}
