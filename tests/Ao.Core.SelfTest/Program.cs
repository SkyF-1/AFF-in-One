using Ao.Core.Transforms;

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

var shift = new ShiftXTransform();
var input = new ArcTransformInput(3, 1000, 2000, 0.50, 0.10, 0.60, 0.40);

ArcTransformOutput right = shift.Transform(input, new Dictionary<string, double>
{
    [ShiftXTransform.DirectionKey] = 1,
    [ShiftXTransform.DistanceKey] = 0.05
});

Check("向右只改变横坐标",
    Math.Abs(right.XStart - 0.55) < 1e-9 && Math.Abs(right.XEnd - 0.65) < 1e-9);
Check("纵坐标保持不变",
    Math.Abs(right.YStart - 0.10) < 1e-9 && Math.Abs(right.YEnd - 0.40) < 1e-9);
Check("序号与时间保持不变",
    right.Ordinal == 3 && right.Timing == 1000 && right.EndTiming == 2000);

ArcTransformOutput left = shift.Transform(input, new Dictionary<string, double>
{
    [ShiftXTransform.DirectionKey] = -1,
    [ShiftXTransform.DistanceKey] = 0.25
});

Check("向左是负向平移",
    Math.Abs(left.XStart - 0.25) < 1e-9 && Math.Abs(left.XEnd - 0.35) < 1e-9);

ArcTransformOutput missing = shift.Transform(input, new Dictionary<string, double>());
Check("缺少参数时按 0 处理",
    Math.Abs(missing.XStart - input.XStart) < 1e-9 &&
    Math.Abs(missing.XEnd - input.XEnd) < 1e-9);

Check("参数包含方向与距离",
    shift.Parameters.Count == 2 &&
    shift.Parameters[0].Key == ShiftXTransform.DirectionKey &&
    shift.Parameters[0].Kind == TransformParameterKind.Choice &&
    shift.Parameters[1].Key == ShiftXTransform.DistanceKey);

Check("方向选项为左右",
    shift.Parameters[0].Choices is { Count: 2 } choices &&
    choices[0].Value == -1 && choices[1].Value == 1);

Check("距离始终按正值处理",
    Math.Abs(shift.Transform(input, new Dictionary<string, double>
    {
        [ShiftXTransform.DirectionKey] = 1,
        [ShiftXTransform.DistanceKey] = -0.05
    }).XStart - 0.55) < 1e-9);

Check("变换目录包含横移", TransformCatalog.All.Any(t => t.Id == "shift-x"));

Console.WriteLine();
Console.WriteLine(failures == 0 ? "ALL TESTS PASSED" : $"{failures} TEST(S) FAILED");
return failures == 0 ? 0 : 1;
