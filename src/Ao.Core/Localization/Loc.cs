using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;

namespace Ao.Core.Localization;

/// <summary>内嵌的界面文案。语言选择只切换资源，不修改进程文化或数据格式。</summary>
public static class Loc
{
    /// <summary>跟随操作系统的显示语言。</summary>
    public const string SystemLanguage = "system";
    /// <summary>简体中文。</summary>
    public const string Chinese = "zh-Hans";
    /// <summary>英语。</summary>
    public const string English = "en";

    private const string Prefix = "Ao.Languages.";
    private static readonly FrozenDictionary<string, FrozenDictionary<string, string>> Catalogs =
        typeof(Loc).Assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith(Prefix, StringComparison.Ordinal) && name.EndsWith(".json", StringComparison.Ordinal))
            .ToFrozenDictionary(name => name[Prefix.Length..^5], Load, StringComparer.Ordinal);

    /// <summary>已内嵌的语言标识，简体中文优先，其他按标识排序。</summary>
    public static IReadOnlyList<string> Languages { get; } = Catalogs.Keys
        .OrderBy(id => id != Chinese).ThenBy(id => id, StringComparer.Ordinal).ToArray();

    /// <summary>语言名称始终使用该语言自己的写法。</summary>
    public static string NativeName(string id) => Catalogs[id]["Language.NativeName"];

    private static volatile string _current = Chinese;

    /// <summary>实际显示语言，亦用于同步 A+ 插件的界面。</summary>
    public static string Current => _current;

    /// <summary>将配置规范化为受支持的语言标识。</summary>
    public static string Normalize(string? id) => id != null && Catalogs.ContainsKey(id) ? id : SystemLanguage;

    /// <summary>跟随系统时先匹配区域和父级语言，中文回退到简体中文，其他回退到英语。</summary>
    public static string Resolve(string? id, CultureInfo systemLanguage)
    {
        string preference = Normalize(id);
        if (preference != SystemLanguage) return preference;
        for (var culture = systemLanguage; culture.Name.Length != 0; culture = culture.Parent)
            if (Catalogs.ContainsKey(culture.Name)) return culture.Name;
        return systemLanguage.TwoLetterISOLanguageName == "zh" ? Chinese : English;
    }

    /// <summary>应用设置，返回实际语言是否变化。</summary>
    public static bool Apply(string? id)
    {
        var language = Resolve(id, CultureInfo.CurrentUICulture);
        if (language == _current) return false;
        _current = language;
        return true;
    }

    /// <summary>当前语言的全部文案，用于动态界面资源。</summary>
    public static IReadOnlyDictionary<string, string> Strings => Catalogs[_current];

    /// <summary>查找文案，缺失时回退至简体中文，再回退至键名。</summary>
    public static string Get(string key) => Strings.TryGetValue(key, out var text) ? text : Catalogs[Chinese].GetValueOrDefault(key, key);

    /// <summary>仅用于格式化展示文案，参数可由译文重新排序。</summary>
    public static string Format(string key, params object?[] arguments)
        => string.Format(CultureInfo.CurrentCulture, Get(key), arguments);

    private static FrozenDictionary<string, string> Load(string resourceName)
    {
        using var stream = typeof(Loc).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Missing embedded language: {resourceName}");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!.ToFrozenDictionary(StringComparer.Ordinal);
    }
}
