using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Ao.Bridge;
using Ao.Bridge.V5;
using Ao.Core.Editing;
using Ao.Core.Session;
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

double GetUpdatedValue(EditTransactionRequest request, long id, string field)
{
    EditOperationDto op = request.Operations.First(item => item.Op == "update" && item.Id == id);
    return op.Changes!.Value.GetProperty("Data").GetProperty(field).GetDouble();
}

PingInfo? ping = JsonSerializer.Deserialize<PingInfo>(
    "{\"Version\":\"ao-bridge-5\",\"Tick\":12,\"Ready\":true}",
    Wire.Options);
Check("ping 就绪信息可反序列化",
    ping != null && ping.Version == Wire.Version && ping.Tick == 12 && ping.Ready == true);

PingInfo? legacyPing = JsonSerializer.Deserialize<PingInfo>(
    "{\"Version\":\"ao-bridge-5\"}",
    Wire.Options);
Check("旧版 ping 缺少就绪字段时仍可解析",
    legacyPing != null && legacyPing.Tick == null && legacyPing.Ready == null);

ChartStatisticsResult? statisticsJson = JsonSerializer.Deserialize<ChartStatisticsResult>(
    "{\"ChartId\":\"c\",\"Objects\":[{\"Kind\":\"timing\",\"Timing\":0,\"Bpm\":176.0,\"BeatsPerLine\":4.0}]}",
    Wire.Options);
Check("统计快照接受浮点 BPM 与 BeatsPerLine",
    statisticsJson != null &&
    statisticsJson.Objects.Count == 1 &&
    statisticsJson.Objects[0].Bpm == 176.0 &&
    statisticsJson.Objects[0].BeatsPerLine == 4.0);

await using (var slowBridge = new FakeBridge(TimeSpan.FromMilliseconds(1200)))
{
    await slowBridge.StartAsync();

    var probeWatch = Stopwatch.StartNew();
    PingInfo? ready = await BridgeProbe.WaitForReadyAsync(
        "127.0.0.1",
        slowBridge.Port,
        TimeSpan.FromSeconds(5),
        CancellationToken.None);
    probeWatch.Stop();

    Check("端口已连但主线程未响应时不会提前就绪",
        ready != null && ready.Ready == true && probeWatch.ElapsedMilliseconds >= 1000,
        $"elapsed={probeWatch.ElapsedMilliseconds}");
}

await using var server = new FakeBridge();
await server.StartAsync();

await using var session = new ArcadeSession();
await session.ConnectAsync("127.0.0.1", server.Port, CancellationToken.None);

Check("连接后取得 ChartId", session.ChartId == FakeBridge.ChartId, session.ChartId);
Check("连接后取得选择集", session.Selection.Count == 1 && session.Selection[0].Id == 1);
Check("旧版工具事件仍能识别切分", JsonSerializer.Deserialize<PointerToolState>(
    "{\"Splitting\":true}", Wire.Options)?.Mode == PointerToolMode.Split);
try
{
    await session.SetPointerToolAsync(PointerToolMode.Endpoint, CancellationToken.None);
    Check("旧版补丁明确拒绝端点编辑", false);
}
catch (BridgeException ex)
{
    Check("旧版补丁提示更新且保持连接", ex.Message.Contains("1.10.0") && session.IsConnected, ex.Message);
}
Check("选择集使用稳定 ID", session.Selection[0].AsArc() is { } arc && arc.Id == 1);

GetObjectsResult byId = await session.GetObjectsAsync(new[] { 1L, 999L }, CancellationToken.None);
Check("objects.get 返回存在的对象", byId.Objects.Count == 1 && byId.Objects[0].Id == 1);
Check("objects.get 报告缺失 ID", byId.MissingIds.SequenceEqual(new[] { 999L }));

BeatlineResult beatlines = await session.GetBeatlinesAsync(null, true, CancellationToken.None);
Check("grid.beatlines 返回细分位置",
    beatlines.Density == 4 &&
    beatlines.Markers.Select(marker => marker.Timing).SequenceEqual(new[] { 0, 250, 500, 750, 1000 }),
    string.Join(",", beatlines.Markers.Select(marker => marker.Timing)));

IReadOnlyList<long> selectedByProtocol = await session.SelectObjectsAsync(new[] { 1L }, CancellationToken.None);
Check("selection.set 可重新选中基准物件",
    selectedByProtocol.SequenceEqual(new[] { 1L }));

OpenChartResult opened = await session.OpenChartAsync(@"D:\chart", 3, CancellationToken.None);
Check("chart.open 传回文件夹与难度",
    opened.Accepted &&
    opened.Folder == @"D:\chart" &&
    opened.Difficulty == 3 &&
    opened.AffPath == @"D:\chart\3.aff" &&
    server.LastOpenChart?.Folder == @"D:\chart" &&
    server.LastOpenChart?.Difficulty == 3);

var editService = new EditService(session);
EditOutcome shifted = await editService.ApplyTransformAsync(
    TransformEditKind.Translate,
    new Dictionary<string, double>
    {
        [EditService.TranslateXKey] = 0.1,
        [EditService.TranslateYKey] = 0
    },
    CancellationToken.None);

Check("横移成功", shifted.Success);
EditTransactionRequest shiftRequest = server.LastTransaction!;
Check("横移只发送一个更新操作",
    shiftRequest.Operations.Count == 1 && shiftRequest.Operations[0].Op == "update");
Check("横移按 ID 定位", shiftRequest.Operations[0].Id == 1);
Check("横移结果写回选择集",
    Math.Abs(session.Selection[0].GetDouble("XStart") - 0.6) < 1e-9,
    session.Selection[0].GetDouble("XStart").ToString());

server.SelectArcWithArctap();
EditOutcome split = await editService.ApplySplitAsync(
    SplitEditKind.ByParts,
    new Dictionary<string, double> { [EditService.PartsKey] = 4 },
    CancellationToken.None);

Check("均分成功", split.Success, split.Error);
EditTransactionRequest splitRequest = server.LastTransaction!;
int createdArcs = splitRequest.Operations.Count(op => op.Op == "create" && op.Kind == "arc");
int createdArctaps = splitRequest.Operations.Count(op => op.Op == "create" && op.Kind == "arctap");
int deleted = splitRequest.Operations.Count(op => op.Op == "delete");
Check("均分创建四条 Arc", createdArcs == 4, createdArcs.ToString());
Check("ArcTap 被复制到新段", createdArctaps == 1, createdArctaps.ToString());
Check("原 Arc 被删除", deleted == 1, deleted.ToString());
Check("均分后选择新 Arc", session.Selection.Count == 4 && session.Selection.All(o => o.Kind == "arc"));
Check("新 Arc 形状为 s", session.Selection.All(o => o.GetString("CurveType") == "s"));

QueryObjectsResult arctaps = await session.QueryObjectsAsync(new QueryObjectsRequest
{
    Kinds = new List<string> { "arctap" },
    Limit = 100
}, CancellationToken.None);
Check("objects.query 可读取 ArcTap", arctaps.Objects.Count >= 1);

server.SelectArcWithArctap();
EditOutcome quickSplit = await editService.ApplySplitAsync(
    SplitEditKind.BeatSubdivision,
    new Dictionary<string, double>(),
    CancellationToken.None);
Check("快速切分使用 grid.beatlines", quickSplit.Success && quickSplit.Created == 4,
    quickSplit.Error ?? quickSplit.Created.ToString());

server.PreparePointerScenario();
await session.RefreshSelectionAsync(CancellationToken.None);
var pointerRequest = new PointerSplitRequest
{
    RequestId = "pointer-test",
    Snapshot = new SelectionSnapshot
    {
        ChartId = session.ChartId, Revision = session.Revision,
        Objects = session.Selection.ToList()
    },
    Timings = new List<int> { 750, 0, 500, 250, 500, 1000, -1, 1001 }
};
int transactionsBefore = server.TransactionCount;
EditOutcome pointerSplit = await editService.ApplyPointerSplitAsync(pointerRequest, CancellationToken.None);
EditTransactionRequest pointerTransaction = server.LastTransaction!;
var pointerArcs = pointerTransaction.Operations.Where(op => op.Op == "create" && op.Kind == "arc")
    .OrderBy(op => op.Timing).ToArray();
var pointerHolds = pointerTransaction.Operations.Where(op => op.Op == "create" && op.Kind == "hold")
    .OrderBy(op => op.Timing).ToArray();
Check("鼠标多点切分一次提交 Arc 与 Hold", pointerSplit.Success && pointerSplit.Applied == 2 &&
    pointerSplit.Created == 8 && server.TransactionCount == transactionsBefore + 1, pointerSplit.Error);
Check("鼠标切点排序去重并忽略端点", pointerArcs.Length == 4 && pointerHolds.Length == 4 &&
    pointerArcs.Select(op => op.Timing).SequenceEqual(new int?[] { 0, 250, 500, 750 }));
Check("鼠标切点始终采样原始曲线", pointerArcs.Length == 4 &&
    Math.Abs(pointerArcs[2].Data!.Value.GetProperty("XStart").GetDouble() - Math.Sin(Math.PI / 4)) < 1e-9 &&
    Math.Abs(pointerArcs[3].Data!.Value.GetProperty("XStart").GetDouble() - Math.Sin(3 * Math.PI / 8)) < 1e-9);
Check("Hold 分段保留轨道与时间组", pointerHolds.All(op =>
    op.Data!.Value.GetProperty("Track").GetInt32() == 3 && op.TimingGroupId == 9));
Check("切点上的 ArcTap 只创建一次", pointerTransaction.Operations.Count(op =>
    op.Op == "create" && op.Kind == "arctap") == 1 && pointerTransaction.Operations.Any(op =>
    op.Kind == "arctap" && op.ParentRef == "arc-1-2"));
Check("鼠标切分保持未切物件与新段选中", session.Selection.Count == 10 &&
    session.Selection.Any(obj => obj.Id == 4) && session.Selection.Any(obj => obj.Id == 5) &&
    session.Selection.All(obj => obj.Kind != "arctap"));
Check("鼠标切分保留原始版本及请求标识", pointerTransaction.PointerRequestId == "pointer-test" &&
    pointerTransaction.BaseRevision == pointerRequest.Snapshot.Revision);
transactionsBefore = server.TransactionCount;
EditOutcome stalePointer = await editService.ApplyPointerSplitAsync(pointerRequest, CancellationToken.None);
Check("过期鼠标切分不会再次修改谱面", !stalePointer.Success && server.TransactionCount == transactionsBefore);

await session.RefreshSelectionAsync(CancellationToken.None);
EditOutcome noCut = await editService.ApplyPointerSplitAsync(new PointerSplitRequest
{
    Snapshot = new SelectionSnapshot { ChartId = session.ChartId, Revision = session.Revision,
        Objects = session.Selection.ToList() }, Timings = new List<int> { 0, 1000 }
}, CancellationToken.None);
Check("端点点击不创建事务", !noCut.Success && server.TransactionCount == transactionsBefore);

server.SelectArcWithArctap();
DockReferenceGroup reference = await editService.CreateReferenceGroupAsync("基准 A", CancellationToken.None);
EditOutcome dock = await editService.ApplyDockAsync(new DockRequest(
    DockEditKind.Single,
    ArcEndpoint.Both,
    DockCycleMode.PingPong,
    new[] { reference }), CancellationToken.None);
Check("单基准吸附成功", dock.Success, dock.Error);

server.PrepareDualDockScenario();
server.SetSelection(10L);
DockReferenceGroup referenceA = await editService.CreateReferenceGroupAsync("基准 A", CancellationToken.None);
server.SetSelection(11L);
DockReferenceGroup referenceB = await editService.CreateReferenceGroupAsync("基准 B", CancellationToken.None);
server.SetSelection(1L, 2L);
EditOutcome pingPongDock = await editService.ApplyDockAsync(new DockRequest(
    DockEditKind.Dual,
    ArcEndpoint.Both,
    DockCycleMode.PingPong,
    new[] { referenceA, referenceB }), CancellationToken.None);
EditTransactionRequest pingPongRequest = server.LastTransaction!;
double firstStart = GetUpdatedValue(pingPongRequest, 1, "XStart");
double firstEnd = GetUpdatedValue(pingPongRequest, 1, "XEnd");
double secondStart = GetUpdatedValue(pingPongRequest, 2, "XStart");
double secondEnd = GetUpdatedValue(pingPongRequest, 2, "XEnd");
Check("双基准乒乓按时间采样并对调方向",
    pingPongDock.Success &&
    Math.Abs(firstStart - 0.1) < 1e-6 &&
    Math.Abs(firstEnd - (0.8 + 0.1 * 100d / 300d)) < 1e-6 &&
    Math.Abs(secondStart - (0.8 + 0.1 * 200d / 300d)) < 1e-6 &&
    Math.Abs(secondEnd - 0.2) < 1e-6,
    pingPongDock.Error ?? $"{firstStart},{firstEnd},{secondStart},{secondEnd}");

server.PrepareDualDockScenario();
server.SetSelection(1L, 2L);
EditOutcome oneWayDock = await editService.ApplyDockAsync(new DockRequest(
    DockEditKind.Dual,
    ArcEndpoint.Both,
    DockCycleMode.OneWay,
    new[] { referenceA, referenceB }), CancellationToken.None);
EditTransactionRequest oneWayRequest = server.LastTransaction!;
double oneWayStart = GetUpdatedValue(oneWayRequest, 2, "XStart");
double oneWayEnd = GetUpdatedValue(oneWayRequest, 2, "XEnd");
Check("双基准单向保持第一基准到第二基准",
    oneWayDock.Success &&
    Math.Abs(oneWayStart - (0.1 + 0.1 * 200d / 300d)) < 1e-6 &&
    Math.Abs(oneWayEnd - 0.9) < 1e-6,
    oneWayDock.Error ?? $"{oneWayStart},{oneWayEnd}");

server.SelectArcWithArctap();
EditOutcome scale = await editService.ApplyTransformAsync(
    TransformEditKind.ScaleTime,
    new Dictionary<string, double>
    {
        [EditService.ScaleFactorKey] = 0.5,
        [EditService.ScaleCenterKey] = 0
    },
    CancellationToken.None);
EditTransactionRequest scaleRequest = server.LastTransaction!;
bool scaleArc = scaleRequest.Operations.Any(op =>
    op.Op == "update" &&
    op.Id == 1 &&
    op.Changes is JsonElement changes &&
    changes.GetProperty("Timing").GetInt32() == 0 &&
    changes.GetProperty("EndTiming").GetInt32() == 500);
bool scaleArctap = scaleRequest.Operations.Any(op =>
    op.Op == "update" &&
    op.Id == 2 &&
    op.Changes is JsonElement changes &&
    changes.GetProperty("Timing").GetInt32() == 250);
Check("时间缩放同时更新 Arc 与 ArcTap", scale.Success && scaleArc && scaleArctap,
    scale.Error ?? "transaction mismatch");

server.PrepareFilterScenario();
await session.RefreshSelectionAsync(CancellationToken.None);
var filterState = new SelectionFilterState();
filterState.Observe(true, session.ChartId, session.Selection);
var filtered = await session.FilterSelectionAsync(session.ChartId,
    filterState.TimingFrom!.Value, filterState.TimingTo!.Value, new[] { "tap", "hold" },
    session.Selection.ToList(), CancellationToken.None);
Check("筛选读取全部分页并扩大到区间内未选中的同类音符",
    filtered.Count == 2008 && server.FilterQueryCount == 2);
Check("筛选保留边界音符并排除跨界长条、区间外音符和 ArcTap",
    new[] { 2L, 3L, 4L }.All(id => filtered.Any(n => n.Id == id)) &&
    filtered.All(n => n.Id is not (5 or 6 or 7 or 9 or 10)));
filterState.AcceptFilteredSelection(filtered, new[] { "tap", "hold" });
filterState.Observe(true, session.ChartId, session.Selection);
var cleared = await session.FilterSelectionAsync(session.ChartId, 100, 1000,
    Array.Empty<string>(), session.Selection.ToList(), CancellationToken.None);
filterState.AcceptFilteredSelection(cleared, Array.Empty<string>());
filterState.Observe(true, session.ChartId, session.Selection);
Check("筛选全部取消后清空 A+ 选择并保留范围", cleared.Count == 0 && filterState.TimingTo == 1000);
var restored = await session.FilterSelectionAsync(session.ChartId, 100, 1000,
    new[] { "arc" }, session.Selection.ToList(), CancellationToken.None);
var expectedArcFamily = new HashSet<long>(new[] { 1L, 8L, 9L, 11L, 12L });
expectedArcFamily.UnionWith(Enumerable.Range(10000, 2005).Select(id => (long)id));
Check("选中 Arc 时自动纳入全部子 ArcTap（含边界和分页）",
    restored.Select(n => n.Id).ToHashSet().SetEquals(expectedArcFamily));
Check("跨界父 Arc 及其区间内 ArcTap 不被纳入", restored.All(n => n.Id is not (6 or 13)));
filterState.AcceptFilteredSelection(restored, new[] { "arc" });
filterState.Observe(true, session.ChartId, session.Selection);
Check("附带 ArcTap 不改变筛选区间或 Tap 勾选状态",
    filterState.TimingFrom == 100 && filterState.TimingTo == 1000 && filterState.Kinds.SetEquals(new[] { "arc" }));
var tapsOnly = await session.FilterSelectionAsync(session.ChartId, 100, 1000,
    new[] { "tap" }, session.Selection.ToList(), CancellationToken.None);
Check("取消 Arc 时其子 ArcTap 一并取消，Tap 筛选不含 ArcTap", tapsOnly.All(n => n.Kind == "tap"));

var oldSelection = session.Selection.ToList();
server.SetSelection(3L);
bool manualChangeRejected = false;
try
{
    await session.FilterSelectionAsync(session.ChartId, 100, 1000,
        new[] { "arc" }, oldSelection, CancellationToken.None);
}
catch (BridgeException) { manualChangeRejected = true; }
await session.RefreshSelectionAsync(CancellationToken.None);
Check("筛选拒绝覆盖已变化的手动选择", manualChangeRejected && session.Selection.Single().Id == 3);

server.ChangeSelectionOnQuery = true;
bool concurrentSelectionRejected = false;
try
{
    await session.FilterSelectionAsync(session.ChartId, 100, 1000,
        new[] { "tap" }, session.Selection.ToList(), CancellationToken.None);
}
catch (BridgeException) { concurrentSelectionRejected = true; }
await session.RefreshSelectionAsync(CancellationToken.None);
Check("分页期间的手动选择变化不会被筛选覆盖",
    concurrentSelectionRejected && session.Selection.Single().Id == 4);

server.SetSelection(3L);
await session.RefreshSelectionAsync(CancellationToken.None);
var beforeSelection = await session.ChangeSelectionAsync(session.ChartId, SelectionOperation.Before,
    new[] { "tap" }, session.Selection.ToList(), CancellationToken.None);
Check("桥接向前选择保留原选择并补入较早音符", beforeSelection.Select(n => n.Id).ToHashSet().SetEquals(new[] { 3L, 10L }));
var afterSelection = await session.ChangeSelectionAsync(session.ChartId, SelectionOperation.After,
    new[] { "tap" }, session.Selection.ToList(), CancellationToken.None);
Check("桥接向后选择读取全谱全部分页", afterSelection.Count == 2009 && afterSelection.Any(n => n.Id == 7));
var invertedSelection = await session.ChangeSelectionAsync(session.ChartId, SelectionOperation.Invert,
    new[] { "tap" }, session.Selection.ToList(), CancellationToken.None);
Check("桥接反选全选得到空集", invertedSelection.Count == 0);
var invertedAgain = await session.ChangeSelectionAsync(session.ChartId, SelectionOperation.Invert,
    new[] { "tap" }, session.Selection.ToList(), CancellationToken.None);
Check("桥接空集再次反选恢复全集", invertedAgain.Count == 2009);
server.SetSelection(1L, 13L);
await session.RefreshSelectionAsync(CancellationToken.None);
var familyInverse = await session.ChangeSelectionAsync(session.ChartId, SelectionOperation.Invert,
    new[] { "arc" }, session.Selection.ToList(), CancellationToken.None);
Check("桥接反选将已选父弧或子点所在组整组取消", familyInverse.Count == 1 && familyInverse[0].Id == 8);
var allSelected = await session.ChangeSelectionAsync(session.ChartId, SelectionOperation.All,
    new[] { "tap" }, session.Selection.ToList(), CancellationToken.None);
Check("桥接全选忽略类型和时间范围并读取全部分页", allSelected.Count == 4023 &&
    allSelected.Any(n => n.Id == 13) && allSelected.Any(n => n.Kind == "hold"));
int queriesBeforeClear = server.FilterQueryCount;
var allCleared = await session.ChangeSelectionAsync(session.ChartId, SelectionOperation.Clear,
    new[] { "tap", "hold", "arc" }, session.Selection.ToList(), CancellationToken.None);
Check("桥接取消选择不查询物件", allCleared.Count == 0 && server.FilterQueryCount == queriesBeforeClear);
var allSame = await session.ChangeSelectionAsync(session.ChartId, SelectionOperation.SameTypes,
    new[] { "tap" }, session.Selection.ToList(), CancellationToken.None);
Check("桥接同类型全选可从空集选中全谱对应类型", allSame.Count == 2009 && allSame.All(n => n.Kind == "tap"));

Console.WriteLine();
Console.WriteLine(failures == 0 ? "ALL TESTS PASSED" : $"{failures} TEST(S) FAILED");
return failures == 0 ? 0 : 1;


internal sealed class FakeBridge : IAsyncDisposable
{
    public const string ChartId = "chart-test";

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _cts = new();
    private readonly Dictionary<long, AffObjectDto> _objects = new();
    private readonly List<long> _selection = new() { 1 };
    private TcpClient? _client;
    private StreamWriter? _writer;
    private Task? _loop;
    private long _nextId = 10;
    private long _revision = 5;
    private readonly TimeSpan _pingDelay;
    private bool _pingDelayApplied;

    public FakeBridge(TimeSpan pingDelay = default)
    {
        _pingDelay = pingDelay;
        _objects[1] = Arc(1, 1, 0, 1000, 0.5, 0.5, 0.75, 0.75, null);
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    public int TransactionCount { get; private set; }
    public EditTransactionRequest? LastTransaction { get; private set; }
    public OpenChartRequest? LastOpenChart { get; private set; }
    public int FilterQueryCount { get; private set; }
    public bool ChangeSelectionOnQuery { get; set; }

    public void PrepareFilterScenario()
    {
        _objects.Clear();
        _objects[1] = Arc(1, 1, 100, 1000, 0, 0, 1, 1, null);
        _objects[2] = new AffObjectDto { Id = 2, Kind = "hold", Timing = 100, EndTiming = 1000 };
        _objects[3] = new AffObjectDto { Id = 3, Kind = "tap", Timing = 100 };
        _objects[4] = new AffObjectDto { Id = 4, Kind = "tap", Timing = 1000 };
        _objects[5] = new AffObjectDto { Id = 5, Kind = "hold", Timing = 99, EndTiming = 500 };
        _objects[6] = Arc(6, 1, 500, 1001, 0, 0, 1, 1, null);
        _objects[7] = new AffObjectDto { Id = 7, Kind = "tap", Timing = 1001 };
        _objects[8] = Arc(8, 1, 1000, 1000, 0, 0, 1, 1, null);
        _objects[9] = new AffObjectDto { Id = 9, Kind = "arctap", Timing = 500, ParentId = 1 };
        _objects[10] = new AffObjectDto { Id = 10, Kind = "tap", Timing = 99 };
        _objects[11] = new AffObjectDto { Id = 11, Kind = "arctap", Timing = 100, ParentId = 1 };
        _objects[12] = new AffObjectDto { Id = 12, Kind = "arctap", Timing = 1000, ParentId = 1 };
        _objects[13] = new AffObjectDto { Id = 13, Kind = "arctap", Timing = 750, ParentId = 6 };
        for (int i = 0; i < 2005; i++)
            _objects[10000 + i] = new AffObjectDto { Id = 10000 + i, Kind = "arctap", Timing = 500, ParentId = 1 };
        for (int i = 0; i < 2005; i++)
            _objects[100 + i] = new AffObjectDto { Id = 100 + i, Kind = "tap", Timing = 500 };
        foreach (AffObjectDto obj in _objects.Values)
            if (obj.Data.ValueKind == JsonValueKind.Undefined)
                obj.Data = JsonSerializer.SerializeToElement(new { });
        FilterQueryCount = 0;
        SetSelection(1L, 2L, 3L);
    }

    public Task StartAsync()
    {
        _listener.Start();
        _loop = Task.Run(AcceptLoopAsync);
        return Task.CompletedTask;
    }

    public void SelectArcWithArctap()
    {
        _objects.Clear();
        _objects[1] = Arc(1, 1, 0, 1000, 0.5, 0.5, 0.75, 0.75, null);
        _objects[2] = new AffObjectDto
        {
            Id = 2,
            Kind = "arctap",
            Timing = 500,
            ParentId = 1,
            Data = JsonSerializer.SerializeToElement(new { })
        };
        _selection.Clear();
        _selection.Add(1);
    }

    public void PreparePointerScenario()
    {
        _objects.Clear();
        _objects[1] = Arc(1, 9, 0, 1000, 0, 0, 1, 1, null);
        _objects[1].Data = JsonSerializer.SerializeToElement(new
        {
            XStart = 0d, YStart = 0d, XEnd = 1d, YEnd = 1d,
            CurveType = "si", Color = 1, Effect = "none", LineType = "true"
        });
        _objects[2] = new AffObjectDto { Id = 2, Kind = "hold", Timing = 0, EndTiming = 1000,
            TimingGroupId = 9, Data = JsonSerializer.SerializeToElement(new { Track = 3 }) };
        _objects[3] = new AffObjectDto { Id = 3, Kind = "arctap", Timing = 500, ParentId = 1,
            Data = JsonSerializer.SerializeToElement(new { }) };
        _objects[4] = new AffObjectDto { Id = 4, Kind = "tap", Timing = 500,
            Data = JsonSerializer.SerializeToElement(new { Track = 1 }) };
        _objects[5] = Arc(5, null, 1100, 1500, 0, 0, 1, 1, null);
        SetSelection(1, 2, 4, 5);
    }

    public void SetSelection(params long[] ids)
    {
        _selection.Clear();
        _selection.AddRange(ids);
    }

    public void PrepareDualDockScenario()
    {
        _objects.Clear();
        _objects[1] = Arc(1, 1, 0, 100, 0, 0, 0, 0, null);
        _objects[2] = Arc(2, 1, 200, 300, 0, 0, 0, 0, null);
        _objects[10] = Arc(10, 1, 0, 300, 0.1, 0.1, 0.2, 0.2, null);
        _objects[11] = Arc(11, 1, 0, 300, 0.8, 0.8, 0.9, 0.9, null);
        _selection.Clear();
        _selection.AddRange(new long[] { 1, 2 });
    }

    private async Task AcceptLoopAsync()
    {
        _client = await _listener.AcceptTcpClientAsync(_cts.Token);
        NetworkStream stream = _client.GetStream();
        _writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        using var reader = new StreamReader(stream, new UTF8Encoding(false));

        string? line;
        while ((line = await reader.ReadLineAsync(_cts.Token)) != null)
        {
            if (line.Length == 0) continue;
            Handle(line);
        }
    }

    private void Handle(string line)
    {
        using JsonDocument document = JsonDocument.Parse(line);
        JsonElement root = document.RootElement;
        long id = root.GetProperty("Id").GetInt64();
        string method = root.GetProperty("Method").GetString() ?? "";
        JsonElement parameters = root.TryGetProperty("Params", out JsonElement p) ? p : default;

        switch (method)
        {
            case "ping":
                if (_pingDelay > TimeSpan.Zero && !_pingDelayApplied)
                {
                    _pingDelayApplied = true;
                    Thread.Sleep(_pingDelay);
                }
                Respond(id, new { Version = Wire.Version, Tick = 1L, Ready = true });
                break;
            case "chart.info":
                Respond(id, new AffChartInfo
                {
                    ChartId = ChartId,
                    Revision = _revision,
                    ChartLoaded = true,
                    Difficulty = 2,
                    AffPath = @"D:\chart\2.aff"
                });
                break;
            case "selection.get":
                Respond(id, new Ao.Bridge.V5.SelectionSnapshot
                {
                    ChartId = ChartId,
                    Revision = _revision,
                    AffPath = @"D:\chart\2.aff",
                    Difficulty = 2,
                    Ids = _selection.ToList(),
                    Objects = _selection.Select(key => _objects[key]).ToList()
                });
                break;
            case "objects.query":
                Query(id, parameters);
                break;
            case "objects.get":
                Get(id, parameters);
                break;
            case "grid.beatlines":
                Respond(id, new BeatlineResult
                {
                    ChartId = ChartId,
                    Revision = _revision,
                    Density = 4,
                    ChartLength = 1000,
                    Markers = Enumerable.Range(0, 5)
                        .Select(i => new BeatlineMarkerDto { Timing = i * 250, Importance = 0 })
                        .ToList()
                });
                break;
            case "selection.set":
                SetSelection(id, parameters);
                break;
            case "edit.transaction":
                Transaction(id, parameters);
                break;
            case "chart.open":
                LastOpenChart = JsonSerializer.Deserialize<OpenChartRequest>(parameters.GetRawText(), Wire.Options);
                Respond(id, new OpenChartResult
                {
                    Accepted = true,
                    Folder = LastOpenChart?.Folder,
                    Difficulty = LastOpenChart?.Difficulty ?? -1,
                    AffPath = LastOpenChart == null
                        ? null
                        : Path.Combine(LastOpenChart.Folder, LastOpenChart.Difficulty + ".aff")
                });
                break;
            default:
                Write(new { Id = id, Ok = false, Error = "unknown method" });
                break;
        }
    }

    private void Query(long id, JsonElement parameters)
    {
        List<string>? kinds = null;
        if (parameters.TryGetProperty("Kinds", out JsonElement kindArray))
        {
            kinds = kindArray.EnumerateArray().Select(v => v.GetString() ?? "").ToList();
        }

        long? parentId = parameters.TryGetProperty("ParentId", out JsonElement parentEl) ? parentEl.GetInt64() : null;
        List<AffObjectDto> objects = _objects.Values
            .Where(obj => kinds == null || kinds.Contains(obj.Kind))
            .Where(obj => !parentId.HasValue || obj.ParentId == parentId)
            .OrderBy(obj => obj.Timing)
            .ThenBy(obj => obj.Id)
            .ToList();

        int? from = parameters.TryGetProperty("TimingFrom", out var fromValue) ? fromValue.GetInt32() : null;
        int? to = parameters.TryGetProperty("TimingTo", out var toValue) ? toValue.GetInt32() : null;
        objects = objects.Where(obj => (!from.HasValue || obj.Timing >= from) &&
            (!to.HasValue || obj.Timing <= to)).ToList();
        if (parameters.TryGetProperty("After", out var after))
        {
            int timing = after.GetProperty("Timing").GetInt32();
            long objectId = after.GetProperty("Id").GetInt64();
            objects = objects.Where(obj => obj.Timing > timing || obj.Timing == timing && obj.Id > objectId).ToList();
        }
        int limit = parameters.TryGetProperty("Limit", out var limitValue) ? limitValue.GetInt32() : 2000;
        bool hasMore = objects.Count > limit;
        objects = objects.Take(limit).ToList();
        FilterQueryCount++;
        if (ChangeSelectionOnQuery)
        {
            ChangeSelectionOnQuery = false;
            SetSelection(4L);
        }

        Respond(id, new QueryObjectsResult
        {
            ChartId = ChartId,
            Revision = _revision,
            Objects = objects,
            Next = hasMore ? new QueryCursor { Timing = objects[^1].Timing!.Value, Id = objects[^1].Id } : null
        });
    }

    private void Get(long id, JsonElement parameters)
    {
        var result = new GetObjectsResult { ChartId = ChartId, Revision = _revision };
        if (parameters.TryGetProperty("Ids", out JsonElement ids))
        {
            foreach (JsonElement token in ids.EnumerateArray())
            {
                long key = token.GetInt64();
                if (_objects.TryGetValue(key, out AffObjectDto? value)) result.Objects.Add(value);
                else result.MissingIds.Add(key);
            }
        }

        Respond(id, result);
    }

    private void SetSelection(long id, JsonElement parameters)
    {
        _selection.Clear();
        if (parameters.TryGetProperty("Ids", out JsonElement ids))
        {
            foreach (JsonElement token in ids.EnumerateArray())
            {
                long key = token.GetInt64();
                if (_objects.ContainsKey(key)) _selection.Add(key);
            }
        }

        Respond(id, new SelectionSetResult
        {
            ChartId = ChartId,
            Revision = _revision,
            SelectionIds = _selection.ToList()
        });
    }

    private void Transaction(long requestId, JsonElement parameters)
    {
        EditTransactionRequest request = parameters.Deserialize<EditTransactionRequest>(Wire.Options)!;
        LastTransaction = request;

        if (request.ChartId != ChartId)
        {
            Write(new { Id = requestId, Ok = false, Error = "chart_changed" });
            return;
        }
        if (request.BaseRevision != _revision)
        {
            Write(new { Id = requestId, Ok = false, Error = "stale_revision" });
            return;
        }

        var created = new List<CreatedObject>();
        var refs = new Dictionary<string, long>();
        var upserted = new List<AffObjectDto>();
        var deleted = new List<long>();

        foreach (EditOperationDto op in request.Operations)
        {
            if (op.Op == "update" && op.Id is long updateId && _objects.TryGetValue(updateId, out AffObjectDto? target))
            {
                if (op.Changes is JsonElement changes &&
                    changes.TryGetProperty("Data", out JsonElement data))
                {
                    target.Data = JsonSerializer.SerializeToElement(
                        data.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone()));
                    upserted.Add(target);
                }
            }
            else if (op.Op == "create" && op.ClientRef is string clientRef)
            {
                long newId = _nextId++;
                long? parentId = op.ParentRef is string parentRef && refs.TryGetValue(parentRef, out long parentKey)
                    ? parentKey
                    : op.ParentId;
                var obj = new AffObjectDto
                {
                    Id = newId,
                    Kind = op.Kind ?? "unknown",
                    Timing = op.Timing,
                    EndTiming = op.EndTiming,
                    ParentId = parentId,
                    TimingGroupId = op.TimingGroupId,
                    Data = op.Data?.Clone() ?? JsonSerializer.SerializeToElement(new { })
                };
                _objects[newId] = obj;
                refs[clientRef] = newId;
                created.Add(new CreatedObject { ClientRef = clientRef, Id = newId });
                upserted.Add(obj);
            }
            else if (op.Op == "delete" && op.Id is long deleteId)
            {
                if (op.Cascade == true)
                {
                    foreach (long child in _objects.Values.Where(o => o.ParentId == deleteId).Select(o => o.Id).ToList())
                    {
                        _objects.Remove(child);
                        deleted.Add(child);
                    }
                }
                _objects.Remove(deleteId);
                deleted.Add(deleteId);
            }
        }

        TransactionCount++;
        _revision++;
        if (request.Selection.Mode == "selectCreatedArcs")
        {
            _selection.Clear();
            _selection.AddRange(created
                .Where(c => _objects.TryGetValue(c.Id, out AffObjectDto? obj) && obj.Kind == "arc")
                .Select(c => c.Id));
        }
        else if (request.Selection.Mode == "selectCreatedLongNotes")
        {
            _selection.RemoveAll(key => !_objects.ContainsKey(key));
            _selection.AddRange(created.Where(c => _objects[c.Id].Kind is "arc" or "hold").Select(c => c.Id));
        }
        else
        {
            _selection.RemoveAll(key => !_objects.ContainsKey(key));
        }

        Respond(requestId, new EditTransactionResult
        {
            ChartId = ChartId,
            Revision = _revision,
            Created = created,
            Upserted = upserted,
            DeletedIds = deleted,
            SelectionIds = _selection.ToList()
        });
    }

    private void Respond(long id, object result)
    {
        Write(new { Id = id, Ok = true, Result = result });
    }

    private void Write(object envelope)
    {
        if (_writer == null) return;
        _writer.WriteLine(JsonSerializer.Serialize(envelope, Wire.Options));
    }

    private static AffObjectDto Arc(
        long id,
        long? group,
        int timing,
        int endTiming,
        double xStart,
        double yStart,
        double xEnd,
        double yEnd,
        long? parent)
    {
        return new AffObjectDto
        {
            Id = id,
            Kind = "arc",
            Timing = timing,
            EndTiming = endTiming,
            ParentId = parent,
            TimingGroupId = group,
            Data = JsonSerializer.SerializeToElement(new
            {
                XStart = xStart,
                YStart = yStart,
                XEnd = xEnd,
                YEnd = yEnd,
                CurveType = "s",
                Color = 0,
                Effect = "none",
                LineType = "false"
            })
        };
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        try
        {
            _client?.Close();
            _listener.Stop();
            if (_loop != null) await _loop.ConfigureAwait(false);
        }
        catch
        {
        }
        _cts.Dispose();
    }
}
