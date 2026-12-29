using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Ao.Bridge;
using Ao.Bridge.V6;
using Ao.Core.Analysis.Fingering;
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
    "{\"Version\":\"ao-bridge-6\",\"Tick\":12,\"Ready\":true}",
    Wire.Options);
Check("ping 就绪信息可反序列化",
    ping != null && ping.Version == Wire.Version && ping.Tick == 12 && ping.Ready == true);

await using (var incompatible = new FakeBridge { Version = "ao-bridge-5" })
await using (var refused = new ArcadeSession())
{
    await incompatible.StartAsync();
    try
    {
        await refused.ConnectAsync("127.0.0.1", incompatible.Port, default);
        Check("拒绝旧协议", false);
    }
    catch (BridgeException ex)
    {
        Check("协议不匹配时只握手，不读取或写入谱面", ex.Code == BridgeErrorCode.ProtocolMismatch &&
            !refused.IsConnected && incompatible.Deadlines == 1);
    }
}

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

Check("连接后取得 ChartId", session.ChartId == server.ChartId, session.ChartId);
Check("连接后取得选择集", session.Selection.Count == 1 && session.Selection[0].Id == 1);
Check("工具事件识别切分", JsonSerializer.Deserialize<PointerToolState>(
    "{\"Splitting\":true}", Wire.Options)?.Mode == PointerToolMode.Split);
try
{
    await session.SetPointerToolAsync(PointerToolMode.Endpoint, CancellationToken.None);
    Check("不支持的请求返回稳定错误码", false);
}
catch (BridgeException ex)
{
    Check("方法不存在时按码识别且保持连接", ex.Code == BridgeErrorCode.UnknownMethod && session.IsConnected, ex.Message);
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

IReadOnlyList<long> selectedByProtocol = await session.SelectObjectsAsync(session.ChartId, new[] { 1L }, CancellationToken.None);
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

Check("均分成功", split.Success, split.Error?.Code.ToString());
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
    quickSplit.Error?.Code.ToString() ?? quickSplit.Created.ToString());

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
    pointerSplit.Created == 8 && server.TransactionCount == transactionsBefore + 1, pointerSplit.Error?.Code.ToString());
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
Check("单基准吸附成功", dock.Success, dock.Error?.Code.ToString());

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
    pingPongDock.Error?.Code.ToString() ?? $"{firstStart},{firstEnd},{secondStart},{secondEnd}");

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
    oneWayDock.Error?.Code.ToString() ?? $"{oneWayStart},{oneWayEnd}");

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
    scale.Error?.Code.ToString() ?? "transaction mismatch");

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

// 与普通路径共用真实的 ArcadeSession 和 EditService，仅在模拟宿主指定的帧更改身份或版本。
async Task<bool> Rejected(Func<Task> operation)
{
    try { await operation(); return false; }
    catch (BridgeException) { return true; }
}

server.SelectArcWithArctap();
var initial = session.CurrentChart!;
var group = await editService.CreateReferenceGroupAsync("原谱基准", default);
var single = new DockRequest(DockEditKind.Single, ArcEndpoint.Both, DockCycleMode.OneWay, new[] { group });
await session.CopySelectionAsync(default);
Check("剪贴板请求携带来源谱面", server.LastActionChart == initial.ChartId);
await session.UndoAsync(default);
await session.RefreshSelectionAsync(default);
await session.RedoAsync(default);
await session.RefreshSelectionAsync(default);
Check("撤销重做保留会话和吸附基准", session.CurrentChart == initial && !initial.Ended.IsCancellationRequested &&
    (await editService.SelectReferenceAsync(group, default)).SequenceEqual(new[] { 1L }));
int attempts = server.CommitAttempts;
var splitParameters = new Dictionary<string, double> { [EditService.PartsKey] = 2 };
foreach (string method in new[] { "objects.query", "grid.beatlines", "objects.get" })
{
    server.AdvanceOnRead = method;
    bool blocked = await Rejected(() => method switch
    {
        "objects.get" => editService.ApplyDockAsync(single, default),
        "grid.beatlines" => editService.ApplySplitAsync(SplitEditKind.BeatSubdivision, splitParameters, default),
        _ => editService.ApplySplitAsync(SplitEditKind.ByParts, splitParameters, default)
    });
    Check($"{method} 遇到新版本拒绝旧数据且不提交", blocked && server.CommitAttempts == attempts);
}
server.AdvanceOnRead = "objects.query";
Check("缩放中途修改不能借用新版本号提交", await Rejected(() =>
    editService.ApplyTransformAsync(TransformEditKind.ScaleTime, new Dictionary<string, double>(), default)) &&
    server.CommitAttempts == attempts);
server.ReloadOnRead = "objects.query";
Check("切分读取子物件时换谱直接取消", await Rejected(() =>
    editService.ApplySplitAsync(SplitEditKind.ByParts, splitParameters, default)) && server.CommitAttempts == attempts);
await session.RefreshSelectionAsync(default);
Check("相同文件重新加载也结束旧会话", initial.Ended.IsCancellationRequested && session.CurrentChart != initial);
Check("同号 Arc 无法复用旧基准", !(await editService.ApplyDockAsync(single, default)).Success &&
    await Rejected(() => editService.SelectReferenceAsync(group, default)) && server.CommitAttempts == attempts);
server.ReloadOnRead = "selection.get";
Check("初次读取选择时换谱不会在新谱上执行平移", await Rejected(() =>
    editService.ApplyTransformAsync(TransformEditKind.Translate, new Dictionary<string, double>(), default)) &&
    server.CommitAttempts == attempts);
var beforeOpen = session.CurrentChart!;
server.Loading = true;
var opening = await session.OpenChartAsync(@"D:\chart", 3, default);
Check("加载期间冻结编辑并清空旧数据", opening.Loading && session.IsLoading && !session.CanEdit &&
    beforeOpen.Ended.IsCancellationRequested && session.Selection.Count == 0 && session.Project.AffPath == null &&
    await Rejected(() => session.PasteSelectionAsync(default)) && await Rejected(() => session.UndoAsync(default)) &&
    server.LastOpenChart?.ChartId == beforeOpen.ChartId);
Check("加载期间不读取手序快照", await Rejected(() => new FingeringService(session).LoadAsync()) &&
    server.FingeringSnapshots == 0);
server.ChartId = "other-difficulty";
server.Difficulty = 3;
server.Loading = false;
await session.RefreshSelectionAsync(default);
Check("同一工程切换难度获得独立会话", session.CanEdit && session.ChartId == server.ChartId && session.Project.Difficulty == 3);
bool staleShortcut = false;
session.ShortcutInvoked += (_, _) => staleShortcut = true;
server.OldEventId = initial.ChartId;
await session.RefreshSelectionAsync(default);
await session.RefreshSelectionAsync(default);
Check("旧重载通知和旧快捷键无法覆盖当前会话", !staleShortcut && session.ChartId == server.ChartId && session.Revision < 9999);
server.Difficulty = 2;
server.ChartId = "back-to-first";
await session.RefreshSelectionAsync(default);
Check("回到原文件仍不能重新选中旧基准", await Rejected(() => editService.SelectReferenceAsync(group, default)));
server.PrepareFilterScenario();
server.SetSelection(1);
server.ChildPageLimit = 1000;
EditOutcome paged = await editService.ApplySplitAsync(SplitEditKind.ByParts, splitParameters, default);
Check("切分完整读取所有子物件页后才级联删除", paged.Success && server.FilterQueryCount == 3 &&
    server.LastTransaction!.Operations.Count(op => op.Op == "create" && op.Kind == "arctap") == 2008);
server.PrepareFilterScenario();
server.SetSelection(1, 6, 8);
server.ChildPageLimit = 10000;
EditOutcome scaledBatch = await editService.ApplyTransformAsync(TransformEditKind.ScaleTime, new Dictionary<string, double>(), default);
var instant = server.LastTransaction!.Operations.Single(op => op.Id == 8).Changes!.Value;
Check("三条 Arc 的 2009 个子物件一次读全", scaledBatch.Success && server.FilterQueryCount == 1 &&
    server.LastTransaction.Operations.Count(op => op.ExpectedKind == "arctap") == 2009);
Check("1 倍缩放不延长零时长 Arc", instant.GetProperty("Timing").GetInt32() == instant.GetProperty("EndTiming").GetInt32());
server.ChildPageLimit = 1000;
server.BadCursor = true;
attempts = server.CommitAttempts;
try
{
    await editService.ApplySplitAsync(SplitEditKind.ByParts, splitParameters, default);
    Check("异常分页时不提交", false);
}
catch (InvalidOperationException) { Check("异常分页时不提交", server.CommitAttempts == attempts); }
server.BadCursor = false;
var mixed = await editService.ApplySplitAsync(SplitEditKind.ByParts, splitParameters, default);
Check("混合切分跳过零时长 Arc", mixed.Success && mixed.Applied == 2 && server.LastTransaction!.Operations.All(op => op.Id != 8));
var previewReport = FingeringAnalyzer.Analyze(new NavigationSnapshot
{
    ChartId = session.ChartId, Revision = session.Revision,
    Notes = [
        new() { Id = 1, Kind = "arc", Timing = 10, EndTiming = 100, HasHead = true },
        new() { Id = 2, Kind = "arc", Timing = 100, EndTiming = 200 },
        new() { Id = 3, Kind = "arc", Timing = 900, EndTiming = 1800, LineType = "true",
            XStart = 0.5, XEnd = 0.5, ArcTaps = [1800, 900] },
        new() { Id = 4, Kind = "tap", Track = 4, Timing = 1800 },
        new() { Id = 5, Kind = "arc", Timing = 2500, EndTiming = 2500, Color = 3, XStart = 0, XEnd = 1 },
        new() { Id = 6, Kind = "tap", Track = 1, Timing = 3000 },
        new() { Id = 7, Kind = "tap", Track = 2, Timing = 3000 },
        new() { Id = 8, Kind = "tap", Track = 3, Timing = 3000 }
    ]
});
attempts = server.CommitAttempts;
await session.SetFingeringPreviewAsync(previewReport, default);
Check("手序预览展开连弧、保留原始天键序号，跳过冲突，只有单独可换手的天键双色",
    server.PreviewNotes is [{ Id: 1, ArcTapIndex: -1, Color: 1 }, { Id: 2, ArcTapIndex: -1, Color: 1 },
        { Id: 3, ArcTapIndex: 1, Color: 3 }, { Id: 3, ArcTapIndex: 0, Color: 1 },
        { Id: 4, ArcTapIndex: -1, Color: 2 }, { Id: 5, ArcTapIndex: -1, Color: 3 }]);
Check("手序预览拒绝过期和跨谱结果",
    await Rejected(() => session.SetFingeringPreviewAsync(previewReport with { ChartId = "old" }, default)) &&
    await Rejected(() => session.SetFingeringPreviewAsync(previewReport with { Revision = session.Revision - 1 }, default)) &&
    server.PreviewRequests == 1);
await session.SetFingeringPreviewAsync(null, default);
Check("关闭手序预览不执行编辑事务", server.PreviewRequests == 2 && server.PreviewNotes == null &&
    attempts == server.CommitAttempts && session.Revision == previewReport.Revision);
var oldConnection = session.CurrentChart!;
await session.DisconnectAsync();
Check("断线结束会话并清空谱面信息", session.CurrentChart == null && oldConnection.Ended.IsCancellationRequested &&
    session.Selection.Count == 0 && session.Project.AffPath == null && !session.CanEdit);
await using (var analysisServer = new FakeBridge())
{
    await analysisServer.StartAsync();
    await session.ConnectAsync("127.0.0.1", analysisServer.Port, default);
    var fingering = new FingeringService(session);
    long lastRevision = session.Revision;
    analysisServer.AdvanceOnRead = "navigation.snapshot";
    var report = await fingering.LoadAsync();
    Check("只读手序分析接受领先于轮询的单次快照", report.ChartId == analysisServer.ChartId &&
        report.Revision == lastRevision + 1 && report.Decisions.Count() == 1 && analysisServer.FingeringSnapshots == 1 &&
        analysisServer.CommitAttempts == 0 && session.Selection.Single().Id == 1);
    analysisServer.AdvanceOnRead = "navigation.state";
    Check("返回手序前发现改谱则丢弃结果", await Rejected(() => fingering.LoadAsync()));
    try
    {
        await fingering.LoadAsync(ct: new CancellationToken(true));
        Check("取消手序分析", false);
    }
    catch (OperationCanceledException)
    {
        Check("取消手序分析不再取谱", analysisServer.FingeringSnapshots == 2);
    }
    analysisServer.ReloadOnRead = "navigation.state";
    Check("手序复核时拒绝同版本的另一张谱面", await Rejected(() => fingering.LoadAsync()));
}

static async Task<bool> UntilAsync(Func<bool> predicate, int milliseconds = 4000)
{
    var elapsed = Stopwatch.StartNew();
    while (!predicate() && elapsed.ElapsedMilliseconds < milliseconds) await Task.Delay(25);
    return predicate();
}

// 直接错误、缺失状态、丢包后的回执都不得依赖诊断文本。
foreach (var (code, state, diagnostic, lost, uncertain) in new[]
{
    ("RollbackFailed", "unknown", "回滚", false, true),
    ("HistoryChanged", "unknown", "", true, true),
    ("OperationBusy", "rejected", "history_changed: fake prefix", false, false),
    ("OperationBusy", "unknown", "rejected", false, true),
    ("OperationBusy", (string?)null, "未执行", false, true),
    ("RollbackFailed", "rejected", "données", false, true)
})
{
    await using var fake = new FakeBridge { NextUndoError = code, NextUndoState = state, Diagnostic = diagnostic, LoseUndoFailure = lost };
    await using var connection = new ArcadeSession();
    await fake.StartAsync();
    await connection.ConnectAsync("127.0.0.1", fake.Port, default);
    bool paused = false;
    connection.StateChanged += (_, _) => paused |= connection.IsSynchronizing;
    try { await connection.UndoAsync(default); Check("模拟还原故障", false); }
    catch (BridgeException ex)
    {
        Check($"还原 {code}/{state}，回执={lost}，只发一次且按状态保护", (ex is UnknownEditResultException) == uncertain &&
            (connection.IsSynchronizing || paused) == uncertain && fake.HistoryCalls == 1 &&
            fake.ReceiptReads == (lost ? 1 : 0) && ex.Code.ToString() == code && ex.ErrorArgs.Single() == "42");
    }
}

await using (var reconnect = new FakeBridge())
await using (var recovery = new ArcadeSession())
{
    await reconnect.StartAsync();
    await recovery.ConnectAsync("127.0.0.1", reconnect.Port, default);
    var service = new EditService(recovery);
    reconnect.PrepareDualDockScenario();
    await service.ApplyTransformAsync(TransformEditKind.ScaleTime, new Dictionary<string, double>(), default);
    Check("多父弧使用单次批量查询", reconnect.FilterQueryCount == 1);
    Check("客户端请求携带到期时间", reconnect.Deadlines >= 5);
    reconnect.SelectArcWithArctap();
    using var alreadyCancelled = new CancellationTokenSource();
    alreadyCancelled.Cancel();
    try { await recovery.UndoAsync(alreadyCancelled.Token); }
    catch (OperationCanceledException) { }
    Check("发出前取消不会进入历史或查询回执", reconnect.HistoryCalls == 0 && reconnect.ReceiptReads == 0);

    reconnect.FailAfterWrite = true;
    var pasted = await recovery.PasteSelectionAsync(default);
    Check("粘贴提交成功后刷新失败只暂停编辑", pasted.Count == 1 && recovery.IsSynchronizing && !recovery.CanEdit &&
        await Rejected(() => recovery.UndoAsync(default)));
    reconnect.FailSelection = false;
    Check("轮询恢复后重新允许编辑", await UntilAsync(() => recovery.CanEdit && !recovery.IsSynchronizing));

    int written = reconnect.TransactionCount;
    reconnect.LoseReply = true;
    var recovered = await service.ApplyTransformAsync(TransformEditKind.ScaleTime, new Dictionary<string, double>(), default);
    Check("超时丢回包通过回执恢复且写入只有一次", recovered.Success &&
        reconnect.ReceiptReads == 1 && reconnect.TransactionCount == written + 1 && reconnect.CommitAttempts == written + 1);
    reconnect.RejectWrite = true;
    try
    {
        await service.ApplyTransformAsync(TransformEditKind.ScaleTime, new Dictionary<string, double>(), default);
        Check("丢失拒绝回包", false);
    }
    catch (BridgeException ex)
    {
        Check("回执明确拒绝时反馈真实原因", ex.Code == BridgeErrorCode.OperationBusy && ex.TransactionState == TransactionState.Rejected && !recovery.IsSynchronizing &&
            reconnect.ReceiptReads == 2 && reconnect.TransactionCount == written + 1);
    }
    var prior = recovery.CurrentChart!;
    int reconnectCount = 0;
    recovery.Reconnected += () => Interlocked.Increment(ref reconnectCount);
    reconnect.DropConnection = true;
    try { await recovery.UndoAsync(default); Check("撤销发送后断线", false); }
    catch (UnknownEditResultException) { Check("撤销发送后断线明确提示尚未确认", true); }
    Check("重连只核对回执，旧会话失效，撤销不再发送", await UntilAsync(() => reconnectCount == 1) &&
        recovery.CanEdit && prior.Ended.IsCancellationRequested && recovery.CurrentChart != prior &&
        reconnect.ReceiptReads == 3 && reconnect.HistoryCalls == 1 && reconnect.ClientCount == 2);
    reconnect.DropConnection = true;
    try { await recovery.RedoAsync(default); } catch (UnknownEditResultException) { }
    reconnect.ChartId = "loaded-during-outage";
    Check("断线期间换谱不会查询旧回执或重发原命令", await UntilAsync(() => reconnectCount == 2) &&
        recovery.ChartId == reconnect.ChartId && reconnect.ReceiptReads == 3 && reconnect.HistoryCalls == 2);
    reconnect.DropConnection = true;
    try { await recovery.RedoAsync(default); } catch (UnknownEditResultException) { }
    await UntilAsync(() => recovery.Connection == Ao.Core.ConnectionState.Reconnecting);
    await recovery.DisconnectAsync();
    await Task.Delay(800);
    Check("手动断开取消待执行的重连", reconnect.ClientCount == 3 && recovery.CurrentChart == null &&
        recovery.Connection == Ao.Core.ConnectionState.Disconnected);
}

Console.WriteLine();
Console.WriteLine(failures == 0 ? "ALL TESTS PASSED" : $"{failures} TEST(S) FAILED");
return failures == 0 ? 0 : 1;


internal sealed class FakeBridge : IAsyncDisposable
{
    public string ChartId { get; set; } = "chart-test";
    public string Version { get; init; } = Wire.Version;
    public string? NextUndoError { get; set; }
    public string? NextUndoState { get; set; }
    public string? Diagnostic { get; set; }
    public bool LoseUndoFailure { get; set; }
    public bool LoseReply { get; set; }
    public bool DropConnection { get; set; }
    public bool FailAfterWrite { get; set; }
    public bool FailSelection { get; set; }
    public bool BadCursor { get; set; }
    public bool RejectWrite { get; set; }
    public int ReceiptReads { get; private set; }
    public int HistoryCalls { get; private set; }
    public int ClientCount { get; private set; }
    public int Deadlines { get; private set; }
    private string? _lastId;
    private object? _lastResult;
    public bool Loading { get; set; }
    public int Difficulty { get; set; } = 2;
    public int CommitAttempts { get; private set; }
    public int FingeringSnapshots { get; private set; }
    public int PreviewRequests { get; private set; }
    public FingeringPreviewNote[]? PreviewNotes { get; private set; }
    public int ChildPageLimit { get; set; } = 10000;
    public string? AdvanceOnRead { get; set; }
    public string? ReloadOnRead { get; set; }
    public string? OldEventId { get; set; }
    public string? LastActionChart { get; private set; }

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
        while (!_cts.IsCancellationRequested)
        {
            using var client = await _listener.AcceptTcpClientAsync(_cts.Token);
            ClientCount++;
            _client = client;
            NetworkStream stream = client.GetStream();
            _writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
            using var reader = new StreamReader(stream, new UTF8Encoding(false));
            try
            {
                while (await reader.ReadLineAsync(_cts.Token) is { } line)
                {
                    if (line.Length == 0) continue;
                    Handle(line);
                    if (!client.Connected) break;
                }
            }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
        }
    }

    private void Handle(string line)
    {
        using JsonDocument document = JsonDocument.Parse(line);
        JsonElement root = document.RootElement;
        long id = root.GetProperty("Id").GetInt64();
        string method = root.GetProperty("Method").GetString() ?? "";
        JsonElement parameters = root.TryGetProperty("Params", out JsonElement p) ? p : default;

        if (root.GetProperty("Version").GetString() != Wire.Version) throw new InvalidDataException();
        if (root.TryGetProperty("DeadlineUtcMs", out var deadline) && deadline.GetInt64() > 0) Deadlines++;
        if (AdvanceOnRead == method)
        {
            AdvanceOnRead = null;
            _revision++;
        }
        if (ReloadOnRead == method)
        {
            ReloadOnRead = null;
            ChartId = Guid.NewGuid().ToString("N");
        }
        if (OldEventId is { } oldId && method == "selection.get")
        {
            OldEventId = null;
            Write(new { Event = "chart.reloaded", Data = new { ChartId = oldId, Revision = 9999 } });
            Write(new { Event = "shortcut.invoked", Data = new { ChartId = oldId, Action = "old" } });
        }
        switch (method)
        {
            case "undo":
            case "redo":
            case "clipboard.copy":
            case "clipboard.paste":
                if (method == "undo" && NextUndoError is { } code)
                {
                    HistoryCalls++;
                    NextUndoError = null;
                    if (LoseUndoFailure)
                    {
                        _lastId = parameters.GetProperty("TransactionId").GetString();
                        _lastResult = null;
                        Write(new { Id = id, Ok = true }); // 已写入，直接回包缺失，必须查回执
                    }
                    else Write(new { Id = id, Ok = false, ErrorCode = code, ErrorArgs = new[] { "42" },
                        TransactionState = NextUndoState, Diagnostic });
                    break;
                }
                LastActionChart = parameters.GetProperty("ChartId").GetString();
                if (method is "undo" or "redo") { HistoryCalls++; _revision++; }
                if (method == "clipboard.copy") Respond(id, new { Count = 1 });
                else Commit(id, parameters.GetProperty("TransactionId").GetString()!, new { Count = 1 });
                break;
            case "edit.status":
                ReceiptReads++;
                string? receiptId = parameters.GetProperty("TransactionId").GetString();
                bool found = receiptId == _lastId && parameters.GetProperty("ChartId").GetString() == ChartId;
                Respond(id, new { ChartId, TransactionId = receiptId,
                    State = !found || LoseUndoFailure ? "unknown" : _lastResult == null ? "rejected" : "committed",
                    ErrorCode = LoseUndoFailure ? "HistoryChanged" : _lastResult == null ? "OperationBusy" : null,
                    ErrorArgs = new[] { "42" }, Diagnostic = "rollback_failed: misleading text", Result = found ? _lastResult : null });
                break;
            case "ping":
                if (_pingDelay > TimeSpan.Zero && !_pingDelayApplied)
                {
                    _pingDelayApplied = true;
                    Thread.Sleep(_pingDelay);
                }
                Respond(id, new { Version, Tick = 1L, Ready = true });
                break;
            case "chart.info":
                Respond(id, new AffChartInfo
                {
                    SessionIsolation = true,
                    TransactionReceipts = true,
                    BatchChildren = true,
                    FingeringPreview = true,
                    ChartId = ChartId,
                    Revision = _revision,
                    ChartLoaded = true,
                    Difficulty = 2,
                    AffPath = @"D:\chart\2.aff"
                });
                break;
            case "selection.get":
                if (FailSelection)
                {
                    Write(new { Id = id, Ok = false, ErrorCode = "Unknown", ErrorArgs = Array.Empty<string>(), Diagnostic = "任意診断" });
                    break;
                }
                Respond(id, new Ao.Bridge.V6.SelectionSnapshot
                {
                    ChartId = ChartId,
                    Revision = _revision,
                    Loading = Loading, ChartLoaded = !Loading,
                    AffPath = $@"D:\chart\{Difficulty}.aff",
                    Difficulty = Difficulty,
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
            case "fingering.preview":
                PreviewRequests++;
                bool enabled = parameters.GetProperty("Enabled").GetBoolean();
                if (parameters.GetProperty("ChartId").GetString() != ChartId ||
                    enabled && parameters.GetProperty("BaseRevision").GetInt64() != _revision)
                {
                    Write(new { Id = id, Ok = false, ErrorCode = "StaleRevision", ErrorArgs = Array.Empty<string>(), Diagnostic = "任意診断" });
                    break;
                }
                PreviewNotes = enabled ? parameters.GetProperty("Notes").Deserialize<FingeringPreviewNote[]>(Wire.Options) : null;
                Respond(id, new { Enabled = enabled, Count = PreviewNotes?.Length ?? 0 });
                break;
            case "navigation.snapshot":
                FingeringSnapshots++;
                Respond(id, new NavigationSnapshot
                {
                    LayoutVersion = 4, ChartId = ChartId, Revision = _revision, Length = 1000,
                    Notes = [new NavigationNote { Id = 1, Kind = "tap", Track = 1, Timing = 500, EndTiming = 500 }]
                });
                break;
            case "navigation.state":
                Respond(id, new NavigationState { ChartId = ChartId, Revision = _revision, ChartLoaded = !Loading });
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
                    Accepted = true, Loading = Loading,
                    Folder = LastOpenChart?.Folder,
                    Difficulty = LastOpenChart?.Difficulty ?? -1,
                    AffPath = LastOpenChart == null
                        ? null
                        : Path.Combine(LastOpenChart.Folder, LastOpenChart.Difficulty + ".aff")
                });
                break;
            default:
                Write(new { Id = id, Ok = false, ErrorCode = "UnknownMethod", ErrorArgs = Array.Empty<string>(), Diagnostic = "任意診断" });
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
        var parents = parameters.TryGetProperty("ParentIds", out var parentIds)
            ? parentIds.EnumerateArray().Select(p => p.GetInt64()).ToHashSet() : null;
        List<AffObjectDto> objects = _objects.Values
            .Where(obj => kinds == null || kinds.Contains(obj.Kind))
            .Where(obj => parents == null || obj.ParentId.HasValue && parents.Contains(obj.ParentId.Value))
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
        if (parentId.HasValue || parents != null) limit = Math.Min(limit, ChildPageLimit);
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
            Next = hasMore ? new QueryCursor { Timing = objects[^1].Timing!.Value, Id = BadCursor ? -1 : objects[^1].Id, KindRank = 4 } : null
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
        if (parameters.GetProperty("ChartId").GetString() != ChartId ||
            parameters.GetProperty("BaseRevision").GetInt64() != _revision ||
            parameters.TryGetProperty("ExpectedIds", out var expected) &&
            !_selection.ToHashSet().SetEquals(expected.EnumerateArray().Select(v => v.GetInt64())))
        {
            Write(new { Id = id, Ok = false, ErrorCode = "SelectionChanged", ErrorArgs = Array.Empty<string>(), Diagnostic = "任意診断" });
            return;
        }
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
        CommitAttempts++;
        LastTransaction = request;
        if (RejectWrite)
        {
            RejectWrite = false;
            _lastId = request.TransactionId;
            _lastResult = null;
            return;
        }

        if (request.ChartId != ChartId)
        {
            Write(new { Id = requestId, Ok = false, ErrorCode = "ChartChanged", ErrorArgs = Array.Empty<string>(), Diagnostic = "任意診断", TransactionState = "rejected" });
            return;
        }
        if (request.BaseRevision != _revision)
        {
            Write(new { Id = requestId, Ok = false, ErrorCode = "StaleRevision", ErrorArgs = Array.Empty<string>(), Diagnostic = "任意診断", TransactionState = "rejected" });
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

        Commit(requestId, request.TransactionId, new EditTransactionResult
        {
            ChartId = ChartId,
            Revision = _revision,
            Created = created,
            Upserted = upserted,
            DeletedIds = deleted,
            SelectionIds = _selection.ToList()
        });
    }

    private void Commit(long id, string transactionId, object result)
    {
        _lastId = transactionId;
        _lastResult = result;
        if (FailAfterWrite) { FailAfterWrite = false; FailSelection = true; }
        if (DropConnection) { DropConnection = false; _client!.Close(); return; }
        if (LoseReply) { LoseReply = false; return; }
        Respond(id, result);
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
