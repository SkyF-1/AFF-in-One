using System.Text;

namespace Ao.Aff;

/// <summary>文件的“修改时间 + 字节长度”，用于判断磁盘上的文件是否被别处改过。</summary>
/// <param name="LastWriteUtc">最后一次写入时间（UTC）。</param>
/// <param name="Length">文件字节长度。</param>
/// <remarks>
/// 两者一起比较，比单独看时间更可靠：某些工具会保留修改时间但改变内容长度。
/// </remarks>
public readonly record struct FileStamp(DateTime LastWriteUtc, long Length)
{
    /// <summary>读取指定文件的当前标记。</summary>
    /// <param name="path">文件路径。</param>
    /// <returns>该文件的 <see cref="FileStamp"/>。</returns>
    public static FileStamp Of(string path) =>
        new(File.GetLastWriteTimeUtc(path), new FileInfo(path).Length);
}

/// <summary>
/// 保真的 aff 文档：把文件当作“原文 + 结构索引”，而不是可被重新序列化的对象树。
/// </summary>
/// <remarks>
/// <para>
/// 它负责四件事：切分元信息区与语句区、把语句区解析成带偏移的 <see cref="AffStatement"/>、
/// 给可寻址语句编号、以及在保持其余字节不变的前提下做局部替换。
/// </para>
/// <para>
/// 典型的用法是：<see cref="Load"/> 打开文件 → 通过 <see cref="ByIndex"/> 或
/// <see cref="ArcStatements"/> 找到目标 → 用 <see cref="Patch"/> 生成新文档 →
/// 用 <see cref="Save"/> 原子写回。整个过程不会重排语句，也不会统一数字格式。
/// </para>
/// </remarks>
public sealed class AffDocument
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);

    private readonly Dictionary<int, AffStatement> _byIndex = new();
    private readonly List<AffStatement> _arcStatements = new();

    private AffDocument(string text, bool hasBom, string? sourcePath)
    {
        Text = text;
        HasBom = hasBom;
        SourcePath = sourcePath;
        NewLine = DetectNewLine(text);

        HeaderSplit split = SplitHeader(text);
        HasSeparator = split.HasSeparator;
        HeaderSpan = split.Header;
        SeparatorSpan = split.Separator;
        BodySpan = split.Body;

        Statements = AffParser.ParseBody(text, BodySpan, out string? parseError);
        ParseError = parseError;
        if (parseError == null) AssignIndices(Statements);
    }

    /// <summary>完整原文，包含元信息区、分隔线和语句区。</summary>
    public string Text { get; }

    /// <summary>原文件是否带 UTF-8 BOM；写回时会保持原样。</summary>
    public bool HasBom { get; }

    /// <summary>文档来源路径；由 <see cref="Parse"/> 创建的文档可能为 <c>null</c>。</summary>
    public string? SourcePath { get; }

    /// <summary>文件中出现的第一种换行符（<c>"\r\n"</c> 或 <c>"\n"</c>），仅用于展示与诊断。</summary>
    public string NewLine { get; }

    /// <summary>是否找到了单独的 <c>-</c> 分隔行。</summary>
    public bool HasSeparator { get; }

    /// <summary>元信息区区间（分隔线之前）。</summary>
    public AffSpan HeaderSpan { get; }

    /// <summary>分隔线本身的区间（不含换行）。</summary>
    public AffSpan SeparatorSpan { get; }

    /// <summary>语句区区间（分隔线之后）。</summary>
    public AffSpan BodySpan { get; }

    /// <summary>顶层语句，按文本顺序排列。</summary>
    public IReadOnlyList<AffStatement> Statements { get; }

    /// <summary>全局语句编号到语句的映射；编号规则见 <see cref="AffStatement.Index"/>。</summary>
    public IReadOnlyDictionary<int, AffStatement> ByIndex => _byIndex;

    /// <summary>
    /// 所有 arc 语句，按深度优先、文本顺序排列。
    /// </summary>
    /// <remarks>
    /// Arcade-plus 加载时按文件顺序把 arc 追加进 <c>Chart.Arcs</c>，所以这里的下标
    /// 与 A+ 的 arc 序号一一对应，可用于跨进程定位（见 <see cref="ArcX"/>）。
    /// 若 A+ 丢弃了某条非法语句，下标会漂移；写回前应再做时间校验。
    /// </remarks>
    public IReadOnlyList<AffStatement> ArcStatements => _arcStatements;

    /// <summary>解析错误；<c>null</c> 表示语句区完整可解析。</summary>
    /// <remarks>非 <c>null</c> 时不应编辑该文档：这类文件在 A+ 里同样无法加载。</remarks>
    public string? ParseError { get; }

    /// <summary>是否允许编辑（即 <see cref="ParseError"/> 为 <c>null</c>）。</summary>
    public bool CanEdit => ParseError == null;

    /// <summary>从磁盘读取 aff 文件，并保留 BOM 信息。</summary>
    /// <param name="path">文件路径。</param>
    /// <returns>解析后的文档。</returns>
    /// <exception cref="IOException">文件无法读取。</exception>
    public static AffDocument Load(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        bool hasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        string text = hasBom
            ? StrictUtf8.GetString(bytes, 3, bytes.Length - 3)
            : StrictUtf8.GetString(bytes);
        return new AffDocument(text, hasBom, path);
    }

    /// <summary>从字符串解析 aff 文档。</summary>
    /// <param name="text">完整原文。</param>
    /// <param name="hasBom">原文是否带 BOM（仅影响写回）。</param>
    /// <param name="sourcePath">可选来源路径。</param>
    /// <returns>解析后的文档。</returns>
    public static AffDocument Parse(string text, bool hasBom = false, string? sourcePath = null) =>
        new(text, hasBom, sourcePath);

    /// <summary>应用若干“原文区间替换”，返回重新解析后的新文档。</summary>
    /// <param name="edits">要应用的替换；区间之间不得重叠。</param>
    /// <returns>新的文档实例，原实例保持不变。</returns>
    /// <exception cref="ArgumentOutOfRangeException">某个区间超出原文范围。</exception>
    /// <exception cref="InvalidOperationException">区间之间发生重叠。</exception>
    public AffDocument Patch(IReadOnlyList<AffTextEdit> edits)
    {
        if (edits.Count == 0) return this;

        var ordered = edits.OrderByDescending(e => e.Start).ToList();
        var sb = new StringBuilder(Text);
        int lastStart = int.MaxValue;

        foreach (AffTextEdit edit in ordered)
        {
            if (edit.Start < 0 || edit.Start + edit.Length > Text.Length)
                throw new ArgumentOutOfRangeException(nameof(edits), "编辑区间超出文档范围");
            if (edit.Start + edit.Length > lastStart)
                throw new InvalidOperationException("编辑区间发生重叠");

            sb.Remove(edit.Start, edit.Length).Insert(edit.Start, edit.Replacement);
            lastStart = edit.Start;
        }

        return new AffDocument(sb.ToString(), HasBom, SourcePath);
    }

    /// <summary>把文档编码为字节数组，并按原文件的 BOM 情况决定是否加 BOM。</summary>
    /// <returns>可直接写入磁盘的字节。</returns>
    public byte[] Encode()
    {
        byte[] body = StrictUtf8.GetBytes(Text);
        if (!HasBom) return body;

        var result = new byte[body.Length + 3];
        result[0] = 0xEF;
        result[1] = 0xBB;
        result[2] = 0xBF;
        body.CopyTo(result, 3);
        return result;
    }

    /// <summary>原子替换写入：先写同目录临时文件，再改名覆盖目标。</summary>
    /// <param name="path">目标路径。</param>
    /// <param name="document">要写入的文档。</param>
    /// <remarks>使用临时文件可以避免写入中途失败时把原文件截断。</remarks>
    public static void Save(string path, AffDocument document)
    {
        string tmp = path + ".ao.tmp";
        File.WriteAllBytes(tmp, document.Encode());
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>读取当前磁盘文件的标记，用于外部修改检测。</summary>
    /// <returns>文件的 <see cref="FileStamp"/>；无来源路径时返回默认值。</returns>
    public FileStamp Stamp()
    {
        if (SourcePath == null) return default;
        return FileStamp.Of(SourcePath);
    }

    // ---------------------------------------------------------------- 内部

    private readonly record struct HeaderSplit(bool HasSeparator, AffSpan Header, AffSpan Separator, AffSpan Body);

    private static HeaderSplit SplitHeader(string text)
    {
        int lineStart = 0;

        while (lineStart <= text.Length)
        {
            int nl = text.IndexOf('\n', lineStart);
            int lineEnd = nl < 0 ? text.Length : nl;
            int contentEnd = lineEnd;
            if (contentEnd > lineStart && text[contentEnd - 1] == '\r') contentEnd--;

            ReadOnlySpan<char> line = text.AsSpan(lineStart, contentEnd - lineStart);
            if (line.Trim().SequenceEqual("-".AsSpan()))
            {
                int bodyStart = nl < 0 ? text.Length : nl + 1;
                return new HeaderSplit(
                    true,
                    new AffSpan(0, lineStart),
                    new AffSpan(lineStart, contentEnd - lineStart),
                    new AffSpan(bodyStart, text.Length - bodyStart));
            }

            if (nl < 0) break;
            lineStart = nl + 1;
        }

        // 没有 "-"：A+ 会把整个文件当元信息读取，语句区为空。
        return new HeaderSplit(false, new AffSpan(0, text.Length), default, new AffSpan(text.Length, 0));
    }

    private static string DetectNewLine(string text)
    {
        int nl = text.IndexOf('\n');
        if (nl < 0) return "\r\n";
        return nl > 0 && text[nl - 1] == '\r' ? "\r\n" : "\n";
    }

    /// <summary>
    /// 深度优先、文本顺序编号。与 A+ 的 ArcChart.addRawItem 顺序一致：
    /// timinggroup 容器先占一个号，再递归其子语句。
    /// </summary>
    private void AssignIndices(IReadOnlyList<AffStatement> statements)
    {
        int cursor = 0;

        void Walk(IReadOnlyList<AffStatement> list)
        {
            foreach (AffStatement s in list)
            {
                if (s.Kind == AffStatementKind.Arc) _arcStatements.Add(s);

                if (s.Kind == AffStatementKind.TimingGroup)
                {
                    s.Index = cursor++;
                    _byIndex[s.Index] = s;
                    if (s.Children != null) Walk(s.Children);
                }
                else if (AffStatementKinds.IsAddressable(s.Kind))
                {
                    s.Index = cursor++;
                    _byIndex[s.Index] = s;
                }
                else
                {
                    s.Index = -1;
                }
            }
        }

        Walk(statements);
    }
}
