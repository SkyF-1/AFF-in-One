using System.Globalization;

namespace Ao.Aff;

/// <summary>
/// 面向业务的最小编辑集合。
/// </summary>
/// <remarks>
/// 这里的每个操作都只替换必要的数字字面量，不重排、不重新格式化整条语句。
/// 失败时返回 <c>false</c> 并通过 <c>error</c> 说明原因，便于界面层直接展示。
/// </remarks>
public static class AffEdits
{
    /// <summary>把指定全局编号的 arc 语句的 xStart/xEnd 设为给定值。</summary>
    /// <param name="document">源文档。</param>
    /// <param name="index">全局语句编号（<see cref="AffStatement.Index"/>，不是 arc 序号）。</param>
    /// <param name="xStart">新的起点横坐标。</param>
    /// <param name="xEnd">新的终点横坐标。</param>
    /// <param name="result">成功时返回替换后的新文档。</param>
    /// <param name="error">失败原因。</param>
    /// <returns>是否成功生成了新文档。</returns>
    public static bool TrySetArcX(
        AffDocument document,
        int index,
        double xStart,
        double xEnd,
        out AffDocument? result,
        out string? error)
    {
        result = null;
        error = null;

        if (!document.CanEdit)
        {
            error = $"谱面文本解析失败：{document.ParseError}";
            return false;
        }

        if (!document.ByIndex.TryGetValue(index, out AffStatement? statement))
        {
            error = $"文本中不存在可寻址语句 #{index}";
            return false;
        }

        if (statement.Kind != AffStatementKind.Arc)
        {
            error = $"语句 #{index} 是 {AffStatementKinds.ToDisplayName(statement.Kind)}，不是 arc";
            return false;
        }

        if (statement.Values.Count < 4)
        {
            error = $"arc 语句 #{index} 的参数不足 4 个";
            return false;
        }

        AffValueToken vx = statement.Values[2];
        AffValueToken vy = statement.Values[3];

        if (!vx.IsNumber || !vy.IsNumber)
        {
            error = $"arc 语句 #{index} 的 x 参数不是数字";
            return false;
        }

        result = document.Patch(new[]
        {
            new AffTextEdit(vx.Span.Start, vx.Span.Length, NumberText.FormatLike(vx.Text, xStart)),
            new AffTextEdit(vy.Span.Start, vy.Span.Length, NumberText.FormatLike(vy.Text, xEnd))
        });
        return true;
    }

    /// <summary>读取指定全局编号的 arc 的当前横坐标。</summary>
    /// <param name="document">源文档。</param>
    /// <param name="index">全局语句编号。</param>
    /// <param name="xStart">起点横坐标。</param>
    /// <param name="xEnd">终点横坐标。</param>
    /// <returns>语句存在且两个参数都是数字时返回 <c>true</c>。</returns>
    public static bool TryGetArcX(AffDocument document, int index, out double xStart, out double xEnd)
    {
        xStart = 0;
        xEnd = 0;

        if (!document.ByIndex.TryGetValue(index, out AffStatement? statement)) return false;
        if (statement.Kind != AffStatementKind.Arc || statement.Values.Count < 4) return false;
        if (!NumberText.TryParse(statement.Values[2].Text, out xStart)) return false;
        return NumberText.TryParse(statement.Values[3].Text, out xEnd);
    }

    /// <summary>读取指定全局编号的 arc 起始时间。</summary>
    /// <param name="document">源文档。</param>
    /// <param name="index">全局语句编号。</param>
    /// <param name="timing">起始时间（毫秒）。</param>
    /// <returns>语句存在且时间可解析时返回 <c>true</c>。</returns>
    public static bool TryGetArcTiming(AffDocument document, int index, out int timing)
    {
        timing = 0;

        if (!document.ByIndex.TryGetValue(index, out AffStatement? statement)) return false;
        return TryGetArcTiming(statement, out timing);
    }

    /// <summary>读取一条 arc 语句的起始时间。</summary>
    /// <param name="statement">语句。</param>
    /// <param name="timing">起始时间（毫秒）。</param>
    /// <returns>语句是 arc 且第一个参数可解析时返回 <c>true</c>。</returns>
    public static bool TryGetArcTiming(AffStatement statement, out int timing)
    {
        timing = 0;

        if (statement.Kind != AffStatementKind.Arc || statement.Values.Count < 1) return false;

        return int.TryParse(statement.Values[0].Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out timing);
    }

    /// <summary>读取一条 arc 语句的结束时间。</summary>
    /// <param name="statement">语句。</param>
    /// <param name="endTiming">结束时间（毫秒）。</param>
    /// <returns>语句是 arc 且第二个参数可解析时返回 <c>true</c>。</returns>
    public static bool TryGetArcEndTiming(AffStatement statement, out int endTiming)
    {
        endTiming = 0;

        if (statement.Kind != AffStatementKind.Arc || statement.Values.Count < 2) return false;

        return int.TryParse(statement.Values[1].Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out endTiming);
    }
}
