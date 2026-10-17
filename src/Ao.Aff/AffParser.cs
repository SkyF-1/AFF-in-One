using System.Globalization;
using System.Text;

namespace Ao.Aff;

/// <summary>
/// 一个宽松的 aff 语句扫描器：只负责把原文切成“语句 + 参数原文区间”，
/// 不做任何语义校验。
/// </summary>
/// <remarks>
/// 语法与 Arcade-plus 的 <c>ArcaeaFileFormat.g4</c> 对应，但扫描器会保留每个 token
/// 的绝对偏移，因此可以在不重排、不重新格式化的前提下做局部替换。
/// 解析失败时会把对应语句标记为 <see cref="AffStatement.Malformed"/>，由上层决定是否允许编辑。
/// </remarks>
internal sealed class AffParser
{
    private enum TokKind
    {
        Eof,
        Word,
        Number,
        LParen,
        RParen,
        LBracket,
        RBracket,
        LBrace,
        RBrace,
        Comma,
        Semicolon,
        Other
    }

    private readonly string _s;
    private readonly int _end;
    private int _p;

    private AffParser(string text, int start, int end)
    {
        _s = text;
        _p = start;
        _end = end;
    }

    public static List<AffStatement> ParseBody(string text, AffSpan body, out string? error)
    {
        var parser = new AffParser(text, body.Start, Math.Min(body.End, text.Length));
        try
        {
            var list = parser.ParseStatements();
            error = HasMalformed(list) ? "存在无法解析的语句（该文件在 Arcade-plus 中同样会解析失败）" : null;
            return list;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return new List<AffStatement>();
        }
    }

    private static bool HasMalformed(List<AffStatement> list)
    {
        foreach (AffStatement statement in list)
        {
            if (statement.Malformed) return true;
            if (statement.Children != null && HasMalformed(new List<AffStatement>(statement.Children))) return true;
        }

        return false;
    }

    private List<AffStatement> ParseStatements()
    {
        var list = new List<AffStatement>();

        while (true)
        {
            SkipWhitespace();
            if (_p >= _end) break;
            if (Peek() == '}') break;

            int start = _p;
            AffStatement statement;
            try
            {
                statement = ParseStatement();
            }
            catch (FormatException)
            {
                // 尽量恢复到下一条语句；这种文件 A+ 本身也解析不了。
                RecoverToSemicolon();
                statement = new AffStatement
                {
                    Malformed = true,
                    Span = new AffSpan(start, Math.Max(0, _p - start))
                };
            }

            list.Add(statement);
        }

        return list;
    }

    private AffStatement ParseStatement()
    {
        int start = _p;
        AffEventNode ev = ParseEvent(allowSegment: true);

        SkipWhitespace();
        if (Peek() != ';') throw new FormatException($"位置 {_p} 处缺少分号");
        _p++;

        return new AffStatement
        {
            Event = ev,
            Span = new AffSpan(start, _p - start)
        };
    }

    private AffEventNode ParseEvent(bool allowSegment)
    {
        int start = _p;
        var node = new AffEventNode();

        SkipWhitespace();
        if (IsWordStart(Peek()))
        {
            int kwStart = _p;
            ReadWord();
            node.Keyword = _s.Substring(kwStart, _p - kwStart);
            node.KeywordSpan = new AffSpan(kwStart, _p - kwStart);
            SkipWhitespace();
        }

        if (Peek() != '(') throw new FormatException($"位置 {_p} 处缺少 '('");
        ParseValues(node.Values);

        SkipWhitespace();
        if (Peek() == '[')
        {
            _p++;
            node.SubEvents = ParseSubEvents();
        }

        SkipWhitespace();
        if (allowSegment && Peek() == '{')
        {
            _p++;
            node.Children = ParseStatements();
            SkipWhitespace();
            if (Peek() != '}') throw new FormatException($"位置 {_p} 处缺少 '}}'");
            _p++;
        }

        node.Span = new AffSpan(start, _p - start);
        return node;
    }

    private void ParseValues(List<AffValueToken> into)
    {
        if (Peek() != '(') throw new FormatException($"位置 {_p} 处缺少 '('");
        _p++;

        SkipWhitespace();
        if (Peek() == ')')
        {
            _p++;
            return;
        }

        while (true)
        {
            SkipWhitespace();
            int vStart = _p;
            bool isNumber = ReadValue();
            if (_p == vStart) throw new FormatException($"位置 {_p} 处缺少参数值");
            into.Add(new AffValueToken
            {
                Span = new AffSpan(vStart, _p - vStart),
                Text = _s.Substring(vStart, _p - vStart),
                IsNumber = isNumber
            });

            SkipWhitespace();
            if (Peek() == ',')
            {
                _p++;
                continue;
            }

            break;
        }

        SkipWhitespace();
        if (Peek() != ')') throw new FormatException($"位置 {_p} 处缺少 ')'");
        _p++;
    }

    private List<AffEventNode> ParseSubEvents()
    {
        var list = new List<AffEventNode>();

        SkipWhitespace();
        if (Peek() == ']')
        {
            _p++;
            return list;
        }

        while (true)
        {
            SkipWhitespace();
            list.Add(ParseEvent(allowSegment: true));
            SkipWhitespace();
            if (Peek() == ',')
            {
                _p++;
                continue;
            }

            break;
        }

        SkipWhitespace();
        if (Peek() != ']') throw new FormatException($"位置 {_p} 处缺少 ']'");
        _p++;
        return list;
    }

    private bool ReadValue()
    {
        char c = Peek();
        if (IsWordStart(c))
        {
            ReadWord();
            return false;
        }

        if (c == '-' || char.IsDigit(c))
        {
            ReadNumber();
            return true;
        }

        throw new FormatException($"位置 {_p} 处的参数值非法：'{c}'");
    }

    private void ReadWord()
    {
        if (!IsWordStart(Peek())) throw new FormatException($"位置 {_p} 处不是标识符");
        _p++;
        while (_p < _end)
        {
            char c = _s[_p];
            if (char.IsLetterOrDigit(c) || c == '_') _p++;
            else break;
        }
    }

    private void ReadNumber()
    {
        int start = _p;
        if (Peek() == '-') _p++;

        int digits = 0;
        while (_p < _end && char.IsDigit(_s[_p]))
        {
            _p++;
            digits++;
        }

        if (digits == 0)
        {
            _p = start;
            throw new FormatException($"位置 {start} 处不是数字");
        }

        if (_p < _end && _s[_p] == '.')
        {
            int dot = _p;
            _p++;
            int frac = 0;
            while (_p < _end && char.IsDigit(_s[_p]))
            {
                _p++;
                frac++;
            }

            if (frac == 0) _p = dot; // 容忍 "1."；不吞掉点号
        }
    }

    private static bool IsWordStart(char c) => char.IsLetter(c) || c == '_';

    private char Peek() => _p < _end ? _s[_p] : '\0';

    private void SkipWhitespace()
    {
        while (_p < _end && char.IsWhiteSpace(_s[_p])) _p++;
    }

    private void RecoverToSemicolon()
    {
        while (_p < _end)
        {
            if (_s[_p] == ';')
            {
                _p++;
                return;
            }

            _p++;
        }
    }
}

/// <summary>数字的解析与格式化：尽量沿用原字面量的小数位数。</summary>
public static class NumberText
{
    /// <summary>按不变文化解析一个数字字面量。</summary>
    /// <param name="text">原始字面量。</param>
    /// <param name="value">解析结果。</param>
    /// <returns>解析成功返回 <c>true</c>。</returns>
    public static bool TryParse(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    /// <summary>
    /// 把 <paramref name="value"/> 写成与 <paramref name="original"/> 风格一致的字面量。
    /// </summary>
    /// <param name="original">原始字面量，用于决定最少保留几位小数。</param>
    /// <param name="value">要写入的新值。</param>
    /// <returns>格式化后的数字文本。</returns>
    /// <remarks>
    /// 例：<c>"0.50"</c> + 0.05 → <c>"0.55"</c>；<c>"0.5"</c> → <c>"0.55"</c>；
    /// <c>"0"</c> + 0.5 → <c>"0.5"</c>。最多保留 6 位小数，足以覆盖 float 精度。
    /// </remarks>
    public static string FormatLike(string original, double value)
    {
        if (value == 0d) value = 0d; // 消除 -0

        int minDecimals = 0;
        int dot = original.IndexOf('.');
        if (dot >= 0)
        {
            minDecimals = original.Length - dot - 1;
            if (minDecimals > 6) minDecimals = 6;
        }

        for (int d = minDecimals; d <= 6; d++)
        {
            string s = value.ToString("F" + d.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
            if (TryParse(s, out double back) && Math.Abs(back - value) <= 1e-9) return s;
        }

        return value.ToString("F6", CultureInfo.InvariantCulture);
    }
}
