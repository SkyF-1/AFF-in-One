namespace Ao.Core.Preferences;

/// <summary>配置与工作区状态的存放位置。</summary>
/// <remarks>
/// 默认放在 <c>%APPDATA%\AFF in One</c>；如果程序目录存在 <c>portable.marker</c>
/// 或启动参数带 <c>--portable</c>，则改为程序目录下的 <c>config</c>。
/// </remarks>
public static class SettingsPaths
{
    private const string PortableMarker = "portable.marker";
    private const string PortableArgument = "--portable";

    /// <summary>是否使用便携模式。</summary>
    public static bool IsPortable { get; } = DetectPortable();

    /// <summary>配置目录。</summary>
    public static string ConfigDirectory { get; } = ResolveConfigDirectory();

    /// <summary>首选项文件。</summary>
    public static string PreferencesFile => Path.Combine(ConfigDirectory, "preferences.json");

    /// <summary>工作区状态文件。</summary>
    public static string WorkspaceFile => Path.Combine(ConfigDirectory, "workspace.json");

    /// <summary>最近打开过的谱面列表。</summary>
    public static string RecentChartsFile => Path.Combine(ConfigDirectory, "recent-charts.json");

    private static bool DetectPortable()
    {
        string marker = Path.Combine(AppContext.BaseDirectory, PortableMarker);
        if (File.Exists(marker)) return true;

        return Environment.GetCommandLineArgs()
            .Any(argument => string.Equals(argument, PortableArgument, StringComparison.OrdinalIgnoreCase));
    }

    private static string ResolveConfigDirectory()
    {
        // 测试或高级用户可以显式指定配置目录。
        string? overrideDirectory = Environment.GetEnvironmentVariable("AO_CONFIG_DIR");
        if (!string.IsNullOrWhiteSpace(overrideDirectory)) return Path.GetFullPath(overrideDirectory);

        if (IsPortable) return Path.Combine(AppContext.BaseDirectory, "config");

        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrWhiteSpace(appData)) return Path.Combine(AppContext.BaseDirectory, "config");

        return Path.Combine(appData, "AFF in One");
    }
}
