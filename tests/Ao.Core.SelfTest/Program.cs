using Ao.Core.Transforms;
using Ao.Core.Editing;
using Ao.Core.Preferences;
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

// ------------------------------------------------------------ 首选项存取

string tempRoot = Path.Combine(Path.GetTempPath(), "ao-preferences-test-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(tempRoot);

try
{
    string preferencesPath = Path.Combine(tempRoot, "preferences.json");
    var store = new PreferencesStore(preferencesPath);

    AoPreferences initial = store.Load(out string? missingWarning);
    Check("首选项文件不存在时使用默认值",
        missingWarning == null &&
        initial.Connection.Host == "127.0.0.1" &&
        initial.Connection.Port == Ao.Bridge.Wire.DefaultPort &&
        initial.Appearance.Theme == ThemePreference.System);

    initial.Appearance.Theme = ThemePreference.Dark;
    initial.Connection.Host = " 192.168.1.2 ";
    initial.Connection.Port = 50000;
    initial.Connection.LaunchArcadeOnStartup = true;
    initial.Connection.OpenLastChartOnStartup = true;
    initial.Connection.ArcadePlusPath = @"C:\Games\Arcade-plus\Arcade-plus.exe";
    initial.Editing.TranslateX = 3.5;
    initial.Logs.MaxLines = 1200;
    Check("首选项保存成功", store.Save(initial) == null);
    Check("保存后不残留临时文件", !File.Exists(preferencesPath + ".tmp"));

    AoPreferences loaded = store.Load(out string? loadWarning);
    Check("首选项往返一致",
        loadWarning == null &&
        loaded.Appearance.Theme == ThemePreference.Dark &&
        loaded.Connection.Host == "192.168.1.2" &&
        loaded.Connection.Port == 50000 &&
        loaded.Connection.LaunchArcadeOnStartup &&
        loaded.Connection.OpenLastChartOnStartup &&
        loaded.Connection.ArcadePlusPath == @"C:\Games\Arcade-plus\Arcade-plus.exe" &&
        Math.Abs(loaded.Editing.TranslateX - 3.5) < 1e-9 &&
        loaded.Logs.MaxLines == 1200);

    var dependentPreference = new AoPreferences();
    dependentPreference.Connection.LaunchArcadeOnStartup = false;
    dependentPreference.Connection.OpenLastChartOnStartup = true;
    dependentPreference.Normalize();
    Check("未启动 A+ 时清除打开上次谱面",
        !dependentPreference.Connection.OpenLastChartOnStartup);

    File.WriteAllText(preferencesPath, "{ \"connection\": { \"port\": 1234 } }");
    AoPreferences partial = store.Load(out _);
    Check("缺字段时按默认值补齐",
        partial.Appearance.Theme == ThemePreference.System &&
        partial.Connection.Host == "127.0.0.1" &&
        partial.Connection.Port == 1234 &&
        !partial.Connection.LaunchArcadeOnStartup &&
        partial.Connection.ArcadePlusPath == "" &&
        partial.Logs.MaxLines == 500);

    File.WriteAllText(preferencesPath,
        "{ \"connection\": { \"host\": \"  \", \"port\": 99999, \"timeoutMs\": 5 }, " +
        "\"editing\": { \"scaleFactor\": 99 }, \"logs\": { \"maxLines\": 5 } }");
    AoPreferences clamped = store.Load(out _);
    Check("越界值被限制到合法范围",
        clamped.Connection.Host == "127.0.0.1" &&
        clamped.Connection.Port == 65535 &&
        clamped.Connection.TimeoutMs == 100 &&
        Math.Abs(clamped.Editing.ScaleFactor - 10) < 1e-9 &&
        clamped.Logs.MaxLines == 100);

    File.WriteAllText(preferencesPath, "{ 这不是 JSON");
    AoPreferences corrupt = store.Load(out string? corruptWarning);
    Check("损坏配置回退默认值",
        corruptWarning != null &&
        corrupt.Appearance.Theme == ThemePreference.System &&
        corrupt.Connection.Port == Ao.Bridge.Wire.DefaultPort);
    Check("损坏配置已备份",
        Directory.GetFiles(tempRoot, "preferences.json.bak.*").Length == 1);

    File.WriteAllText(preferencesPath, "{ \"schemaVersion\": 1, \"future\": { \"x\": 1 } }");
    AoPreferences tolerant = store.Load(out string? tolerantWarning);
    Check("未知字段不影响加载",
        tolerantWarning == null && tolerant.Appearance.Theme == ThemePreference.System);
}
finally
{
    Directory.Delete(tempRoot, recursive: true);
}

Console.WriteLine();
Console.WriteLine(failures == 0 ? "ALL TESTS PASSED" : $"{failures} TEST(S) FAILED");
return failures == 0 ? 0 : 1;
