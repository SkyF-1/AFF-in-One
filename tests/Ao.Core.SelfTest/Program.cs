using Ao.Core.Transforms;
using Ao.Core.Editing;
using Ao.Bridge.V5;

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

var arc = new ArcObjectData(42, 0, 1000, 0.0, 0.0, 1.0, 1.0, "s", 0, "none", "false", null);
IReadOnlyList<ArcSplitSegment> segments = ArcGeometry.Split(arc, 4);
Check("Arc 等分为四段", segments.Count == 4);
Check("切点时间均匀",
    segments[0].Timing == 0 &&
    segments[0].EndTiming == 250 &&
    segments[3].Timing == 750 &&
    segments[3].EndTiming == 1000);
Check("相邻段共享切点",
    Math.Abs(segments[0].XEnd - segments[1].XStart) < 1e-9 &&
    Math.Abs(segments[0].YEnd - segments[1].YStart) < 1e-9);
Check("第一段从原起点开始", Math.Abs(segments[0].XStart) < 1e-9);
Check("最后一段到原终点结束", Math.Abs(segments[3].XEnd - 1.0) < 1e-9);

bool tooManyRejected = false;
try
{
    ArcGeometry.Split(arc, 1001);
}
catch (InvalidOperationException)
{
    tooManyRejected = true;
}
Check("份数超过毫秒数时拒绝", tooManyRejected);

IReadOnlyList<ArcSplitSegment> cutSegments = ArcGeometry.SplitAt(
    arc,
    new[] { 500, 500, 0, 1000, 250, 750 });
Check("按时间点切分会去重并忽略端点",
    cutSegments.Count == 4 &&
    cutSegments[0].Timing == 0 &&
    cutSegments[0].EndTiming == 250 &&
    cutSegments[1].EndTiming == 500 &&
    cutSegments[2].EndTiming == 750 &&
    cutSegments[3].EndTiming == 1000);
Check("按时间点切分共享切点",
    Math.Abs(cutSegments[0].XEnd - cutSegments[1].XStart) < 1e-9 &&
    Math.Abs(cutSegments[1].YEnd - cutSegments[2].YStart) < 1e-9);
Check("没有内部切点时保留单段",
    ArcGeometry.SplitAt(arc, Array.Empty<int>()).Count == 1);

var referenceA = new ArcObjectData(
    1, 0, 100, 0, 0, 1, 1, "s", 0, "none", "false", null);
var referenceB = new ArcObjectData(
    2, 100, 200, 1, 1, 2, 2, "s", 0, "none", "false", null);
Check("基准组首尾相接且坐标连续时合法",
    EditService.ValidateReferenceGroup(new[] { referenceA, referenceB }) == null);

var disconnected = referenceB with { XStart = 9, YStart = 9 };
Check("基准组首尾相接但坐标不连续时拒绝",
    EditService.ValidateReferenceGroup(new[] { referenceA, disconnected }) != null);

var overlapping = new ArcObjectData(
    3, 50, 150, 0, 0, 1, 1, "s", 0, "none", "false", null);
Check("基准组时间重叠时拒绝",
    EditService.ValidateReferenceGroup(new[] { referenceA, overlapping }) != null);

Console.WriteLine();
Console.WriteLine(failures == 0 ? "ALL TESTS PASSED" : $"{failures} TEST(S) FAILED");
return failures == 0 ? 0 : 1;
