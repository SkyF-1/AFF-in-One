namespace Ao.Aff;

/// <summary>
/// 原文中的一段区间，使用绝对字符偏移表示。
/// </summary>
/// <remarks>
/// 所有偏移都以 <see cref="AffDocument.Text"/> 的下标为准。
/// 文档中的语句、参数值都通过这个结构指回原文，编辑时只替换该区间，其余字节保持不变。
/// </remarks>
public readonly struct AffSpan : IEquatable<AffSpan>
{
    /// <summary>用起始偏移和长度构造区间。</summary>
    /// <param name="start">起始字符下标（含）。</param>
    /// <param name="length">区间长度，可以为 0。</param>
    public AffSpan(int start, int length)
    {
        Start = start;
        Length = length;
    }

    /// <summary>起始字符下标（含）。</summary>
    public int Start { get; }

    /// <summary>区间长度；0 表示空区间。</summary>
    public int Length { get; }

    /// <summary>结束下标（不含），等于 <see cref="Start"/> + <see cref="Length"/>。</summary>
    public int End => Start + Length;

    /// <summary>是否为空区间。</summary>
    public bool IsEmpty => Length == 0;

    /// <summary>从完整文本中截取本区间对应的字符串。</summary>
    /// <param name="text">完整原文。</param>
    /// <returns>该区间的子串。</returns>
    public string Slice(string text) => text.Substring(Start, Length);

    /// <summary>比较两个区间是否相同。</summary>
    /// <param name="other">另一个区间。</param>
    /// <returns>起始偏移和长度都相同返回 <c>true</c>。</returns>
    public bool Equals(AffSpan other) => Start == other.Start && Length == other.Length;

    /// <summary>比较当前区间与任意对象。</summary>
    /// <param name="obj">待比较对象。</param>
    /// <returns>对方是 <see cref="AffSpan"/> 且值相同返回 <c>true</c>。</returns>
    public override bool Equals(object? obj) => obj is AffSpan other && Equals(other);

    /// <summary>返回基于起始偏移和长度的哈希值。</summary>
    /// <returns>哈希值。</returns>
    public override int GetHashCode() => HashCode.Combine(Start, Length);

    /// <summary>返回形如 <c>[12+4]</c> 的调试字符串。</summary>
    /// <returns>区间描述。</returns>
    public override string ToString() => $"[{Start}+{Length}]";
}

/// <summary>
/// 一次“只替换这段原文”的编辑。
/// </summary>
/// <param name="Start">被替换区间的起始偏移。</param>
/// <param name="Length">被替换区间的长度。</param>
/// <param name="Replacement">替换后的文本。</param>
/// <remarks>
/// 多个编辑会按起始位置倒序应用；因此同一批编辑之间不允许重叠。
/// </remarks>
public readonly record struct AffTextEdit(int Start, int Length, string Replacement);
