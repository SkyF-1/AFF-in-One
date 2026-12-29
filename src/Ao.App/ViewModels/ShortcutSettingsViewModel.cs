using System.Collections.ObjectModel;
using Ao.App.Shortcuts;
using Ao.Core.Editing;
using Ao.Core.Preferences;
using Ao.Core.Navigation;
using Avalonia.Input;

namespace Ao.App.ViewModels;

/// <summary>键盘和导航快捷键使用同一套显示、录入和清除操作。</summary>
public abstract class BindingRowViewModel : ObservableObject
{
    private string _gesture;
    private bool _isCapturing;

    internal BindingRowViewModel(string gesture, Action<BindingRowViewModel> change, Action<BindingRowViewModel> clear)
    {
        _gesture = gesture;
        ChangeCommand = new RelayCommand(() => change(this));
        ClearCommand = new RelayCommand(() => clear(this));
    }

    /// <summary>操作名称。</summary>
    public abstract string DisplayName { get; }

    /// <summary>保存到首选项的值。空值表示禁用。</summary>
    public string Gesture => _gesture;

    internal virtual string Prompt => Loc.Get("Shortcut.PressAShortcut");
    internal virtual string FormattedGesture => Gesture;

    /// <summary>当前绑定或录入提示。</summary>
    public string GestureText => IsCapturing ? Prompt : Gesture.Length == 0 ? Loc.Get("Common.Unassigned") : FormattedGesture;

    /// <summary>是否正在等待输入。</summary>
    public bool IsCapturing => _isCapturing;

    /// <summary>再次点击取消录入。</summary>
    public string ChangeLabel => IsCapturing ? Loc.Get("Common.Cancel") : Loc.Get("Common.Change");

    /// <summary>开始或取消更改。</summary>
    public RelayCommand ChangeCommand { get; }

    /// <summary>清除快捷键。</summary>
    public RelayCommand ClearCommand { get; }

    internal void SetGesture(string gesture)
    {
        if (Set(ref _gesture, gesture, nameof(Gesture))) OnPropertyChanged(nameof(GestureText));
    }

    internal void SetCapturing(bool value)
    {
        if (!Set(ref _isCapturing, value, nameof(IsCapturing))) return;
        OnPropertyChanged(nameof(GestureText));
        OnPropertyChanged(nameof(ChangeLabel));
    }
}

/// <summary>编辑与选择的键盘快捷键。</summary>
public sealed class ShortcutRowViewModel : BindingRowViewModel
{
    internal ShortcutRowViewModel(EditShortcutDefinition definition, string gesture,
        Action<BindingRowViewModel> change, Action<BindingRowViewModel> clear)
        : base(gesture, change, clear) => Definition = definition;

    /// <summary>动作定义。</summary>
    public EditShortcutDefinition Definition { get; }

    /// <summary>动作标识。</summary>
    public string ActionId => Definition.Id;

    /// <inheritdoc />
    public override string DisplayName => ActionId switch
    {
        EditShortcutCatalog.TranslateLeft => Loc.Get("Shortcut.MoveLeft"),
        EditShortcutCatalog.TranslateRight => Loc.Get("Shortcut.MoveRight"),
        EditShortcutCatalog.TranslateUp => Loc.Get("Shortcut.MoveUp"),
        EditShortcutCatalog.TranslateDown => Loc.Get("Shortcut.MoveDown"),
        EditShortcutCatalog.SplitTool => Loc.Get("Shortcut.ToolSplit"),
        EditShortcutCatalog.EndpointTool => Loc.Get("Shortcut.ToolEditEndpoints"),
        EditShortcutCatalog.SelectTool => Loc.Get("Shortcut.ToolSelect"),
        EditShortcutCatalog.QuickSplit => Loc.Get("Shortcut.SplitByBeat"),
        EditShortcutCatalog.FilterTap => Loc.Get("Shortcut.FilterTap"),
        EditShortcutCatalog.FilterHold => Loc.Get("Shortcut.FilterHold"),
        EditShortcutCatalog.FilterArc => Loc.Get("Shortcut.FilterArc"),
        EditShortcutCatalog.SelectAll => Loc.Get("Selection.SelectAll"),
        EditShortcutCatalog.SelectSameTypes => Loc.Get("Selection.SelectSameTypes"),
        _ => ActionId
    };
}

/// <summary>快捷键设置对话框。只有按下确定才将草稿提交给应用。</summary>
public sealed class ShortcutSettingsViewModel : ObservableObject
{
    private readonly Func<ShortcutPreferences, string?> _commit;
    private BindingRowViewModel? _recording;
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

        var navigation = NavigationShortcutCatalog.Normalize(current.Navigation);
        foreach (var definition in NavigationShortcutCatalog.All)
            NavigationRows.Add(new NavigationShortcutRowViewModel(definition, navigation[definition.Id], BeginCapture, Clear));

        ResetDefaultsCommand = new RelayCommand(ResetDefaults);
        OkCommand = new RelayCommand(Ok, () => CanSave);
        CancelCommand = new RelayCommand(() =>
        {
            CancelCapture();
            CloseRequested?.Invoke(this, EventArgs.Empty);
        });
        ValidateNavigation();
    }

    /// <summary>请求关闭对话框。</summary>
    public event EventHandler? CloseRequested;

    /// <summary>所有快捷键行。</summary>
    public ObservableCollection<ShortcutRowViewModel> Rows { get; }
    /// <summary>导航鼠标与滚轮绑定。</summary>
    public ObservableCollection<NavigationShortcutRowViewModel> NavigationRows { get; } = new();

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
            Clear(_recording);
            return true;
        }

        // 只按修饰键时继续等待，不提示错误。
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift
            or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin)
        {
            return true;
        }

        if (_recording is NavigationShortcutRowViewModel mouse)
        {
            ErrorMessage = mouse.Prompt;
            return true;
        }

        string? text = ShortcutGestureHelper.Format(key, modifiers);
        if (!ShortcutGestureHelper.TryParse(text, out var gesture) || gesture == null || text == null)
        {
            ErrorMessage = Loc.Get("Shortcut.UseALetterOrCombineCtrl");
            return true;
        }

        if (IsReserved(gesture))
        {
            ErrorMessage = Loc.Get("Shortcut.ReservedBySystem");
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
                ErrorMessage = Loc.Format("Shortcut.ThisShortcutIsAssignedTo", row.DisplayName);
                return true;
            }
        }

        _recording.SetGesture(text);
        CancelCapture();
        return true;
    }

    internal bool HandleNavigation(NavigationShortcutRowViewModel row, NavigationInput input, KeyModifiers modifiers)
    {
        if (_recording != row) return false;
        if (input == NavigationInput.None || (input == NavigationInput.Wheel) != row.UsesWheel)
        {
            ErrorMessage = row.UsesWheel ? Loc.Get("Shortcut.ScrollInTheHighlightedArea") : Loc.Get("Shortcut.ClickTheLeftMiddleOrRight");
            return true;
        }
        if (!ShortcutGestureHelper.TryNavigationModifiers(modifiers, out var keys))
        {
            ErrorMessage = Loc.Get("Shortcut.ModifierHint");
            return true;
        }

        var candidate = new NavigationGesture(input, keys).ToString();
        var proposed = NavigationBindings();
        proposed[row.Definition.Id] = candidate;
        if (NavigationShortcutCatalog.FindConflict(proposed) is { } conflict)
        {
            // 冲突时继续等待输入，Esc 可无损退出。
            ErrorMessage = DescribeConflict(conflict);
            return true;
        }
        row.SetGesture(candidate);
        CancelCapture();
        return true;
    }

    private void BeginCapture(BindingRowViewModel row)
    {
        bool cancel = _recording == row;
        CancelCapture();
        if (cancel) return;
        _recording = row;
        row.SetCapturing(true);
        CanSave = false;
        OnPropertyChanged(nameof(IsCapturing));
        ErrorMessage = "";
    }

    private void Clear(BindingRowViewModel row)
    {
        row.SetGesture("");
        CancelCapture();
    }

    internal void CancelCapture()
    {
        if (_recording != null)
        {
            _recording.SetCapturing(false);
            _recording = null;
            OnPropertyChanged(nameof(IsCapturing));
        }
        ValidateNavigation();
    }

    private void ResetDefaults()
    {
        CancelCapture();
        foreach (ShortcutRowViewModel row in Rows)
        {
            row.SetGesture(EditShortcutCatalog.DefaultGesture(row.ActionId));
        }
        foreach (var row in NavigationRows) row.SetGesture(row.Definition.DefaultGesture);
        ValidateNavigation();
    }

    private void Ok()
    {
        if (IsCapturing || !ValidateNavigation()) return;

        var shortcuts = new ShortcutPreferences();
        foreach (ShortcutRowViewModel row in Rows)
        {
            shortcuts.Edit[row.ActionId] = row.Gesture;
        }
        shortcuts.Navigation = NavigationBindings();

        string? error = _commit(shortcuts);
        if (error != null)
        {
            ErrorMessage = error;
            return;
        }

        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private Dictionary<string, string> NavigationBindings()
        => NavigationRows.ToDictionary(row => row.Definition.Id, row => row.Gesture, StringComparer.Ordinal);

    private bool ValidateNavigation()
    {
        var conflict = NavigationShortcutCatalog.FindConflict(NavigationBindings());
        ErrorMessage = conflict == null ? "" : DescribeConflict(conflict);
        CanSave = conflict == null;
        return CanSave;
    }

    internal static string DescribeConflict(NavigationShortcutConflict conflict)
        => Loc.Format("Shortcut.AndUseTheSameOverviewShortcut", NavigationShortcutRowViewModel.NameOf(conflict.First), NavigationShortcutRowViewModel.NameOf(conflict.Second));

    private static bool IsReserved(KeyGesture gesture)
    {
        foreach (KeyGesture reserved in ShortcutGestureHelper.ReservedGestures)
        {
            if (reserved.Key == gesture.Key && reserved.KeyModifiers == gesture.KeyModifiers) return true;
        }

        return false;
    }
}
