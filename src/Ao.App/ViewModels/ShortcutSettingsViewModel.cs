using System.Collections.ObjectModel;
using Ao.App.Shortcuts;
using Ao.Core.Editing;
using Ao.Core.Preferences;
using Avalonia.Input;

namespace Ao.App.ViewModels;

/// <summary>快捷键设置中的一行。</summary>
public sealed class ShortcutRowViewModel : ObservableObject
{
    private readonly Action<ShortcutRowViewModel> _beginCapture;
    private readonly Action<ShortcutRowViewModel> _clear;
    private string _gesture;
    private bool _isCapturing;

    /// <summary>创建一行。</summary>
    /// <param name="definition">动作定义。</param>
    /// <param name="gesture">当前快捷键文本。</param>
    /// <param name="beginCapture">请求开始捕获。</param>
    /// <param name="clear">请求清除。</param>
    public ShortcutRowViewModel(
        EditShortcutDefinition definition,
        string gesture,
        Action<ShortcutRowViewModel> beginCapture,
        Action<ShortcutRowViewModel> clear)
    {
        Definition = definition;
        _gesture = gesture ?? "";
        _beginCapture = beginCapture;
        _clear = clear;
        ChangeCommand = new RelayCommand(() => _beginCapture(this));
        ClearCommand = new RelayCommand(() => _clear(this));
    }

    /// <summary>动作定义。</summary>
    public EditShortcutDefinition Definition { get; }

    /// <summary>动作标识。</summary>
    public string ActionId => Definition.Id;

    /// <summary>动作名称。</summary>
    public string DisplayName => Definition.DisplayName;

    /// <summary>当前快捷键文本；空字符串表示禁用。</summary>
    public string Gesture => _gesture;

    /// <summary>界面显示的快捷键。</summary>
    public string GestureText => IsCapturing
        ? "请按新的快捷键…"
        : string.IsNullOrEmpty(_gesture) ? "未设置" : _gesture;

    /// <summary>是否正在等待按键。</summary>
    public bool IsCapturing
    {
        get => _isCapturing;
        private set
        {
            if (!Set(ref _isCapturing, value)) return;
            OnPropertyChanged(nameof(GestureText));
        }
    }

    /// <summary>更改快捷键。</summary>
    public RelayCommand ChangeCommand { get; }

    /// <summary>清除快捷键。</summary>
    public RelayCommand ClearCommand { get; }

    internal void SetGesture(string gesture)
    {
        _gesture = gesture ?? "";
        OnPropertyChanged(nameof(Gesture));
        OnPropertyChanged(nameof(GestureText));
    }

    internal void SetCapturing(bool value) => IsCapturing = value;
}

/// <summary>快捷键设置对话框：编辑 5 个编辑操作快捷键。</summary>
public sealed class ShortcutSettingsViewModel : ObservableObject
{
    private readonly Func<ShortcutPreferences, string?> _commit;
    private ShortcutRowViewModel? _recording;
    private string _errorMessage = "";
    private bool _canSave = true;

    /// <summary>创建视图模型。</summary>
    /// <param name="current">当前首选项。</param>
    /// <param name="commit">提交快捷键；返回 <c>null</c> 表示成功。</param>
    public ShortcutSettingsViewModel(ShortcutPreferences current, Func<ShortcutPreferences, string?> commit)
    {
        _commit = commit;
        Rows = new ObservableCollection<ShortcutRowViewModel>();

        foreach (EditShortcutDefinition definition in EditShortcutCatalog.All)
        {
            string gesture = current.Edit != null &&
                             current.Edit.TryGetValue(definition.Id, out string? value)
                ? value ?? ""
                : definition.DefaultGesture;
            Rows.Add(new ShortcutRowViewModel(definition, gesture, BeginCapture, Clear));
        }

        ResetDefaultsCommand = new RelayCommand(ResetDefaults);
        OkCommand = new RelayCommand(Ok, () => CanSave);
        CancelCommand = new RelayCommand(() => CloseRequested?.Invoke(this, EventArgs.Empty));
    }

    /// <summary>请求关闭对话框。</summary>
    public event EventHandler? CloseRequested;

    /// <summary>所有快捷键行。</summary>
    public ObservableCollection<ShortcutRowViewModel> Rows { get; }

    /// <summary>是否正在捕获按键。</summary>
    public bool IsCapturing => _recording != null;

    /// <summary>恢复默认。</summary>
    public RelayCommand ResetDefaultsCommand { get; }

    /// <summary>确定。</summary>
    public RelayCommand OkCommand { get; }

    /// <summary>取消。</summary>
    public RelayCommand CancelCommand { get; }

    /// <summary>错误提示；为空表示没有错误。</summary>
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

    /// <summary>当前是否可以保存。</summary>
    public bool CanSave
    {
        get => _canSave;
        private set
        {
            if (!Set(ref _canSave, value)) return;
            OkCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>处理窗口按键；返回是否已经消费。</summary>
    /// <param name="key">按键。</param>
    /// <param name="modifiers">修饰键。</param>
    /// <returns>是否已处理。</returns>
    public bool HandleKey(Key key, KeyModifiers modifiers)
    {
        if (_recording == null) return false;

        if (key == Key.Escape)
        {
            CancelCapture();
            return true;
        }

        if (key is Key.Back or Key.Delete && modifiers == KeyModifiers.None)
        {
            _recording.SetGesture("");
            CancelCapture();
            ErrorMessage = "";
            return true;
        }

        // 只按修饰键时继续等待，不提示错误。
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift
            or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin)
        {
            return true;
        }

        string? text = ShortcutGestureHelper.Format(key, modifiers);
        if (text == null)
        {
            ErrorMessage = "请使用 Ctrl/Alt/Shift 加字母、数字、方向键或 F1–F12。";
            return true;
        }

        if (!ShortcutGestureHelper.TryParse(text, out KeyGesture? gesture) || gesture == null) return true;
        if (IsReserved(gesture))
        {
            ErrorMessage = "该快捷键已被系统菜单占用。";
            return true;
        }

        foreach (ShortcutRowViewModel row in Rows)
        {
            if (row == _recording) continue;
            if (ShortcutGestureHelper.TryParse(row.Gesture, out KeyGesture? existing) &&
                existing != null &&
                existing.Key == gesture.Key &&
                existing.KeyModifiers == gesture.KeyModifiers)
            {
                ErrorMessage = $"该快捷键已被“{row.DisplayName}”占用。";
                return true;
            }
        }

        _recording.SetGesture(text);
        CancelCapture();
        ErrorMessage = "";
        return true;
    }

    private void BeginCapture(ShortcutRowViewModel row)
    {
        CancelCapture();
        _recording = row;
        row.SetCapturing(true);
        OnPropertyChanged(nameof(IsCapturing));
        ErrorMessage = "";
    }

    private void Clear(ShortcutRowViewModel row)
    {
        row.SetGesture("");
        if (_recording == row) CancelCapture();
        ErrorMessage = "";
    }

    private void CancelCapture()
    {
        if (_recording == null) return;
        _recording.SetCapturing(false);
        _recording = null;
        OnPropertyChanged(nameof(IsCapturing));
    }

    private void ResetDefaults()
    {
        CancelCapture();
        foreach (ShortcutRowViewModel row in Rows)
        {
            row.SetGesture(EditShortcutCatalog.DefaultGesture(row.ActionId));
        }

        ErrorMessage = "";
    }

    private void Ok()
    {
        CancelCapture();

        var shortcuts = new ShortcutPreferences();
        foreach (ShortcutRowViewModel row in Rows)
        {
            shortcuts.Edit[row.ActionId] = row.Gesture;
        }

        string? error = _commit(shortcuts);
        if (error != null)
        {
            ErrorMessage = error;
            return;
        }

        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private static bool IsReserved(KeyGesture gesture)
    {
        foreach (KeyGesture reserved in ShortcutGestureHelper.ReservedGestures)
        {
            if (reserved.Key == gesture.Key && reserved.KeyModifiers == gesture.KeyModifiers) return true;
        }

        return false;
    }
}
