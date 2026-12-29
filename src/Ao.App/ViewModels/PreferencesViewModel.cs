using System.Globalization;
using Ao.Core.Preferences;
using Ao.Core.Skins;

namespace Ao.App.ViewModels;

/// <summary>由语言包提供的选项。只有“跟随系统”随当前语言变化。</summary>
public sealed class LanguageOptionViewModel(string id) : ObservableObject
{
    /// <summary>配置使用的稳定标识。</summary>
    public string Id => id;
    /// <summary>显示名称。</summary>
    public string Label => id == Loc.SystemLanguage ? Loc.Get("Common.System") : Loc.NativeName(id);
}

/// <summary>
/// 首选项对话框：编辑一份副本，点“确定/应用”后才提交。
/// </summary>
/// <remarks>
/// 主题和皮肤选择即时预览，取消或关闭会恢复到上次提交的外观。
/// 皮肤文件的安装、更新和移除独立于首选项的提交。
/// </remarks>
public sealed partial class PreferencesViewModel : ObservableObject
{
    private readonly Func<AoPreferences, string?> _commit;
    private readonly Action<ThemePreference> _previewTheme;
    private readonly ShortcutPreferences _shortcuts;

    private LanguageOptionViewModel _selectedLanguage;
    private int _themeIndex;
    private string _host;
    private string _portText;
    private bool _autoConnect;
    private bool _launchArcade;
    private bool _openLastChart;
    private string _arcadePlusPath;
    private string _timeoutText;
    private string _translateXText;
    private string _translateYText;
    private string _translateStepText;
    private string _scaleFactorText;
    private string _scaleCenterText;
    private string _splitIntervalText;
    private string _splitPartsText;
    private string _maxLinesText;
    private bool _pasteNative = true;
    private bool _pasteClipboard;
    private string _errorMessage = "";
    private bool _canSave = true;
    private ThemePreference _baselineTheme;

    /// <summary>创建对话框视图模型。</summary>
    /// <param name="current">当前生效的首选项。</param>
    /// <param name="commit">提交首选项；返回 <c>null</c> 表示成功，否则为错误说明。</param>
    /// <param name="previewTheme">即时预览主题。</param>
    /// <param name="previewSkin">即时预览界面皮肤，空标识表示默认外观。</param>
    /// <param name="skinCatalog">可选的皮肤包目录。</param>
    /// <param name="forgetSkin">移除当前使用的最后一个副本时，清除已保存的皮肤标识。</param>
    public PreferencesViewModel(
        AoPreferences current,
        Func<AoPreferences, string?> commit,
        Action<ThemePreference> previewTheme,
        Action<string>? previewSkin = null,
        SkinCatalog? skinCatalog = null,
        Func<string, string?>? forgetSkin = null)
    {
        _commit = commit;
        _previewTheme = previewTheme;
        _previewSkin = previewSkin;
        _forgetSkin = forgetSkin;
        _skinCatalog = skinCatalog ?? new SkinCatalog();
        _shortcuts = new ShortcutPreferences
        {
            Edit = new Dictionary<string, string>(current.Shortcuts.Edit, StringComparer.Ordinal),
            Navigation = new Dictionary<string, string>(current.Shortcuts.Navigation, StringComparer.Ordinal)
        };
        _selectedLanguage = LanguageOptions.Single(option => option.Id == Loc.Normalize(current.Appearance.Language));

        _baselineTheme = current.Appearance.Theme;
        _themeIndex = (int)current.Appearance.Theme;
        _host = current.Connection.Host;
        _portText = current.Connection.Port.ToString(CultureInfo.InvariantCulture);
        _autoConnect = current.Connection.AutoConnect;
        _launchArcade = current.Connection.LaunchArcadeOnStartup;
        _openLastChart = current.Connection.OpenLastChartOnStartup && _launchArcade;
        _arcadePlusPath = current.Connection.ArcadePlusPath;
        _timeoutText = current.Connection.TimeoutMs.ToString(CultureInfo.InvariantCulture);
        _translateXText = FormatNumber(current.Editing.TranslateX);
        _translateYText = FormatNumber(current.Editing.TranslateY);
        _translateStepText = FormatNumber(current.Editing.TranslateStep);
        _scaleFactorText = FormatNumber(current.Editing.ScaleFactor);
        _scaleCenterText = FormatNumber(current.Editing.ScaleCenterMs);
        _splitIntervalText = FormatNumber(current.Editing.SplitIntervalMs);
        _splitPartsText = FormatNumber(current.Editing.SplitParts);
        _maxLinesText = current.Logs.MaxLines.ToString(CultureInfo.InvariantCulture);
        _pasteNative = current.Clipboard.PasteMode != PastePreference.Clipboard;
        _pasteClipboard = !_pasteNative;

        OkCommand = new RelayCommand(Ok, () => CanSave);
        ApplyCommand = new RelayCommand(Apply, () => CanSave);
        CancelCommand = new RelayCommand(Cancel);
        ResetDefaultsCommand = new RelayCommand(ResetDefaults);
        LoadSkinOptions(current.Appearance.Skin, preview: false);
        _baselineSkin = SkinId;
    }

    /// <summary>请求关闭对话框。</summary>
    public event EventHandler? CloseRequested;

    /// <summary>主题选项的显示文本。</summary>
    public IReadOnlyList<string> ThemeOptions => new[] { Loc.Get("Common.System"), Loc.Get("Preferences.Light"), Loc.Get("Preferences.Dark") };

    /// <summary>跟随系统和所有内嵌语言包。</summary>
    public IReadOnlyList<LanguageOptionViewModel> LanguageOptions { get; } =
        Loc.Languages.Prepend(Loc.SystemLanguage).Select(id => new LanguageOptionViewModel(id)).ToArray();

    /// <summary>待提交的语言，取消不会影响当前界面。</summary>
    public LanguageOptionViewModel SelectedLanguage
    {
        get => _selectedLanguage;
        set { if (value != null) Set(ref _selectedLanguage, value); }
    }

    /// <summary>主题选项索引：0 跟随系统、1 浅色、2 深色。</summary>
    public int ThemeIndex
    {
        get => _themeIndex;
        set
        {
            if (!Set(ref _themeIndex, value)) return;
            if (value is >= 0 and <= 2) _previewTheme((ThemePreference)value);
            Validate();
        }
    }

    /// <summary>桥接地址。</summary>
    public string Host
    {
        get => _host;
        set { if (Set(ref _host, value)) Validate(); }
    }

    /// <summary>桥接端口。</summary>
    public string PortText
    {
        get => _portText;
        set { if (Set(ref _portText, value)) Validate(); }
    }

    /// <summary>启动后自动连接。</summary>
    public bool AutoConnect
    {
        get => _autoConnect;
        set { if (Set(ref _autoConnect, value)) Validate(); }
    }

    /// <summary>是否可以在界面上修改“自动连接”。勾选启动 Arcade-plus 时强制开启。</summary>
    public bool IsAutoConnectEditable => !_launchArcade;

    /// <summary>启动 AO 时是否启动 Arcade-plus；勾选后必然自动连接。</summary>
    public bool LaunchArcadeOnStartup
    {
        get => _launchArcade;
        set
        {
            if (!Set(ref _launchArcade, value)) return;

            OnPropertyChanged(nameof(IsAutoConnectEditable));
            OnPropertyChanged(nameof(IsOpenLastChartEditable));
            if (value && !_autoConnect)
            {
                _autoConnect = true;
                OnPropertyChanged(nameof(AutoConnect));
            }

            if (!value && _openLastChart)
            {
                _openLastChart = false;
                OnPropertyChanged(nameof(OpenLastChartOnStartup));
            }

            Validate();
        }
    }

    /// <summary>是否可以在界面上修改“打开上次编辑的谱面”。</summary>
    public bool IsOpenLastChartEditable => _launchArcade;

    /// <summary>启动 AO 并连接后是否打开最近使用的谱面。</summary>
    public bool OpenLastChartOnStartup
    {
        get => _openLastChart;
        set
        {
            // 界面已禁用；这里再兜底，避免手改或绑定顺序造成非法组合。
            bool normalized = value && _launchArcade;
            if (Set(ref _openLastChart, normalized)) Validate();
        }
    }

    /// <summary>Arcade-plus 可执行文件路径。</summary>
    public string ArcadePlusPath
    {
        get => _arcadePlusPath;
        set { if (Set(ref _arcadePlusPath, value)) Validate(); }
    }

    /// <summary>连接超时（毫秒）。</summary>
    public string TimeoutText
    {
        get => _timeoutText;
        set { if (Set(ref _timeoutText, value)) Validate(); }
    }

    /// <summary>平移默认 X 偏移量。</summary>
    public string TranslateXText
    {
        get => _translateXText;
        set { if (Set(ref _translateXText, value)) Validate(); }
    }

    /// <summary>平移默认 Y 偏移量。</summary>
    public string TranslateYText
    {
        get => _translateYText;
        set { if (Set(ref _translateYText, value)) Validate(); }
    }

    /// <summary>方向键平移步长。</summary>
    public string TranslateStepText
    {
        get => _translateStepText;
        set { if (Set(ref _translateStepText, value)) Validate(); }
    }

    /// <summary>缩放默认倍率。</summary>
    public string ScaleFactorText
    {
        get => _scaleFactorText;
        set { if (Set(ref _scaleFactorText, value)) Validate(); }
    }

    /// <summary>缩放默认中心（毫秒）。</summary>
    public string ScaleCenterText
    {
        get => _scaleCenterText;
        set { if (Set(ref _scaleCenterText, value)) Validate(); }
    }

    /// <summary>按时间切分的默认间隔（毫秒）。</summary>
    public string SplitIntervalText
    {
        get => _splitIntervalText;
        set { if (Set(ref _splitIntervalText, value)) Validate(); }
    }

    /// <summary>按份数切分的默认份数。</summary>
    public string SplitPartsText
    {
        get => _splitPartsText;
        set { if (Set(ref _splitPartsText, value)) Validate(); }
    }

    /// <summary>日志最大行数。</summary>
    public string MaxLinesText
    {
        get => _maxLinesText;
        set { if (Set(ref _maxLinesText, value)) Validate(); }
    }

    /// <summary>粘贴偏好：使用 A+ 原版交互复制。</summary>
    public bool PasteNative
    {
        get => _pasteNative;
        set
        {
            if (!value || _pasteNative) return;
            _pasteNative = true;
            _pasteClipboard = false;
            OnPropertyChanged(nameof(PasteNative));
            OnPropertyChanged(nameof(PasteClipboard));
        }
    }

    /// <summary>粘贴偏好：使用 AO 剪贴板。</summary>
    public bool PasteClipboard
    {
        get => _pasteClipboard;
        set
        {
            if (!value || _pasteClipboard) return;
            _pasteClipboard = true;
            _pasteNative = false;
            OnPropertyChanged(nameof(PasteClipboard));
            OnPropertyChanged(nameof(PasteNative));
        }
    }

    /// <summary>当前输入是否有效。</summary>
    public bool CanSave
    {
        get => _canSave;
        private set
        {
            if (!Set(ref _canSave, value)) return;
            OkCommand.RaiseCanExecuteChanged();
            ApplyCommand.RaiseCanExecuteChanged();
        }
    }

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

    /// <summary>确定。</summary>
    public RelayCommand OkCommand { get; }

    /// <summary>应用但不关闭。</summary>
    public RelayCommand ApplyCommand { get; }

    /// <summary>取消。</summary>
    public RelayCommand CancelCommand { get; }

    /// <summary>把所有字段恢复为默认值（仍需点确定才会保存）。</summary>
    public RelayCommand ResetDefaultsCommand { get; }

    /// <summary>窗口正在关闭时调用，还原未提交的外观预览。</summary>
    public void OnWindowClosing() => RevertPreview();

    private void Ok()
    {
        if (TryApply()) CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private void Apply() => TryApply();

    private void Cancel()
    {
        RevertPreview();
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private void RevertPreview()
    {
        _previewTheme(_baselineTheme);
        _previewSkin?.Invoke(_baselineSkin);
    }

    private bool TryApply()
    {
        if (HasSkinConfirmation) return false;
        if (!TryBuild(out AoPreferences preferences, out string? error))
        {
            ErrorMessage = error ?? Loc.Get("Preferences.InvalidInput");
            return false;
        }

        string previousLanguage = Loc.Current;
        string? commitError = _commit(preferences);
        if (commitError != null)
        {
            ErrorMessage = commitError;
            return false;
        }

        if (previousLanguage != Loc.Current)
        {
            LanguageOptions[0].NotifyLanguage(nameof(LanguageOptionViewModel.Label));
            OnPropertyChanged(nameof(ThemeOptions));
            ThemeIndex = (int)preferences.Appearance.Theme;
            SkinOptions[0].NotifyLanguage(nameof(SkinOptionViewModel.Label));
            OnPropertyChanged(nameof(SkinDetails));
        }
        _baselineTheme = preferences.Appearance.Theme;
        _baselineSkin = preferences.Appearance.Skin;
        ErrorMessage = "";
        return true;
    }

    private void ResetDefaults()
    {
        AoPreferences defaults = AoPreferences.CreateDefault();
        CancelSkinAction();
        SkinIndex = 0;
        SelectedLanguage = LanguageOptions[0];
        _themeIndex = (int)defaults.Appearance.Theme;
        _host = defaults.Connection.Host;
        _portText = defaults.Connection.Port.ToString(CultureInfo.InvariantCulture);
        _autoConnect = defaults.Connection.AutoConnect;
        _launchArcade = defaults.Connection.LaunchArcadeOnStartup;
        _openLastChart = defaults.Connection.OpenLastChartOnStartup;
        _arcadePlusPath = defaults.Connection.ArcadePlusPath;
        _timeoutText = defaults.Connection.TimeoutMs.ToString(CultureInfo.InvariantCulture);
        _translateXText = FormatNumber(defaults.Editing.TranslateX);
        _translateYText = FormatNumber(defaults.Editing.TranslateY);
        _translateStepText = FormatNumber(defaults.Editing.TranslateStep);
        _scaleFactorText = FormatNumber(defaults.Editing.ScaleFactor);
        _scaleCenterText = FormatNumber(defaults.Editing.ScaleCenterMs);
        _splitIntervalText = FormatNumber(defaults.Editing.SplitIntervalMs);
        _splitPartsText = FormatNumber(defaults.Editing.SplitParts);
        _maxLinesText = defaults.Logs.MaxLines.ToString(CultureInfo.InvariantCulture);
        _pasteNative = defaults.Clipboard.PasteMode != PastePreference.Clipboard;
        _pasteClipboard = !_pasteNative;

        OnPropertyChanged(nameof(ThemeIndex));
        OnPropertyChanged(nameof(Host));
        OnPropertyChanged(nameof(PortText));
        OnPropertyChanged(nameof(AutoConnect));
        OnPropertyChanged(nameof(LaunchArcadeOnStartup));
        OnPropertyChanged(nameof(IsAutoConnectEditable));
        OnPropertyChanged(nameof(OpenLastChartOnStartup));
        OnPropertyChanged(nameof(IsOpenLastChartEditable));
        OnPropertyChanged(nameof(ArcadePlusPath));
        OnPropertyChanged(nameof(TimeoutText));
        OnPropertyChanged(nameof(TranslateXText));
        OnPropertyChanged(nameof(TranslateYText));
        OnPropertyChanged(nameof(TranslateStepText));
        OnPropertyChanged(nameof(ScaleFactorText));
        OnPropertyChanged(nameof(ScaleCenterText));
        OnPropertyChanged(nameof(SplitIntervalText));
        OnPropertyChanged(nameof(SplitPartsText));
        OnPropertyChanged(nameof(MaxLinesText));
        OnPropertyChanged(nameof(PasteNative));
        OnPropertyChanged(nameof(PasteClipboard));

        _previewTheme(defaults.Appearance.Theme);
        Validate();
    }

    private void Validate()
    {
        bool valid = TryBuild(out _, out string? error);
        CanSave = valid && !HasSkinConfirmation;
        ErrorMessage = valid ? "" : error ?? Loc.Get("Preferences.InvalidInput");
    }

    private bool TryBuild(out AoPreferences preferences, out string? error)
    {
        preferences = AoPreferences.CreateDefault();
        error = null;

        if (string.IsNullOrWhiteSpace(Host))
        {
            error = Loc.Get("Preferences.EnterAHostAddress");
            return false;
        }

        if (!TryParseInt(PortText, 1, 65535, out int port))
        {
            error = Loc.Get("Preferences.PortMustBeAnIntegerFrom");
            return false;
        }

        if (!TryParseInt(TimeoutText, 100, 30000, out int timeout))
        {
            error = Loc.Get("Preferences.TimeoutMustBeAnIntegerFrom");
            return false;
        }

        if (LaunchArcadeOnStartup && !IsArcadePathValid(ArcadePlusPath))
        {
            error = Loc.Get("Preferences.ToStartArcadePlusAutomaticallySelect");
            return false;
        }

        if (!TryParseDouble(TranslateXText, -10, 10, out double translateX))
        {
            error = Loc.Get("Preferences.XOffsetMustBeBetween10");
            return false;
        }

        if (!TryParseDouble(TranslateYText, -10, 10, out double translateY))
        {
            error = Loc.Get("Preferences.YOffsetMustBeBetween10");
            return false;
        }

        if (!TryParseDouble(TranslateStepText, 0.01, 10, out double translateStep))
        {
            error = Loc.Get("Preferences.MoveStepMustBeBetween0");
            return false;
        }

        if (!TryParseDouble(ScaleFactorText, 0.01, 10, out double scaleFactor))
        {
            error = Loc.Get("Preferences.ScaleFactorMustBeBetween0");
            return false;
        }

        if (!TryParseDouble(ScaleCenterText, -1, 10_000_000, out double scaleCenter))
        {
            error = Loc.Get("Preferences.ScaleCenterMustBeBetween1");
            return false;
        }

        if (!TryParseDouble(SplitIntervalText, 1, 600_000, out double splitInterval))
        {
            error = Loc.Get("Preferences.SplitIntervalMustBeBetween1");
            return false;
        }

        if (!TryParseDouble(SplitPartsText, 2, 1000, out double splitParts))
        {
            error = Loc.Get("Preferences.TheNumberOfPartsMustBe");
            return false;
        }

        if (!TryParseInt(MaxLinesText, 100, 10000, out int maxLines))
        {
            error = Loc.Get("Preferences.LogLinesMustBeAnInteger");
            return false;
        }

        preferences.Appearance.Language = SelectedLanguage.Id;
        preferences.Appearance.Theme = ThemeIndex is >= 0 and <= 2
            ? (ThemePreference)ThemeIndex
            : ThemePreference.System;
        preferences.Appearance.Skin = SkinId;
        preferences.Connection.Host = Host.Trim();
        preferences.Connection.Port = port;
        preferences.Connection.AutoConnect = AutoConnect || LaunchArcadeOnStartup;
        preferences.Connection.TimeoutMs = timeout;
        preferences.Connection.LaunchArcadeOnStartup = LaunchArcadeOnStartup;
        preferences.Connection.OpenLastChartOnStartup = LaunchArcadeOnStartup && OpenLastChartOnStartup;
        preferences.Connection.ArcadePlusPath = ArcadePlusPath.Trim();
        preferences.Editing.TranslateX = translateX;
        preferences.Editing.TranslateY = translateY;
        preferences.Editing.TranslateStep = translateStep;
        preferences.Editing.ScaleFactor = scaleFactor;
        preferences.Editing.ScaleCenterMs = scaleCenter;
        preferences.Editing.SplitIntervalMs = splitInterval;
        preferences.Editing.SplitParts = splitParts;
        preferences.Clipboard.PasteMode = PasteClipboard
            ? PastePreference.Clipboard
            : PastePreference.Native;
        preferences.Shortcuts = new ShortcutPreferences
        {
            Edit = new Dictionary<string, string>(_shortcuts.Edit, StringComparer.Ordinal),
            Navigation = new Dictionary<string, string>(_shortcuts.Navigation, StringComparer.Ordinal)
        };
        preferences.Logs.MaxLines = maxLines;
        preferences.Normalize();
        return true;
    }

    private static bool IsArcadePathValid(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;

        string trimmed = path.Trim();
        return string.Equals(Path.GetExtension(trimmed), ".exe", StringComparison.OrdinalIgnoreCase)
               && File.Exists(trimmed);
    }

    private static bool TryParseInt(string? text, int minimum, int maximum, out int value)
        => int.TryParse(text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value)
           && value >= minimum
           && value <= maximum;

    private static bool TryParseDouble(string? text, double minimum, double maximum, out double value)
        => (double.TryParse(text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            || double.TryParse(text?.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out value))
           && value >= minimum
           && value <= maximum;

    private static string FormatNumber(double value)
        => value.ToString("0.####", CultureInfo.InvariantCulture);
}
