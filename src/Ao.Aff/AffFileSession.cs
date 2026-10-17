namespace Ao.Aff;

/// <summary>一条 arc 的跨进程身份与横坐标，数值来自 Arcade-plus。</summary>
/// <param name="Ordinal">它在 A+ 的 <c>Chart.Arcs</c> 中的下标，也与文本里 arc 语句的顺序对应。</param>
/// <param name="Timing">起始时间（毫秒），用于身份校验。</param>
/// <param name="EndTiming">结束时间（毫秒），用于身份校验。</param>
/// <param name="XStart">起点横坐标。</param>
/// <param name="XEnd">终点横坐标。</param>
public readonly record struct ArcX(int Ordinal, int Timing, int EndTiming, double XStart, double XEnd);

/// <summary>
/// 一个 aff 文件的编辑会话：打开、检测外部修改、按 arc 序号回写、保存。
/// </summary>
/// <remarks>
/// <para>
/// 它不认识界面，也不认识网络；调用方把 Arcade-plus 回传的数值映射成 <see cref="ArcX"/> 交给它。
/// 这种切分让“文件怎么写”可以脱离 UI 与 IPC 单独测试。
/// </para>
/// <para>
/// 写入前会做两件保护：文件若被外部改过（<see cref="NeedsResync"/>），拒绝写入；
/// 定位语句时用“序号 + 起止时间”校验，序号漂移时退化为按时间唯一匹配，仍不唯一则拒绝。
/// </para>
/// </remarks>
public sealed class AffFileSession
{
    private FileStamp _stamp;

    /// <summary>当前打开的文件路径；未打开时为 <c>null</c>。</summary>
    public string? Path { get; private set; }

    /// <summary>当前解析出的文档；未打开或读取失败时为 <c>null</c>。</summary>
    public AffDocument? Document { get; private set; }

    /// <summary>是否因检测到外部改写而暂停写回。</summary>
    /// <remarks>
    /// 置位后所有写入都会被拒绝，直到调用 <see cref="Reload"/> 或 <see cref="Open"/> 重新读取磁盘。
    /// 读取选择、显示列表等只依赖 A+ 的操作不受影响。
    /// </remarks>
    public bool NeedsResync { get; private set; }

    /// <summary>诊断日志输出；由调用方决定写到哪里（控制台、界面等）。</summary>
    public event Action<string>? Log;

    /// <summary>当前是否有可编辑的文档。</summary>
    public bool IsOpen => Document != null && Path != null;

    /// <summary>打开或切换文件；传入 <c>null</c> 表示关闭。</summary>
    /// <param name="path">文件路径，或 <c>null</c>。</param>
    /// <returns>成功打开返回 <c>true</c>。</returns>
    public bool Open(string? path)
    {
        Path = path;
        Document = null;
        NeedsResync = false;
        _stamp = default;

        if (string.IsNullOrEmpty(path)) return false;

        if (!File.Exists(path))
        {
            Log?.Invoke($"文件不存在：{path}");
            return false;
        }

        try
        {
            Document = AffDocument.Load(path);
            _stamp = FileStamp.Of(path);
            Log?.Invoke($"载入 {path}");
            Log?.Invoke($"  顶层语句 {Document.Statements.Count} 条，可寻址 {Document.ByIndex.Count} 条，" +
                        $"换行 {(Document.NewLine == "\r\n" ? "CRLF" : "LF")}" +
                        (Document.CanEdit ? "" : $"；解析失败：{Document.ParseError}"));
            return true;
        }
        catch (Exception ex)
        {
            Document = null;
            Log?.Invoke($"读取失败：{ex.Message}");
            return false;
        }
    }

    /// <summary>重新从磁盘读取当前文件，并清除 <see cref="NeedsResync"/>。</summary>
    /// <param name="reason">写入日志的原因说明。</param>
    /// <returns>成功重新读取返回 <c>true</c>。</returns>
    public bool Reload(string reason)
    {
        if (string.IsNullOrEmpty(Path)) return false;
        Log?.Invoke($"[{reason}] 重新读取 {Path}");
        return Open(Path);
    }

    /// <summary>
    /// 把 Arcade-plus 的权威数值写回文本，只替换坐标字面量。
    /// </summary>
    /// <param name="values">要写入的 arc 数值。</param>
    /// <param name="patchedCount">实际写入文本的 arc 数量。</param>
    /// <param name="error">失败或跳过时的说明。</param>
    /// <returns>真的写了文件返回 <c>true</c>；没有可写内容或被拒绝时返回 <c>false</c>。</returns>
    public bool ApplyArcValues(IReadOnlyList<ArcX> values, out int patchedCount, out string? error)
    {
        patchedCount = 0;
        error = null;

        if (Document == null || string.IsNullOrEmpty(Path))
        {
            error = "尚未加载 aff";
            return false;
        }

        if (NeedsResync)
        {
            error = "文本与 A+ 未同步，已跳过写回。请重新同步。";
            return false;
        }

        if (!Document.CanEdit)
        {
            error = $"谱面文本解析失败，拒绝写入：{Document.ParseError}";
            return false;
        }

        if (!EnsureFresh(out error)) return false;

        var edits = new List<AffTextEdit>(values.Count * 2);
        var indices = new List<int>(values.Count);

        foreach (ArcX value in values)
        {
            AffStatement? statement = ResolveArc(value, out string? reason);
            if (statement == null)
            {
                Log?.Invoke(reason ?? $"无法定位 arc #{value.Ordinal}，已跳过。");
                continue;
            }

            if (statement.Kind != AffStatementKind.Arc || statement.Values.Count < 4)
            {
                Log?.Invoke($"arc #{value.Ordinal} 不是合法的 arc 语句，已跳过。");
                continue;
            }

            AffValueToken vx = statement.Values[2];
            AffValueToken vy = statement.Values[3];

            string newX = NumberText.FormatLike(vx.Text, value.XStart);
            string newY = NumberText.FormatLike(vy.Text, value.XEnd);
            if (newX == vx.Text && newY == vy.Text) continue; // 值没变就不动文件

            edits.Add(new AffTextEdit(vx.Span.Start, vx.Span.Length, newX));
            edits.Add(new AffTextEdit(vy.Span.Start, vy.Span.Length, newY));
            indices.Add(value.Ordinal);
        }

        if (edits.Count == 0)
        {
            patchedCount = 0;
            return false;
        }

        try
        {
            AffDocument updated = Document.Patch(edits);
            AffDocument.Save(Path, updated);
            Document = updated;
            _stamp = FileStamp.Of(Path);
            patchedCount = indices.Count;
            Log?.Invoke($"已写入 {System.IO.Path.GetFileName(Path)}：{string.Join(", ", indices.Select(i => "#" + i))}");
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            Log?.Invoke($"写入失败：{ex.Message}");
            return false;
        }
    }

    /// <summary>读取当前文档中某条 arc 的横坐标（用于诊断或对比）。</summary>
    /// <param name="index">全局语句编号。</param>
    /// <param name="xStart">起点横坐标。</param>
    /// <param name="xEnd">终点横坐标。</param>
    /// <returns>存在且可解析时返回 <c>true</c>。</returns>
    public bool TryGetArcX(int index, out double xStart, out double xEnd)
    {
        if (Document == null)
        {
            xStart = xEnd = 0;
            return false;
        }

        return AffEdits.TryGetArcX(Document, index, out xStart, out xEnd);
    }

    /// <summary>
    /// 用"第几条 arc"定位语句；x 平移不改变时间，因此用 (Timing, EndTiming) 做身份校验。
    /// 若索引对不上（例如 A+ 里删过物件），退化为按时间唯一定位。
    /// </summary>
    private AffStatement? ResolveArc(ArcX value, out string? reason)
    {
        reason = null;
        IReadOnlyList<AffStatement> arcs = Document!.ArcStatements;

        if (value.Ordinal >= 0 && value.Ordinal < arcs.Count)
        {
            AffStatement candidate = arcs[value.Ordinal];
            if (Matches(candidate, value.Timing, value.EndTiming)) return candidate;
        }

        var matches = new List<AffStatement>();
        for (int i = 0; i < arcs.Count; i++)
        {
            if (Matches(arcs[i], value.Timing, value.EndTiming)) matches.Add(arcs[i]);
        }

        if (matches.Count == 1)
        {
            int actual = arcs.ToList().IndexOf(matches[0]);
            Log?.Invoke($"arc #{value.Ordinal} 序号与文本不一致，已按时间定位到第 {actual} 条 arc。");
            return matches[0];
        }

        reason = matches.Count == 0
            ? $"文本中找不到时间 {value.Timing}~{value.EndTiming} 的 arc（A+ 与文本可能不同步）。"
            : $"时间 {value.Timing}~{value.EndTiming} 对应 {matches.Count} 条 arc，无法唯一确定，已跳过。";
        return null;
    }

    private static bool Matches(AffStatement statement, int timing, int endTiming)
    {
        return AffEdits.TryGetArcTiming(statement, out int t) && t == timing
            && AffEdits.TryGetArcEndTiming(statement, out int e) && e == endTiming;
    }

    /// <summary>外部改写检测：时间戳或长度变化即认为文件已被别人写过。</summary>
    private bool EnsureFresh(out string? error)
    {
        error = null;

        try
        {
            FileStamp now = FileStamp.Of(Path!);
            if (now == _stamp) return true;

            Log?.Invoke("检测到文件被外部修改（可能是 A+ 的保存或其它编辑器）。");
            Document = AffDocument.Load(Path!);
            _stamp = now;
            NeedsResync = true;
            error = "语句索引可能已变化，已暂停自动写回。请重新同步。";
            return false;
        }
        catch (Exception ex)
        {
            error = $"检测文件变化失败：{ex.Message}";
            return false;
        }
    }
}
