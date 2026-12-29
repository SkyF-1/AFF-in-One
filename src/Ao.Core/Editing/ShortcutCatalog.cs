namespace Ao.Core.Editing;

/// <summary>一个可配置的编辑快捷键。</summary>
/// <param name="Id">稳定标识，用于首选项与桥接配置。</param>
/// <param name="DefaultGesture">默认快捷键文本，例如 <c>Ctrl+Left</c>。</param>
public sealed record EditShortcutDefinition(string Id, string DefaultGesture);

/// <summary>编辑操作快捷键的顺序和默认组合。</summary>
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
        new EditShortcutDefinition(TranslateLeft, "Ctrl+Left"),
        new EditShortcutDefinition(TranslateRight, "Ctrl+Right"),
        new EditShortcutDefinition(TranslateUp, "Ctrl+Up"),
        new EditShortcutDefinition(TranslateDown, "Ctrl+Down"),
        new EditShortcutDefinition(SplitTool, "C"),
        new EditShortcutDefinition(EndpointTool, "D"),
        new EditShortcutDefinition(SelectTool, "V"),
        new EditShortcutDefinition(QuickSplit, "Ctrl+Shift+C"),
        new EditShortcutDefinition(FilterTap, "Ctrl+1"),
        new EditShortcutDefinition(FilterHold, "Ctrl+2"),
        new EditShortcutDefinition(FilterArc, "Ctrl+3"),
        new EditShortcutDefinition(SelectAll, "Ctrl+A"),
        new EditShortcutDefinition(SelectSameTypes, "Ctrl+Shift+A")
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
