using Ao.Bridge;
using Ao.Core.Editing;
using Ao.Core.Navigation;
using Ao.Core.Skins;

namespace Ao.Core.Preferences;

/// <summary>
/// 用户首选项：跨工程、跨会话生效的显式设置。
/// </summary>
/// <remarks>
/// <para>
/// 这里只放用户主动修改的“偏好”。面板布局、窗口位置、上次使用的参数属于
/// 工作区状态，保存在 <c>workspace.json</c>，不要混进来。
/// </para>
/// <para>
/// 反序列化完成后必须调用 <see cref="Normalize"/>：配置文件可能被手改，
/// 缺字段、<c>null</c> 与越界值都要在这里兜底。
/// </para>
/// </remarks>
public sealed class AoPreferences
{
    /// <summary>当前配置结构版本。</summary>
    public const int CurrentSchemaVersion = 1;

    /// <summary>配置结构版本，用于后续迁移。</summary>
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    /// <summary>外观。</summary>
    public AppearancePreferences Appearance { get; set; } = new();

    /// <summary>连接。</summary>
    public ConnectionPreferences Connection { get; set; } = new();

    /// <summary>编辑操作的默认参数。</summary>
    public EditDefaultsPreferences Editing { get; set; } = new();

    /// <summary>剪贴板行为。</summary>
    public ClipboardPreferences Clipboard { get; set; } = new();

    /// <summary>可配置的编辑操作快捷键。</summary>
    public ShortcutPreferences Shortcuts { get; set; } = new();

    /// <summary>日志。</summary>
    public LogPreferences Logs { get; set; } = new();

    /// <summary>创建一份全部为默认值的偏好。</summary>
    /// <returns>新的偏好对象。</returns>
    public static AoPreferences CreateDefault() => new();

    /// <summary>复制一份独立的偏好，避免对话框直接修改正在使用的实例。</summary>
    /// <returns>副本。</returns>
    public AoPreferences Clone() => new()
    {
        SchemaVersion = SchemaVersion,
        Appearance = new AppearancePreferences { Theme = Appearance.Theme, Language = Appearance.Language, Skin = Appearance.Skin },
        Connection = new ConnectionPreferences
        {
            Host = Connection.Host,
            Port = Connection.Port,
            AutoConnect = Connection.AutoConnect,
            TimeoutMs = Connection.TimeoutMs,
            LaunchArcadeOnStartup = Connection.LaunchArcadeOnStartup,
            OpenLastChartOnStartup = Connection.OpenLastChartOnStartup,
            ArcadePlusPath = Connection.ArcadePlusPath
        },
        Editing = new EditDefaultsPreferences
        {
            TranslateX = Editing.TranslateX,
            TranslateY = Editing.TranslateY,
            TranslateStep = Editing.TranslateStep,
            ScaleFactor = Editing.ScaleFactor,
            ScaleCenterMs = Editing.ScaleCenterMs,
            SplitIntervalMs = Editing.SplitIntervalMs,
            SplitParts = Editing.SplitParts
        },
        Clipboard = new ClipboardPreferences { PasteMode = Clipboard.PasteMode },
        Shortcuts = new ShortcutPreferences
        {
            Edit = new Dictionary<string, string>(Shortcuts.Edit, StringComparer.Ordinal),
            Navigation = new Dictionary<string, string>(Shortcuts.Navigation, StringComparer.Ordinal)
        },
        Logs = new LogPreferences { MaxLines = Logs.MaxLines }
    };

    /// <summary>补齐缺失字段并把值限制到合法范围。</summary>
    public void Normalize()
    {
        SchemaVersion = CurrentSchemaVersion;

        Appearance ??= new AppearancePreferences();
        Connection ??= new ConnectionPreferences();
        Editing ??= new EditDefaultsPreferences();
        Clipboard ??= new ClipboardPreferences();
        Shortcuts ??= new ShortcutPreferences();
        Logs ??= new LogPreferences();

        Appearance.Language = Loc.Normalize(Appearance.Language);
        if (!Enum.IsDefined(Appearance.Theme)) Appearance.Theme = ThemePreference.System;
        if (!SkinCatalog.IsValidId(Appearance.Skin)) Appearance.Skin = "";
        if (!Enum.IsDefined(Clipboard.PasteMode)) Clipboard.PasteMode = PastePreference.Native;

        Shortcuts.Edit ??= new Dictionary<string, string>(StringComparer.Ordinal);
        Shortcuts.Navigation = NavigationShortcutCatalog.Normalize(Shortcuts.Navigation);
        foreach (EditShortcutDefinition definition in EditShortcutCatalog.All)
        {
            if (!Shortcuts.Edit.TryGetValue(definition.Id, out string? gesture) || gesture == null)
            {
                // 升级时保留已占用新工具默认键的自定义绑定。
                bool taken = definition.Id == EditShortcutCatalog.EndpointTool &&
                    Shortcuts.Edit.Values.Any(key => string.Equals(key?.Trim(), definition.DefaultGesture, StringComparison.OrdinalIgnoreCase));
                Shortcuts.Edit[definition.Id] = taken ? "" : definition.DefaultGesture;
            }
        }

        Connection.Host = string.IsNullOrWhiteSpace(Connection.Host)
            ? "127.0.0.1"
            : Connection.Host.Trim();
        Connection.Port = Math.Clamp(Connection.Port, 1, 65535);
        Connection.TimeoutMs = Math.Clamp(Connection.TimeoutMs, 100, 30000);
        Connection.ArcadePlusPath = (Connection.ArcadePlusPath ?? "").Trim();

        // “打开上次编辑的谱面”依赖 AO 启动 Arcade-plus；否则 A+ 自己打开哪个谱面
        // 无法预期，也不应该被 AO 覆盖。
        if (!Connection.LaunchArcadeOnStartup) Connection.OpenLastChartOnStartup = false;

        Editing.TranslateX = Math.Clamp(Editing.TranslateX, -10, 10);
        Editing.TranslateY = Math.Clamp(Editing.TranslateY, -10, 10);
        Editing.TranslateStep = Math.Clamp(Editing.TranslateStep, 0.01, 10);
        Editing.ScaleFactor = Math.Clamp(Editing.ScaleFactor, 0.01, 10);
        Editing.ScaleCenterMs = Math.Clamp(Editing.ScaleCenterMs, -1, 10_000_000);
        Editing.SplitIntervalMs = Math.Clamp(Editing.SplitIntervalMs, 1, 600_000);
        Editing.SplitParts = Math.Clamp(Editing.SplitParts, 2, 1000);

        Logs.MaxLines = Math.Clamp(Logs.MaxLines, 100, 10000);
    }
}

/// <summary>外观偏好。</summary>
public sealed class AppearancePreferences
{
    /// <summary>主题。</summary>
    public ThemePreference Theme { get; set; } = ThemePreference.System;

    /// <summary>界面语言标识，默认跟随系统。</summary>
    public string Language { get; set; } = Loc.SystemLanguage;

    /// <summary>界面皮肤包的稳定标识。空字符串使用默认外观，不影响谱面导览的 A+ 皮肤。</summary>
    public string Skin { get; set; } = "";
}

/// <summary>连接偏好。AO 通常只连本机唯一的 Arcade-plus，因此不再提供会话级覆盖。</summary>
public sealed class ConnectionPreferences
{
    /// <summary>桥接地址。</summary>
    public string Host { get; set; } = "127.0.0.1";

    /// <summary>桥接端口。</summary>
    public int Port { get; set; } = Wire.DefaultPort;

    /// <summary>启动后是否自动连接。</summary>
    public bool AutoConnect { get; set; }

    /// <summary>连接超时（毫秒）。</summary>
    public int TimeoutMs { get; set; } = 3000;

    /// <summary>启动 AO 时是否启动 Arcade-plus；勾选后必然自动连接。</summary>
    public bool LaunchArcadeOnStartup { get; set; }

    /// <summary>
    /// 启动 AO 并连接后，是否让 Arcade-plus 打开最近使用的谱面。
    /// 只有 <see cref="LaunchArcadeOnStartup"/> 为 <c>true</c> 时才有效。
    /// </summary>
    public bool OpenLastChartOnStartup { get; set; }

    /// <summary>
    /// Arcade-plus 可执行文件路径。
    /// </summary>
    /// <remarks>
    /// 应指向带 BepInEx 补丁的 <c>Arcade-plus.exe</c>。加载时不校验存在性，
    /// 因为路径可能位于暂时不可用的驱动器上；启动时再校验并记录日志。
    /// </remarks>
    public string ArcadePlusPath { get; set; } = "";
}

/// <summary>编辑操作的默认参数。</summary>
public sealed class EditDefaultsPreferences
{
    /// <summary>平移默认 X 偏移量。</summary>
    public double TranslateX { get; set; }

    /// <summary>平移默认 Y 偏移量。</summary>
    public double TranslateY { get; set; }

    /// <summary>方向键平移每次移动的步长。</summary>
    public double TranslateStep { get; set; } = 0.1;

    /// <summary>缩放默认倍率。</summary>
    public double ScaleFactor { get; set; } = 1;

    /// <summary>缩放默认中心（毫秒）；<c>-1</c> 表示使用最早起点。</summary>
    public double ScaleCenterMs { get; set; } = -1;

    /// <summary>按时间切分的默认间隔（毫秒）。</summary>
    public double SplitIntervalMs { get; set; } = 200;

    /// <summary>按份数切分的默认份数。</summary>
    public double SplitParts { get; set; } = 2;
}

/// <summary>日志偏好。</summary>
public sealed class LogPreferences
{
    /// <summary>日志面板保留的最大行数。</summary>
    public int MaxLines { get; set; } = 500;
}

/// <summary>粘贴偏好的两种模式。</summary>
public enum PastePreference
{
    /// <summary>使用 Arcade-plus 原生的交互复制/剪切：出现副本预览，点击时间线落点。</summary>
    Native,

    /// <summary>使用 AO 剪贴板：Ctrl+C/X 记录，Ctrl+V 粘贴到当前时间轴位置。</summary>
    Clipboard
}

/// <summary>剪贴板行为偏好。</summary>
public sealed class ClipboardPreferences
{
    /// <summary>粘贴偏好；默认为 Arcade-plus 原版行为。</summary>
    public PastePreference PasteMode { get; set; } = PastePreference.Native;
}

/// <summary>可配置的编辑操作快捷键。</summary>
/// <remarks>键为 <see cref="EditShortcutCatalog"/> 中的动作标识；空字符串表示禁用。</remarks>
public sealed class ShortcutPreferences
{
    /// <summary>动作标识 → 快捷键文本，例如 <c>Ctrl+Left</c>。</summary>
    public Dictionary<string, string> Edit { get; set; } = new(StringComparer.Ordinal);
    /// <summary>导航操作 → 鼠标或滚轮组合；空字符串表示禁用。</summary>
    public Dictionary<string, string> Navigation { get; set; } = new(StringComparer.Ordinal);
}
