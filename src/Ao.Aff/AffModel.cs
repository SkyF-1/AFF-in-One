namespace Ao.Aff;

/// <summary>
/// 一个参数值，保留它在原文中的位置和原始写法。
/// </summary>
/// <remarks>
/// 回写时用 <see cref="Span"/> 定位、用 <see cref="Text"/> 判断是否真的需要改，
/// 这样 <c>0.50</c> 不会被无意写成 <c>0.5</c>。
/// </remarks>
public sealed class AffValueToken
{
    /// <summary>该值在完整原文中的区间。</summary>
    public AffSpan Span { get; init; }

    /// <summary>原始字面量，例如 <c>"0.50"</c>、<c>"none"</c>。</summary>
    public string Text { get; init; } = "";

    /// <summary>是否被识别为数字字面量。</summary>
    public bool IsNumber { get; init; }

    /// <summary>返回原始字面量。</summary>
    public override string ToString() => Text;
}

/// <summary>
/// 一个 event：可选关键字 + 参数列表 + 可选子事件（方括号）+ 可选事件块（花括号）。
/// </summary>
/// <remarks>
/// 与 aff 语法一一对应：
/// <c>event := Word? values subevents? segment?</c>。
/// 顶层语句由 <see cref="AffStatement"/> 包装，子事件和 timinggroup 内部也复用本类型。
/// </remarks>
public sealed class AffEventNode
{
    /// <summary>关键字；<c>null</c> 表示没有关键字（即 tap）。</summary>
    public string? Keyword { get; internal set; }

    /// <summary>关键字在原文中的区间；无关键字时为空区间。</summary>
    public AffSpan KeywordSpan { get; internal set; }

    /// <summary>圆括号内的参数，按出现顺序排列。</summary>
    public List<AffValueToken> Values { get; } = new();

    /// <summary>方括号内的子事件；没有方括号时为 <c>null</c>。</summary>
    public List<AffEventNode>? SubEvents { get; internal set; }

    /// <summary>花括号内的事件块（timinggroup 的成员）；没有花括号时为 <c>null</c>。</summary>
    public List<AffStatement>? Children { get; internal set; }

    /// <summary>本 event 在完整原文中的区间（不含结尾分号）。</summary>
    public AffSpan Span { get; internal set; }
}

/// <summary>
/// 一条完整语句：一个 <see cref="AffEventNode"/> 加结尾分号。
/// </summary>
/// <remarks>
/// 这是文本层的基本单位，也是“第几条 arc”这类跨进程身份的来源。
/// </remarks>
public sealed class AffStatement
{
    /// <summary>语句主体（关键字、参数、子事件、事件块）。</summary>
    public AffEventNode Event { get; internal set; } = new();

    /// <summary>含结尾分号的整段原文区间。</summary>
    public AffSpan Span { get; internal set; }

    /// <summary>全局语句编号；-1 表示不可寻址（未知语句或顶层 arctap）。</summary>
    /// <remarks>
    /// 编号规则见 <see cref="AffStatementKinds.IsAddressable"/>：深度优先、文本顺序。
    /// 注意它与“第几条 arc”不是一回事；后者见 <see cref="AffDocument.ArcStatements"/>。
    /// </remarks>
    public int Index { get; internal set; } = -1;

    /// <summary>解析器是否无法完整解析这条语句。</summary>
    public bool Malformed { get; internal set; }

    /// <summary>由关键字推出的语句类型。</summary>
    public AffStatementKind Kind => AffStatementKinds.FromKeyword(Event.Keyword);

    /// <summary>原文关键字；<c>null</c> 表示 tap。</summary>
    public string? Keyword => Event.Keyword;

    /// <summary>参数列表（快捷访问 <c>Event.Values</c>）。</summary>
    public IReadOnlyList<AffValueToken> Values => Event.Values;

    /// <summary>事件块内的语句（快捷访问 <c>Event.Children</c>）。</summary>
    public IReadOnlyList<AffStatement>? Children => Event.Children;

    /// <summary>截取这条语句的完整原文（含分号）。</summary>
    /// <param name="documentText">所属文档的完整文本。</param>
    /// <returns>原文子串。</returns>
    public string RawText(string documentText) => Span.Slice(documentText);

    /// <summary>返回形如 <c>Arc#3</c> 的调试字符串。</summary>
    public override string ToString() => $"{AffStatementKinds.ToDisplayName(Kind)}#{Index}";
}
