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

    /// <summary>鼠标切分工具。</summary>
    public const string SplitTool = "splitTool";

    /// <summary>Arc 端点编辑工具。</summary>
    public const string EndpointTool = "endpointTool";

    /// <summary>普通选择工具。</summary>
    public const string SelectTool = "selectTool";

    /// <summary>切换 Tap 筛选。</summary>
    public const string FilterTap = "filterTap";

    /// <summary>切换 Hold 筛选。</summary>
    public const string FilterHold = "filterHold";

    /// <summary>切换 Arc 筛选。</summary>
    public const string FilterArc = "filterArc";

    /// <summary>全选。</summary>
    public const string SelectAll = "selectAll";

    /// <summary>选中全谱同类型物件。</summary>
    public const string SelectSameTypes = "selectSameTypes";

    /// <summary>全部可配置快捷键，顺序即界面顺序。</summary>
    public static IReadOnlyList<EditShortcutDefinition> All { get; } = new[]
    {
        new EditShortcutDefinition(TranslateLeft, "平移：左", "Ctrl+Left"),
        new EditShortcutDefinition(TranslateRight, "平移：右", "Ctrl+Right"),
        new EditShortcutDefinition(TranslateUp, "平移：上", "Ctrl+Up"),
        new EditShortcutDefinition(TranslateDown, "平移：下", "Ctrl+Down"),
        new EditShortcutDefinition(SplitTool, "操作方式：切分", "C"),
        new EditShortcutDefinition(EndpointTool, "操作方式：端点编辑", "D"),
        new EditShortcutDefinition(SelectTool, "操作方式：普通选择", "V"),
        new EditShortcutDefinition(QuickSplit, "按节拍细分", "Ctrl+Shift+C"),
        new EditShortcutDefinition(FilterTap, "筛选：Tap", "Ctrl+1"),
        new EditShortcutDefinition(FilterHold, "筛选：Hold", "Ctrl+2"),
        new EditShortcutDefinition(FilterArc, "筛选：Arc", "Ctrl+3"),
        new EditShortcutDefinition(SelectAll, "全选", "Ctrl+A"),
        new EditShortcutDefinition(SelectSameTypes, "选中所有同类型物件", "Ctrl+Shift+A")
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
