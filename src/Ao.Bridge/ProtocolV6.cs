using System.Text.Json;

namespace Ao.Bridge.V6;

/// <summary>谱面级身份和元信息。</summary>
public sealed class AffChartInfo
{
    /// <summary>当前 A+ 键盘绑定。</summary>
    public List<ShortcutBindingDto>? NativeShortcuts { get; set; }
    /// <summary>插件是否支持谱面隔离、带身份的写请求和安全加载。</summary>
    public bool SessionIsolation { get; set; }

    /// <summary>插件可按事务编号查询当前谱面的编辑结果。</summary>
    public bool TransactionReceipts { get; set; }

    /// <summary>objects.query 支持一次查询多条父弧。</summary>
    public bool BatchChildren { get; set; }

    /// <summary>支持在当前连接内按物件显示临时手序配色。</summary>
    public bool FingeringPreview { get; set; }

    /// <summary>宿主暂时禁止读写谱面。</summary>
    public bool Loading { get; set; }

    /// <summary>本次谱面载入会话的 GUID；重新载入后变化。</summary>
    public string ChartId { get; set; } = "";

    /// <summary>当前修改版本。</summary>
    public long Revision { get; set; }

    /// <summary>当前 aff 路径。</summary>
    public string? AffPath { get; set; }

    /// <summary>当前难度编号。</summary>
    public int Difficulty { get; set; } = -1;

    /// <summary>A+ 是否已经加载谱面。</summary>
    public bool ChartLoaded { get; set; }

    /// <summary>谱面音频偏移。</summary>
    public int AudioOffset { get; set; }

    /// <summary>当前实际加载的是独立难度音频。</summary>
    public bool? SeparateAudio { get; set; }

    /// <summary>判定线密度因子。</summary>
    public double TimingPointDensityFactor { get; set; } = 1;

    /// <summary>谱面曲长（毫秒）。</summary>
    public int ChartLength { get; set; }

    /// <summary>aff 中除标准字段外的元信息。</summary>
    public Dictionary<string, string> AdditionalMetadata { get; set; } = new();
}

/// <summary>按快照的物件 ID 和子天键序号定位。主体序号 -1，颜色 1 蓝、2 红、3 双色。</summary>
public sealed record FingeringPreviewNote(long Id, int ArcTapIndex, int Color);

/// <summary>一个 AFF 物件的通用传输结构。</summary>
public sealed class AffObjectDto
{
    /// <summary>谱面会话内稳定且不复用的物件 ID。</summary>
    public long Id { get; set; }

    /// <summary>对象类型：tap/hold/arc/arctap/timing/camera/scenecontrol/timinggroup。</summary>
    public string Kind { get; set; } = "unknown";

    /// <summary>起始时间；容器对象可以为空。</summary>
    public int? Timing { get; set; }

    /// <summary>结束时间；仅 Hold、Arc 等长条对象有值。</summary>
    public int? EndTiming { get; set; }

    /// <summary>逻辑父对象；ArcTap 指向父 Arc。</summary>
    public long? ParentId { get; set; }

    /// <summary>所属 TimingGroup；顶层对象为空。</summary>
    public long? TimingGroupId { get; set; }

    /// <summary>类型专属字段。</summary>
    public JsonElement Data { get; set; }
}

/// <summary>选择集中的物件身份与内容。</summary>
public sealed class SelectionSnapshot
{
    /// <summary>加载期间不发布中间谱面。</summary>
    public bool Loading { get; set; }

    /// <summary>是否加载了完整谱面。</summary>
    public bool ChartLoaded { get; set; }

    /// <summary>谱面会话身份。</summary>
    public string ChartId { get; set; } = "";

    /// <summary>当前谱面修改版本。</summary>
    public long Revision { get; set; }

    /// <summary>当前 aff 路径。</summary>
    public string? AffPath { get; set; }

    /// <summary>当前难度编号。</summary>
    public int Difficulty { get; set; } = -1;

    /// <summary>选中物件的稳定 ID，顺序与 A+ 选择集一致。</summary>
    public List<long> Ids { get; set; } = new();

    /// <summary>选中物件的完整内容。</summary>
    public List<AffObjectDto> Objects { get; set; } = new();
}

/// <summary><c>objects.get</c> 请求。</summary>
public sealed class GetObjectsRequest
{
    /// <summary>谱面会话身份。</summary>
    public string ChartId { get; set; } = "";

    /// <summary>要读取的稳定 ID。</summary>
    public List<long> Ids { get; set; } = new();
}

/// <summary><c>objects.get</c> 结果。</summary>
public sealed class GetObjectsResult
{
    /// <summary>谱面会话身份。</summary>
    public string ChartId { get; set; } = "";

    /// <summary>当前修改版本。</summary>
    public long Revision { get; set; }

    /// <summary>找到的物件。</summary>
    public List<AffObjectDto> Objects { get; set; } = new();

    /// <summary>不存在或已删除的 ID。</summary>
    public List<long> MissingIds { get; set; } = new();
}

/// <summary><c>objects.query</c> 的稳定排序游标。</summary>
public sealed class QueryCursor
{
    /// <summary>最后一条对象的排序时间；TimingGroup 使用 int.MinValue。</summary>
    public int Timing { get; set; }

    /// <summary>最后一条对象的类型排序值。</summary>
    public int KindRank { get; set; }

    /// <summary>最后一条对象的稳定 ID。</summary>
    public long Id { get; set; }
}

/// <summary><c>objects.query</c> 请求。</summary>
public sealed class QueryObjectsRequest
{
    /// <summary>谱面会话身份。</summary>
    public string ChartId { get; set; } = "";

    /// <summary>可选类型过滤。</summary>
    public List<string>? Kinds { get; set; }

    /// <summary>起始时间（含）。</summary>
    public int? TimingFrom { get; set; }

    /// <summary>结束时间（含）。</summary>
    public int? TimingTo { get; set; }

    /// <summary>只查询指定父对象的子物件。</summary>
    public long? ParentId { get; set; }

    /// <summary>批量读取多条父弧的子物件，不能与 ParentId 同时使用。</summary>
    public List<long>? ParentIds { get; set; }

    /// <summary>只查询指定 TimingGroup 中的物件。</summary>
    public long? TimingGroupId { get; set; }

    /// <summary>本次最多返回多少条。</summary>
    public int Limit { get; set; } = 2000;

    /// <summary>从该游标之后继续读取。</summary>
    public QueryCursor? After { get; set; }
}

/// <summary><c>objects.query</c> 结果。</summary>
public sealed class QueryObjectsResult
{
    /// <summary>谱面会话身份。</summary>
    public string ChartId { get; set; } = "";

    /// <summary>当前修改版本。</summary>
    public long Revision { get; set; }

    /// <summary>本页对象。</summary>
    public List<AffObjectDto> Objects { get; set; } = new();

    /// <summary>下一页游标；没有更多对象时为空。</summary>
    public QueryCursor? Next { get; set; }
}

/// <summary><c>grid.beatlines</c> 请求。</summary>
public sealed class BeatlineRequest
{
    /// <summary>谱面会话身份。</summary>
    public string ChartId { get; set; } = "";

    /// <summary>
    /// 为 true 时使用编辑器中当前选中的 timing group；
    /// 否则使用 <see cref="TimingGroupId"/>，为空表示默认组。
    /// </summary>
    public bool Current { get; set; }

    /// <summary>要计算细分的时间组；<c>null</c> 表示默认组。</summary>
    public long? TimingGroupId { get; set; }
}

/// <summary>一个节拍细分位置。</summary>
public sealed class BeatlineMarkerDto
{
    /// <summary>毫秒时间戳。</summary>
    public int Timing { get; set; }

    /// <summary>0 为主拍，数字越大表示越细的辅助线。</summary>
    public int Importance { get; set; }
}

/// <summary><c>grid.beatlines</c> 结果。</summary>
public sealed class BeatlineResult
{
    /// <summary>用于对照导览当前时间组。</summary>
    public string ScrollGroup { get; set; } = "";
    /// <summary>谱面会话身份。</summary>
    public string ChartId { get; set; } = "";

    /// <summary>当前修改版本。</summary>
    public long Revision { get; set; }

    /// <summary>实际使用的时间组；默认组为空。</summary>
    public long? TimingGroupId { get; set; }

    /// <summary>当前“节拍细分”密度。</summary>
    public double Density { get; set; }

    /// <summary>曲长（毫秒）。</summary>
    public int ChartLength { get; set; }

    /// <summary>按时间升序排列的细分位置。</summary>
    public List<BeatlineMarkerDto> Markers { get; set; } = new();
}

/// <summary><c>selection.set</c> 请求。</summary>
public sealed class SelectionSetRequest
{
    /// <summary>选择计算所依据的版本。</summary>
    public long BaseRevision { get; set; }

    /// <summary>按原选择计算时，由宿主在替换前核对。</summary>
    public List<long>? ExpectedIds { get; set; }

    /// <summary>谱面会话身份。</summary>
    public string ChartId { get; set; } = "";

    /// <summary>要选中的稳定 ID；未列出的物件会被取消选择。</summary>
    public List<long> Ids { get; set; } = new();
}

/// <summary><c>selection.set</c> 结果。</summary>
public sealed class SelectionSetResult
{
    /// <summary>谱面会话身份。</summary>
    public string ChartId { get; set; } = "";

    /// <summary>当前修改版本。</summary>
    public long Revision { get; set; }

    /// <summary>实际选中的稳定 ID。</summary>
    public List<long> SelectionIds { get; set; } = new();
}

/// <summary>事务完成后如何设置 A+ 选择集。</summary>
public sealed class SelectionPolicyDto
{
    /// <summary><c>preserve</c>、<c>selectCreated</c> 或 <c>explicit</c>。</summary>
    public string Mode { get; set; } = "preserve";

    /// <summary><c>explicit</c> 模式下要选中的稳定 ID。</summary>
    public List<long>? Ids { get; set; }
}

/// <summary>增删改事务中的一个操作。</summary>
public sealed class EditOperationDto
{
    /// <summary><c>create</c>、<c>update</c>、<c>delete</c> 或 <c>move</c>。</summary>
    public string Op { get; set; } = "";

    /// <summary>已存在对象的目标 ID。</summary>
    public long? Id { get; set; }

    /// <summary>事务内临时引用，用于创建和被其他新对象引用。</summary>
    public string? ClientRef { get; set; }

    /// <summary>更新时要求的目标类型。</summary>
    public string? ExpectedKind { get; set; }

    /// <summary>创建时的对象类型。</summary>
    public string? Kind { get; set; }

    /// <summary>创建时的起始时间。</summary>
    public int? Timing { get; set; }

    /// <summary>创建时的结束时间。</summary>
    public int? EndTiming { get; set; }

    /// <summary>创建或移动时的父对象 ID。</summary>
    public long? ParentId { get; set; }

    /// <summary>创建或移动时的父对象临时引用。</summary>
    public string? ParentRef { get; set; }

    /// <summary>创建或移动时的 TimingGroup ID。</summary>
    public long? TimingGroupId { get; set; }

    /// <summary>创建或移动时的 TimingGroup 临时引用。</summary>
    public string? TimingGroupRef { get; set; }

    /// <summary>创建时的类型专属字段。</summary>
    public JsonElement? Data { get; set; }

    /// <summary>更新时的字段补丁。</summary>
    public JsonElement? Changes { get; set; }

    /// <summary>删除父对象时是否级联删除子对象。</summary>
    public bool? Cascade { get; set; }

    /// <summary>构造一个更新操作。</summary>
    public static EditOperationDto Update(long id, string expectedKind, object changes) => new()
    {
        Op = "update",
        Id = id,
        ExpectedKind = expectedKind,
        Changes = JsonSerializer.SerializeToElement(changes, Ao.Bridge.Wire.Options)
    };

    /// <summary>构造一个删除操作。</summary>
    public static EditOperationDto Delete(long id, bool cascade = false) => new()
    {
        Op = "delete",
        Id = id,
        Cascade = cascade
    };

    /// <summary>构造一个创建操作。</summary>
    public static EditOperationDto Create(
        string clientRef,
        string kind,
        int? timing,
        int? endTiming,
        object data,
        long? parentId = null,
        string? parentRef = null,
        long? timingGroupId = null,
        string? timingGroupRef = null) => new()
    {
        Op = "create",
        ClientRef = clientRef,
        Kind = kind,
        Timing = timing,
        EndTiming = endTiming,
        ParentId = parentId,
        ParentRef = parentRef,
        TimingGroupId = timingGroupId,
        TimingGroupRef = timingGroupRef,
        Data = JsonSerializer.SerializeToElement(data, Ao.Bridge.Wire.Options)
    };

    /// <summary>构造一个移动/重挂操作。</summary>
    public static EditOperationDto Move(
        long id,
        long? parentId = null,
        string? parentRef = null,
        long? timingGroupId = null,
        string? timingGroupRef = null) => new()
    {
        Op = "move",
        Id = id,
        ParentId = parentId,
        ParentRef = parentRef,
        TimingGroupId = timingGroupId,
        TimingGroupRef = timingGroupRef
    };
}

/// <summary>一次原子编辑请求。</summary>
public sealed class EditTransactionRequest
{
    /// <summary>鼠标切分请求标识；提交前确认本轮操作未被取消。</summary>
    public string? PointerRequestId { get; set; }
    /// <summary>谱面会话身份。</summary>
    public string ChartId { get; set; } = "";

    /// <summary>读取时看到的修改版本。</summary>
    public long BaseRevision { get; set; }

    /// <summary>幂等键，重试相同事务时不应重复应用。</summary>
    public string TransactionId { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>事务完成后的选择集策略。</summary>
    public SelectionPolicyDto Selection { get; set; } = new();

    /// <summary>按顺序执行的操作。</summary>
    public List<EditOperationDto> Operations { get; set; } = new();
}

/// <summary>创建操作返回的临时引用映射。</summary>
public sealed class CreatedObject
{
    /// <summary>客户端事务内临时引用。</summary>
    public string ClientRef { get; set; } = "";

    /// <summary>A+ 分配的稳定 ID。</summary>
    public long Id { get; set; }
}

/// <summary>查询回执只读取既有执行结果，不重新发送写入。</summary>
public sealed class TransactionStatus<T> : BridgeFailure
{
    /// <summary>所属谱面。</summary>
    public required string ChartId { get; init; }
    /// <summary>原事务编号。</summary>
    public required string TransactionId { get; init; }
    /// <summary>事务状态。</summary>
    public required TransactionState State { get; init; }
    /// <summary>提交后的操作结果。</summary>
    public T? Result { get; init; }

    /// <summary>仅采信含完整结果的提交或含明确错误码的拒绝。断线重连和在线查询共用。</summary>
    public TransactionState ConfirmedState =>
        State == Ao.Bridge.TransactionState.Committed && ErrorCode == null &&
        Result is not (null or JsonElement { ValueKind: JsonValueKind.Undefined or JsonValueKind.Null })
            ? Ao.Bridge.TransactionState.Committed
            : IsDefiniteRejection(State) ? Ao.Bridge.TransactionState.Rejected : Ao.Bridge.TransactionState.Unknown;
}

/// <summary>事务结果。</summary>
public sealed class EditTransactionResult
{
    /// <summary>已提交，但插件未能生成完整的变更列表。</summary>
    public bool RefreshRequired { get; set; }

    /// <summary>谱面会话身份。</summary>
    public string ChartId { get; set; } = "";

    /// <summary>事务完成后的修改版本。</summary>
    public long Revision { get; set; }

    /// <summary>新建对象及 ID。</summary>
    public List<CreatedObject> Created { get; set; } = new();

    /// <summary>新建或更新的完整对象。</summary>
    public List<AffObjectDto> Upserted { get; set; } = new();

    /// <summary>删除的对象 ID，包括级联删除。</summary>
    public List<long> DeletedIds { get; set; } = new();

    /// <summary>事务完成后的选择集 ID。</summary>
    public List<long> SelectionIds { get; set; } = new();
}

/// <summary>谱面变化通知；客户端可据此增量更新或完整刷新。</summary>
public sealed class ChartDelta
{
    /// <summary>谱面会话身份。</summary>
    public string ChartId { get; set; } = "";

    /// <summary>变化前版本。</summary>
    public long FromRevision { get; set; }

    /// <summary>变化后版本。</summary>
    public long ToRevision { get; set; }

    /// <summary>新增或更新的对象；可能为空。</summary>
    public List<AffObjectDto> Upserted { get; set; } = new();

    /// <summary>删除的对象 ID。</summary>
    public List<long> RemovedIds { get; set; } = new();

    /// <summary>当前选择集。</summary>
    public List<long> SelectionIds { get; set; } = new();

    /// <summary>为 true 时客户端应重新查询谱面，而不是信任增量。</summary>
    public bool FullRefresh { get; set; }
}

/// <summary><c>chart.reloaded</c> 事件：A+ 换了谱面或重新载入了同一份谱面。</summary>
public sealed class ChartReloaded
{
    /// <summary>新的谱面会话身份。</summary>
    public string ChartId { get; set; } = "";

    /// <summary>新的修改版本。</summary>
    public long Revision { get; set; }

    /// <summary>当前 aff 路径。</summary>
    public string? AffPath { get; set; }

    /// <summary>当前难度编号。</summary>
    public int Difficulty { get; set; } = -1;
}

/// <summary><c>chart.open</c> 请求：让 A+ 打开指定文件夹下的某个难度谱面。</summary>
/// <remarks>
/// A+ 的谱面文件名固定为难度编号（<c>0.aff</c>–<c>4.aff</c>），
/// 因此只传文件夹与难度，不传任意路径。
/// </remarks>
public sealed class OpenChartRequest
{
    /// <summary>从 SLST 读取的基准 BPM，仅在工程未设置时填充。</summary>
    public float? BaseBpm { get; set; }

    /// <summary>用户明确同意替换的原值，若工程已变更则保留。</summary>
    public float? ReplaceBpm { get; set; }

    /// <summary>确认替换时的音频来源。</summary>
    public bool SeparateAudio { get; set; }

    /// <summary>发起打开请求时的宿主谱面身份，即使未加载也有代号。</summary>
    public string ChartId { get; set; } = "";

    /// <summary>谱面文件夹（包含 <c>0.aff</c> 等文件与音频）。</summary>
    public string Folder { get; set; } = "";

    /// <summary>难度编号，0–4。</summary>
    public int Difficulty { get; set; } = -1;
}

/// <summary><c>chart.open</c> 结果：请求已被 A+ 接受并开始加载。</summary>
/// <remarks>加载在 A+ 的协程中完成，完成（或失败）通过 <c>chart.reloaded</c> /
/// <c>chart.open.failed</c> 事件通知。</remarks>
public sealed class OpenChartResult
{
    /// <summary>当前桥接是否支持从 SLST 补齐 BPM。</summary>
    public bool SupportsBaseBpm { get; set; }

    /// <summary>是否正在异步加载。</summary>
    public bool Loading { get; set; }

    /// <summary>是否已开始加载。</summary>
    public bool Accepted { get; set; }

    /// <summary>A+ 实际使用的谱面文件夹。</summary>
    public string? Folder { get; set; }

    /// <summary>A+ 实际使用的难度编号。</summary>
    public int Difficulty { get; set; } = -1;

    /// <summary>目标 aff 文件的完整路径。</summary>
    public string? AffPath { get; set; }
}

/// <summary><c>clipboard.copy</c> / <c>clipboard.cut</c> / <c>clipboard.paste</c> 的结果。</summary>
public sealed class ClipboardResult
{
    /// <summary>本次拷贝/剪切/粘贴涉及的顶层物件数量。</summary>
    public int Count { get; set; }

    /// <summary>粘贴使用的基准时间（毫秒）；拷贝/剪切时为 0。</summary>
    public int Timing { get; set; }
}

/// <summary><c>clipboard.configure</c> 请求：设置插件侧的粘贴偏好。</summary>
public sealed class ClipboardConfigureRequest
{
    /// <summary>模式：<c>native</c>（A+ 原版）或 <c>clipboard</c>（AO 剪贴板）。</summary>
    public string Mode { get; set; } = "native";
}

/// <summary>一条编辑快捷键绑定。</summary>
public sealed class ShortcutBindingDto
{
    /// <summary>动作标识，对应 <c>EditShortcutCatalog</c>。</summary>
    public string Action { get; set; } = "";

    /// <summary>Unity Input System 的 Key 枚举名，例如 <c>LeftArrow</c>。</summary>
    public string Key { get; set; } = "";

    /// <summary>是否需要 Ctrl。</summary>
    public bool Ctrl { get; set; }

    /// <summary>是否需要 Shift。</summary>
    public bool Shift { get; set; }

    /// <summary>是否需要 Alt。</summary>
    public bool Alt { get; set; }
}

/// <summary><c>shortcuts.configure</c> 请求：把 AO 的编辑快捷键推送给插件。</summary>
public sealed class ConfigureShortcutsRequest
{
    /// <summary>插件的显示语言标识，不改变动作标识和按键绑定。</summary>
    public string UiLanguage { get; set; } = "zh-Hans";

    /// <summary>绑定列表；空列表表示不拦截任何按键。</summary>
    public List<ShortcutBindingDto> Bindings { get; set; } = new();
}

/// <summary><c>shortcut.invoked</c> 事件：A+ 前台按下了某个编辑快捷键。</summary>
public sealed class ShortcutInvokedEvent
{
    /// <summary>动作标识。</summary>
    public string Action { get; set; } = "";
}

/// <summary><c>chart.open.failed</c> 事件：A+ 没能加载请求的谱面。</summary>
public sealed class ChartOpenFailed : BridgeFailure
{
    /// <summary>请求的谱面文件夹。</summary>
    public string? Folder { get; set; }

    /// <summary>请求的难度编号。</summary>
    public int Difficulty { get; set; } = -1;
}

/// <summary>读取类型专属字段的辅助方法。</summary>
public static class AffObjectData
{
    /// <summary>读取一个整数属性；缺失时返回回退值。</summary>
    public static int GetInt(this AffObjectDto obj, string name, int fallback = 0)
    {
        if (TryGetProperty(obj.Data, name, out JsonElement value) && value.TryGetInt32(out int result)) return result;
        return fallback;
    }

    /// <summary>读取一个浮点属性；缺失时返回回退值。</summary>
    public static double GetDouble(this AffObjectDto obj, string name, double fallback = 0)
    {
        if (TryGetProperty(obj.Data, name, out JsonElement value) && value.TryGetDouble(out double result)) return result;
        return fallback;
    }

    /// <summary>读取一个字符串属性；缺失时返回回退值。</summary>
    public static string? GetString(this AffObjectDto obj, string name)
    {
        if (TryGetProperty(obj.Data, name, out JsonElement value) && value.ValueKind == JsonValueKind.String)
        {
            return value.GetString();
        }

        return null;
    }

    /// <summary>判断对象是否可参与 Arc 变换，并返回其 Arc 快照。</summary>
    public static ArcObjectData? AsArc(this AffObjectDto obj)
    {
        if (obj.Kind != "arc" || obj.Timing is not int timing || obj.EndTiming is not int endTiming) return null;

        return new ArcObjectData(
            obj.Id,
            timing,
            endTiming,
            obj.GetDouble("XStart"),
            obj.GetDouble("YStart"),
            obj.GetDouble("XEnd"),
            obj.GetDouble("YEnd"),
            obj.GetString("CurveType") ?? "s",
            obj.GetInt("Color"),
            obj.GetString("Effect") ?? "none",
            obj.GetString("LineType") ?? "false",
            TryGetProperty(obj.Data, "Smoothness", out JsonElement smoothness) && smoothness.ValueKind == JsonValueKind.Number
                ? smoothness.GetDouble()
                : null,
            obj.TimingGroupId);
    }

    private static bool TryGetProperty(JsonElement data, string name, out JsonElement value)
    {
        if (data.ValueKind == JsonValueKind.Object)
        {
            if (data.TryGetProperty(name, out value)) return true;
            foreach (JsonProperty property in data.EnumerateObject())
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }
}

/// <summary>AO 业务层使用的 Arc 值快照。</summary>
public sealed record ArcObjectData(
    long Id,
    int Timing,
    int EndTiming,
    double XStart,
    double YStart,
    double XEnd,
    double YEnd,
    string CurveType,
    int Color,
    string Effect,
    string LineType,
    double? Smoothness,
    long? TimingGroupId = null);
