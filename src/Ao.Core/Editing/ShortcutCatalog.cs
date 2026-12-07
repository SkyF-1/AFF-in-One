namespace Ao.Core.Editing;

/// <summary>一个可配置的编辑快捷键。</summary>
/// <param name="Id">稳定标识，用于首选项与桥接配置。</param>
/// <param name="DisplayName">界面显示名称。</param>
/// <param name="DefaultGesture">默认快捷键文本，例如 <c>Ctrl+Left</c>。</param>
public sealed record EditShortcutDefinition(string Id, string DisplayName, string DefaultGesture);

/// <summary>编辑操作快捷键的目录：顺序、默认值与显示名称只在这里维护。</summary>
public static class EditShortcutCatalog
{
    /// <summary>向左平移。</summary>
    public const string TranslateLeft = "translateLeft";

    /// <summary>向右平移。</summary>
    public const string TranslateRight = "translateRight";

    /// <summary>向上平移。</summary>
    public const string TranslateUp = "translateUp";

    /// <summary>向下平移。</summary>
    public const string TranslateDown = "translateDown";

    /// <summary>快速切分。</summary>
    public const string QuickSplit = "quickSplit";

    /// <summary>全部可配置快捷键，顺序即界面顺序。</summary>
    public static IReadOnlyList<EditShortcutDefinition> All { get; } = new[]
    {
        new EditShortcutDefinition(TranslateLeft, "平移：左", "Ctrl+Left"),
        new EditShortcutDefinition(TranslateRight, "平移：右", "Ctrl+Right"),
        new EditShortcutDefinition(TranslateUp, "平移：上", "Ctrl+Up"),
        new EditShortcutDefinition(TranslateDown, "平移：下", "Ctrl+Down"),
        new EditShortcutDefinition(QuickSplit, "快速切分", "Ctrl+Shift+C")
    };

    /// <summary>读取某个动作的默认快捷键。</summary>
    /// <param name="id">动作标识。</param>
    /// <returns>默认快捷键文本；未知动作返回空字符串。</returns>
    public static string DefaultGesture(string id)
    {
        foreach (EditShortcutDefinition definition in All)
        {
            if (definition.Id == id) return definition.DefaultGesture;
        }

        return "";
    }
}
