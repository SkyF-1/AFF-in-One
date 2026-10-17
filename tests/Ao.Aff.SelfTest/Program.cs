using System.Text;
using Ao.Aff;

const string Sample = """
AudioOffset:12
TimingPointDensityFactor:1.0
Title:测试谱面
-
timing(0,100.00,4.00);
(1234,2);
hold(1000,2000,3);
arc(0,500,0.50,0.60,s,0.00,0.50,0,none,true)[arctap(100),arctap(200)];
bga(1,2);
arctap(999);
timinggroup(noinput_anglex10){
  (2000,0);
  arc(2000,2500,0.10,0.20,b,0.50,1.00,1,none,false,2.50);
};
""";

int failures = 0;

void Check(string name, bool ok, string? detail = null)
{
    if (ok)
    {
        Console.WriteLine($"PASS  {name}");
        return;
    }

    failures++;
    Console.WriteLine($"FAIL  {name}{(detail == null ? "" : "  ->  " + detail)}");
}

AffDocument doc = AffDocument.Parse(Sample);

Check("文档可编辑", doc.CanEdit, doc.ParseError);
Check("顶层语句数 = 7", doc.Statements.Count == 7, doc.Statements.Count.ToString());
Check("可寻址语句数 = 7", doc.ByIndex.Count == 7, doc.ByIndex.Count.ToString());

Check("索引 0 = timing", doc.ByIndex[0].Kind == AffStatementKind.Timing);
Check("索引 1 = tap（无关键字）", doc.ByIndex[1].Kind == AffStatementKind.Tap);
Check("索引 2 = hold", doc.ByIndex[2].Kind == AffStatementKind.Hold);
Check("索引 3 = arc", doc.ByIndex[3].Kind == AffStatementKind.Arc);
Check("索引 4 = timinggroup", doc.ByIndex[4].Kind == AffStatementKind.TimingGroup);
Check("索引 5 = 组内 tap", doc.ByIndex[5].Kind == AffStatementKind.Tap);
Check("索引 6 = 组内 arc", doc.ByIndex[6].Kind == AffStatementKind.Arc);
Check("未知语句不占索引", doc.Statements[4].Kind == AffStatementKind.Unknown && doc.Statements[4].Index == -1);
Check("顶层 arctap 不占索引", doc.Statements[5].Kind == AffStatementKind.ArcTap && doc.Statements[5].Index == -1);
Check("arc 列表按文本顺序（2 条）",
    doc.ArcStatements.Count == 2 && doc.ArcStatements[0].Index == 3 && doc.ArcStatements[1].Index == 6,
    string.Join(",", doc.ArcStatements.Select(a => a.Index)));

Check("arc #3 的 x 可读", AffEdits.TryGetArcX(doc, 3, out double x0, out double x1) && Math.Abs(x0 - 0.50) < 1e-9 && Math.Abs(x1 - 0.60) < 1e-9);

bool ok = AffEdits.TrySetArcX(doc, 3, 0.55, 0.65, out AffDocument? patched, out string? error);
Check("arc #3 写入成功", ok, error);

string expected = Sample.Replace(
    "arc(0,500,0.50,0.60,s,0.00,0.50,0,none,true)",
    "arc(0,500,0.55,0.65,s,0.00,0.50,0,none,true)");
Check("只改 xStart/xEnd，其余字节完全一致", patched!.Text == expected);

ok = AffEdits.TrySetArcX(patched, 6, 0.15, 0.25, out AffDocument? patched2, out error);
Check("组内 arc #6 写入成功", ok, error);
Check("组内 arc 保留 2.50 与 false", patched2!.Text.Contains("arc(2000,2500,0.15,0.25,b,0.50,1.00,1,none,false,2.50);"));

Check("非 arc 拒绝写入", !AffEdits.TrySetArcX(doc, 1, 0.1, 0.2, out _, out _));
Check("不存在索引拒绝写入", !AffEdits.TrySetArcX(doc, 99, 0.1, 0.2, out _, out _));

Check("格式 0.50 + 0.05", NumberText.FormatLike("0.50", 0.55) == "0.55");
Check("格式 0.5 + 0.05", NumberText.FormatLike("0.5", 0.55) == "0.55");
Check("格式 0 + 0.5", NumberText.FormatLike("0", 0.5) == "0.5");
Check("格式 1 + 0", NumberText.FormatLike("1", 1.0) == "1");
Check("格式保留三位小数", NumberText.FormatLike("0.500", 0.55) == "0.550");
Check("格式负零", NumberText.FormatLike("0.00", -0.0) == "0.00");

// 字节级往返：BOM + CRLF + 中文
string temp = Path.Combine(Path.GetTempPath(), "ao-aff-selftest-" + Guid.NewGuid().ToString("N") + ".aff");
byte[] original = new UTF8Encoding(true).GetPreamble()
    .Concat(new UTF8Encoding(false).GetBytes(Sample.Replace("\n", "\r\n")))
    .ToArray();
File.WriteAllBytes(temp, original);

try
{
    AffDocument loaded = AffDocument.Load(temp);
    Check("BOM 被记住", loaded.HasBom);
    Check("CRLF 被识别", loaded.NewLine == "\r\n");
    Check("重新编码后与源文件字节一致", loaded.Encode().SequenceEqual(original));

    AffDocument mutated = loaded.Patch(new[] { new AffTextEdit(loaded.ByIndex[1].Values[0].Span.Start, 4, "2345") });
    AffDocument.Save(temp, mutated);
    byte[] written = File.ReadAllBytes(temp);
    Check("写回保留 BOM", written.Length >= 3 && written[0] == 0xEF && written[1] == 0xBB && written[2] == 0xBF);
    Check("写回保留 CRLF", Encoding.UTF8.GetString(written).Contains("(2345,2);\r\n"));
    Check("写回无残留临时文件", !File.Exists(temp + ".ao.tmp"));
}
finally
{
    if (File.Exists(temp)) File.Delete(temp);
    if (File.Exists(temp + ".ao.tmp")) File.Delete(temp + ".ao.tmp");
}

// 无分隔符 / 解析失败
AffDocument noSeparator = AffDocument.Parse("AudioOffset:0\n");
Check("无 '-' 时语句区为空", noSeparator.Statements.Count == 0 && !noSeparator.HasSeparator);

AffDocument broken = AffDocument.Parse("-\narc(1,2,0.5;\n");
Check("解析失败时禁止编辑", !broken.CanEdit, broken.ParseError);

Console.WriteLine();
Console.WriteLine(failures == 0 ? "ALL TESTS PASSED" : $"{failures} TEST(S) FAILED");
return failures == 0 ? 0 : 1;
