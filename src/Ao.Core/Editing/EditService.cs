using Ao.Bridge.V6;
using Ao.Core.Session;
using Ao.Core.Transforms;
using BridgeException = Ao.Bridge.BridgeException;

namespace Ao.Core.Editing;

/// <summary>
/// “编辑”面板的业务入口。
/// </summary>
/// <remarks>
/// 界面只负责收集参数；所有选取、几何计算和 A+ 事务都集中在这里。
/// 所有操作都通过 A+ 的命令栈执行，因此可以整体撤销。
/// </remarks>
public sealed class EditService
{
    /// <summary>平移 X 参数键。</summary>
    public const string TranslateXKey = "x";

    /// <summary>平移 Y 参数键。</summary>
    public const string TranslateYKey = "y";

    /// <summary>时间缩放倍率参数键。</summary>
    public const string ScaleFactorKey = "factor";

    /// <summary>时间缩放中心参数键；负值表示使用选中 Arc 的最早起点。</summary>
    public const string ScaleCenterKey = "center";

    /// <summary>按时间切分的间隔参数键。</summary>
    public const string IntervalKey = "interval";

    /// <summary>按份数切分的份数参数键。</summary>
    public const string PartsKey = "parts";

    private readonly ArcadeSession _session;

    /// <summary>创建编辑服务。</summary>
    /// <param name="session">与 A+ 的会话。</param>
    public EditService(ArcadeSession session)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
    }

    /// <summary>应用平移或时间缩放。</summary>
    public async Task<EditOutcome> ApplyTransformAsync(
        TransformEditKind kind,
        IReadOnlyDictionary<string, double> parameters,
        CancellationToken ct)
    {
        EditSnapshot snapshot = await _session.CaptureEditAsync(ct).ConfigureAwait(false);
        IReadOnlyList<AffObjectDto> selection = snapshot.Objects;
        List<ArcObjectData> arcs = selection
            .Select(note => note.AsArc())
            .Where(arc => arc != null)
            .Select(arc => arc!)
            .ToList();

        if (arcs.Count == 0) return EditOutcome.Fail(EditErrorCode.NoArcSelected);

        if (kind == TransformEditKind.Translate)
        {
            double dx = parameters.TryGetValue(TranslateXKey, out double x) ? x : 0d;
            double dy = parameters.TryGetValue(TranslateYKey, out double y) ? y : 0d;
            var outputs = arcs.Select(arc => new ArcTransformOutput(
                arc.Id,
                arc.Timing,
                arc.EndTiming,
                arc.XStart + dx,
                arc.YStart + dy,
                arc.XEnd + dx,
                arc.YEnd + dy)).ToList();

            return await _session.ApplyArcValuesAsync(snapshot, outputs, ct).ConfigureAwait(false);
        }

        double factor = parameters.TryGetValue(ScaleFactorKey, out double value) ? value : 1d;
        if (factor <= 0 || double.IsNaN(factor) || double.IsInfinity(factor))
        {
            return EditOutcome.Fail(EditErrorCode.InvalidScaleFactor);
        }

        int defaultCenter = arcs.Min(arc => arc.Timing);
        if (parameters.TryGetValue(ScaleCenterKey, out double centerValue) &&
            (!double.IsFinite(centerValue) || centerValue > int.MaxValue))
            return EditOutcome.Fail(EditErrorCode.InvalidScaleCenter);
        int center = parameters.ContainsKey(ScaleCenterKey) && centerValue >= 0
            ? (int)Math.Round(centerValue, MidpointRounding.AwayFromZero)
            : defaultCenter;

        var children = await ReadChildrenAsync(snapshot, arcs.Select(arc => arc.Id), ct).ConfigureAwait(false);
        var operations = new List<EditOperationDto>();
        int applied = 0;
        foreach (ArcObjectData arc in arcs)
        {
            snapshot.Session.Ended.ThrowIfCancellationRequested();
            int newTiming = ScaleTiming(arc.Timing, center, factor);
            int newEndTiming = ScaleTiming(arc.EndTiming, center, factor);
            newTiming = Math.Max(0, newTiming);
            // 零时长有谱面含义，例如 A+ 用它表示可变宽度的 ArcTap。
            if (arc.EndTiming < arc.Timing || (newTiming == int.MaxValue && arc.EndTiming > arc.Timing))
                return EditOutcome.Fail(EditErrorCode.InvalidTimeRange);
            newEndTiming = arc.EndTiming == arc.Timing ? newTiming : Math.Max(newTiming + 1, newEndTiming);

            operations.Add(EditOperationDto.Update(
                arc.Id,
                "arc",
                new { Timing = newTiming, EndTiming = newEndTiming }));

            foreach (AffObjectDto arctap in children[arc.Id])
            {
                if (arctap.Timing is not int timing) throw new EditValidationException(new(EditErrorCode.MissingArcTapTime, arctap.Id));
                int newTimingForTap = Math.Clamp(ScaleTiming(timing, center, factor), newTiming, newEndTiming);
                operations.Add(EditOperationDto.Update(
                    arctap.Id,
                    "arctap",
                    new { Timing = newTimingForTap }));
            }

            applied++;
        }

        await _session.ApplyTransactionAsync(snapshot, new EditTransactionRequest
        {
            TransactionId = Guid.NewGuid().ToString("N"),
            Selection = new SelectionPolicyDto { Mode = "preserve" },
            Operations = operations
        }, ct).ConfigureAwait(false);

        return new EditOutcome(arcs.Count, applied, 0);
    }

    /// <summary>按节拍细分、固定间隔或份数切分选中的 Arc。</summary>
    public async Task<EditOutcome> ApplySplitAsync(
        SplitEditKind kind,
        IReadOnlyDictionary<string, double> parameters,
        CancellationToken ct)
    {
        EditSnapshot snapshot = await _session.CaptureEditAsync(ct).ConfigureAwait(false);
        IReadOnlyList<AffObjectDto> selection = snapshot.Objects;
        List<ArcObjectData> arcs = selection
            .Select(note => note.AsArc())
            .Where(arc => arc != null)
            .Select(arc => arc!)
            .ToList();

        if (arcs.Count == 0) return EditOutcome.Fail(EditErrorCode.NoSplittableArcs);

        int interval = parameters.TryGetValue(IntervalKey, out double intervalValue)
            ? (int)Math.Round(intervalValue, MidpointRounding.AwayFromZero)
            : 1;
        int parts = parameters.TryGetValue(PartsKey, out double partsValue)
            ? (int)Math.Round(partsValue, MidpointRounding.AwayFromZero)
            : 2;
        if (kind == SplitEditKind.ByInterval && interval < 1) return EditOutcome.Fail(EditErrorCode.InvalidInterval);
        if (kind == SplitEditKind.ByParts && parts < 2) return EditOutcome.Fail(EditErrorCode.InvalidParts);

        int[]? beatTimings = null;
        if (kind == SplitEditKind.BeatSubdivision)
        {
            var grid = await _session.GetBeatlinesAsync(snapshot, null, true, ct).ConfigureAwait(false);
            beatTimings = grid.Markers.Select(marker => marker.Timing).Distinct().Order().ToArray();
        }

        var operations = new List<EditOperationDto>();
        int applied = 0;
        int created = 0;
        var sources = selection.ToDictionary(note => note.Id);
        var children = await ReadChildrenAsync(snapshot,
            arcs.Where(a => a.EndTiming > a.Timing).Select(a => a.Id), ct).ConfigureAwait(false);

        foreach (ArcObjectData arc in arcs)
        {
            snapshot.Session.Ended.ThrowIfCancellationRequested();
            if (arc.EndTiming <= arc.Timing) continue;
            IReadOnlyList<int> cutTimings;
            if (kind == SplitEditKind.BeatSubdivision)
            {
                cutTimings = Interior(beatTimings!, arc.Timing, arc.EndTiming);
            }
            else if (kind == SplitEditKind.ByInterval)
            {
                var cuts = new List<int>();
                for (long timing = (long)arc.Timing + interval; timing < arc.EndTiming; timing += interval)
                {
                    cuts.Add((int)timing);
                }
                cutTimings = cuts;
            }
            else
            {
                long duration = (long)arc.EndTiming - arc.Timing;
                if (parts > duration)
                {
                    return EditOutcome.Fail(EditErrorCode.ArcTooShort, arc.Id, duration, parts);
                }
                var cuts = new List<int>(parts - 1);
                for (int i = 1; i < parts; i++)
                {
                    cuts.Add(arc.Timing + (int)Math.Round(
                        (double)duration * i / parts,
                        MidpointRounding.AwayFromZero));
                }
                cutTimings = cuts;
            }

            IReadOnlyList<ArcSplitSegment> segments = ArcGeometry.SplitAt(arc, cutTimings);
            if (segments.Count <= 1) continue;

            AffObjectDto source = sources[arc.Id];
            AddArcSplitOperations(source, arc, segments, operations, children[arc.Id]);
            created += segments.Count;
            applied++;
        }

        if (applied == 0) return EditOutcome.Fail(EditErrorCode.NoSplitPoint);

        await _session.ApplyTransactionAsync(snapshot, new EditTransactionRequest
        {
            TransactionId = Guid.NewGuid().ToString("N"),
            Selection = new SelectionPolicyDto { Mode = "selectCreatedArcs" },
            Operations = operations
        }, ct).ConfigureAwait(false);

        return new EditOutcome(arcs.Count, applied, created);
    }

    private async Task<ILookup<long, AffObjectDto>> ReadChildrenAsync(
        EditSnapshot snapshot, IEnumerable<long> parents, CancellationToken ct)
    {
        var children = new List<AffObjectDto>();
        var ids = new HashSet<long>();
        foreach (var batch in parents.Distinct().Chunk(1024))
        {
            var expected = batch.ToHashSet();
            var request = new QueryObjectsRequest
            {
                ParentIds = batch.ToList(),
                Kinds = new List<string> { "arctap" }, Limit = 10000
            };
            (int Timing, long Id)? previous = null;
            do
            {
                QueryObjectsResult page = await _session.QueryObjectsAsync(snapshot, request, ct).ConfigureAwait(false);
                foreach (AffObjectDto child in page.Objects)
                {
                    if (child.Kind != "arctap" || child.ParentId is not long parent || !expected.Contains(parent) ||
                        child.Timing is not int time || !ids.Add(child.Id) ||
                        previous.HasValue && (time, child.Id).CompareTo(previous.Value) <= 0)
                        throw new EditValidationException(new(EditErrorCode.InvalidChildSnapshot));
                    previous = (time, child.Id);
                    children.Add(child);
                }
                if (page.Next is { } next && (page.Objects.Count == 0 || previous != (next.Timing, next.Id)))
                    throw new EditValidationException(new(EditErrorCode.IncompleteChildPage));
                request.After = page.Next;
            } while (request.After != null);
        }

        return children.ToLookup(child => child.ParentId!.Value);
    }

    private static void AddArcSplitOperations(
        AffObjectDto source, ArcObjectData arc, IReadOnlyList<ArcSplitSegment> segments,
        List<EditOperationDto> operations, IEnumerable<AffObjectDto> children)
    {
        var segmentRefs = new List<string>(segments.Count);
        for (int i = 0; i < segments.Count; i++)
        {
            ArcSplitSegment segment = segments[i];
            string reference = $"arc-{arc.Id}-{i}";
            segmentRefs.Add(reference);
            operations.Add(EditOperationDto.Create(
                reference,
                "arc",
                segment.Timing,
                segment.EndTiming,
                new
                {
                    segment.XStart,
                    segment.YStart,
                    segment.XEnd,
                    segment.YEnd,
                    CurveType = "s",
                    arc.Color,
                    Effect = i == 0 ? arc.Effect : "none",
                    arc.LineType,
                    arc.Smoothness
                },
                timingGroupId: source.TimingGroupId));
        }

        foreach (AffObjectDto arctap in children)
        {
            if (arctap.Timing is not int timing)
            {
                throw new EditValidationException(new(EditErrorCode.MissingArcTapTime, arctap.Id));
            }

            int index = FindSegment(segments, timing);
            if (index < 0)
            {
                throw new EditValidationException(new(EditErrorCode.ArcTapOutsideParent, arctap.Id, arc.Id));
            }

            operations.Add(EditOperationDto.Create(
                $"arctap-{arctap.Id}",
                "arctap",
                timing,
                null,
                new { },
                parentRef: segmentRefs[index]));
        }

        operations.Add(EditOperationDto.Delete(arc.Id, cascade: true));
    }

    /// <summary>基于原始选择快照，一次切分所有指定时间，支持 Arc 和 Hold。</summary>
    public async Task<EditOutcome> ApplyPointerSplitAsync(PointerSplitRequest request, CancellationToken ct)
    {
        SelectionSnapshot frozen = request.Snapshot;
        if (!_session.CanEdit || frozen.ChartId != _session.ChartId || frozen.Revision < _session.Revision)
            return EditOutcome.Fail(EditErrorCode.PointerSnapshotExpired);
        EditSnapshot current = await _session.CaptureEditAsync(ct).ConfigureAwait(false);
        if (frozen.ChartId != current.ChartId || frozen.Revision != current.Revision)
            return EditOutcome.Fail(EditErrorCode.PointerSnapshotExpired);
        EditSnapshot snapshot = current with { Objects = frozen.Objects.ToArray() };

        int[] timings = request.Timings.Distinct().OrderBy(t => t).ToArray();
        var operations = new List<EditOperationDto>();
        var children = await ReadChildrenAsync(snapshot,
            snapshot.Objects.Where(o => o.Kind == "arc" && o.Timing is int start && o.EndTiming is int end &&
                Interior(timings, start, end).Count > 0).Select(o => o.Id), ct).ConfigureAwait(false);
        int applied = 0, created = 0;
        foreach (AffObjectDto source in snapshot.Objects)
        {
            if (source.Kind is not ("arc" or "hold") ||
                source.Timing is not int start || source.EndTiming is not int end || end <= start) continue;
            int[] cuts = Interior(timings, start, end).ToArray();
            if (cuts.Length == 0) continue;

            if (source.Kind == "arc")
            {
                ArcObjectData arc = source.AsArc()!;
                // 全部切点始终从原始曲线采样，禁止按新生成的直线段迭代计算。
                IReadOnlyList<ArcSplitSegment> segments = ArcGeometry.SplitAt(arc, cuts);
                AddArcSplitOperations(source, arc, segments, operations, children[arc.Id]);
                created += segments.Count;
            }
            else
            {
                int[] boundaries = new[] { start }.Concat(cuts).Append(end).ToArray();
                for (int i = 1; i < boundaries.Length; i++)
                    operations.Add(EditOperationDto.Create($"hold-{source.Id}-{i}", "hold",
                        boundaries[i - 1], boundaries[i], source.Data, timingGroupId: source.TimingGroupId));
                operations.Add(EditOperationDto.Delete(source.Id));
                created += boundaries.Length - 1;
            }
            applied++;
        }

        if (applied == 0) return EditOutcome.Fail(EditErrorCode.NoCrossingNotes);
        await _session.ApplyTransactionAsync(snapshot, new EditTransactionRequest
        {
            PointerRequestId = request.RequestId,
            Selection = new SelectionPolicyDto { Mode = "selectCreatedLongNotes" },
            Operations = operations
        }, ct).ConfigureAwait(false);
        return new EditOutcome(snapshot.Objects.Count, applied, created);
    }

    /// <summary>把选中 Arc 的端点吸附到基准组。</summary>
    public async Task<EditOutcome> ApplyDockAsync(DockRequest request, CancellationToken ct)
    {
        EditSnapshot snapshot = await _session.CaptureEditAsync(ct).ConfigureAwait(false);
        IReadOnlyList<AffObjectDto> selection = snapshot.Objects;
        List<ArcObjectData> arcs = selection
            .Select(note => note.AsArc())
            .Where(arc => arc != null)
            .Select(arc => arc!)
            .ToList();
        if (arcs.Count == 0) return EditOutcome.Fail(EditErrorCode.NoDockableArcs);

        if (request.References.Count == 0) return EditOutcome.Fail(EditErrorCode.MissingReference);
        if (request.Kind == DockEditKind.Dual && request.References.Count < 2)
        {
            return EditOutcome.Fail(EditErrorCode.MissingSecondReference);
        }

        var groups = new List<IReadOnlyList<ArcObjectData>>(request.References.Count);
        foreach (DockReferenceGroup reference in request.References)
        {
            if (reference.ChartId != snapshot.ChartId) return EditOutcome.Fail(EditErrorCode.ReferenceChartChanged);
            IReadOnlyList<ArcObjectData> refreshed = await RefreshReferenceAsync(snapshot, reference, ct)
                .ConfigureAwait(false);
            groups.Add(refreshed);
        }

        var outputs = new List<ArcTransformOutput>(arcs.Count);
        if (request.Kind == DockEditKind.Single)
        {
            if (request.Endpoints == ArcEndpoint.None)
            {
                return EditOutcome.Fail(EditErrorCode.NoEndpoint);
            }

            IReadOnlyList<ArcObjectData> reference = groups[0];
            foreach (ArcObjectData arc in arcs)
            {
                ArcPoint start = SampleReferencePath(reference, arc.Timing);
                ArcPoint end = SampleReferencePath(reference, arc.EndTiming);
                bool dockStart = (request.Endpoints & ArcEndpoint.Start) != 0;
                bool dockEnd = (request.Endpoints & ArcEndpoint.End) != 0;
                outputs.Add(new ArcTransformOutput(
                    arc.Id,
                    arc.Timing,
                    arc.EndTiming,
                    dockStart ? start.X : arc.XStart,
                    dockStart ? start.Y : arc.YStart,
                    dockEnd ? end.X : arc.XEnd,
                    dockEnd ? end.Y : arc.YEnd));
            }
        }
        else
        {
            IReadOnlyList<ArcObjectData> first = groups[0];
            IReadOnlyList<ArcObjectData> second = groups[1];
            List<ArcObjectData> ordered = arcs.OrderBy(arc => arc.Timing).ThenBy(arc => arc.Id).ToList();
            for (int i = 0; i < ordered.Count; i++)
            {
                ArcObjectData arc = ordered[i];
                bool swap = request.CycleMode == DockCycleMode.PingPong && (i % 2 == 1);
                IReadOnlyList<ArcObjectData> startReference = swap ? second : first;
                IReadOnlyList<ArcObjectData> endReference = swap ? first : second;
                ArcPoint start = SampleReferencePath(startReference, arc.Timing);
                ArcPoint end = SampleReferencePath(endReference, arc.EndTiming);
                outputs.Add(new ArcTransformOutput(
                    arc.Id,
                    arc.Timing,
                    arc.EndTiming,
                    start.X,
                    start.Y,
                    end.X,
                    end.Y));
            }
        }

        return await _session.ApplyArcValuesAsync(snapshot, outputs, ct).ConfigureAwait(false);
    }

    /// <summary>从 A+ 当前选择新建一组基准物件。</summary>
    public async Task<DockReferenceGroup> CreateReferenceGroupAsync(string name, CancellationToken ct)
    {
        EditSnapshot snapshot = await _session.CaptureEditAsync(ct).ConfigureAwait(false);
        IReadOnlyList<AffObjectDto> selection = snapshot.Objects;
        List<ArcObjectData> arcs = selection
            .Select(note => note.AsArc())
            .Where(arc => arc != null)
            .Select(arc => arc!)
            .GroupBy(arc => arc.Id)
            .Select(group => group.First())
            .OrderBy(arc => arc.Timing)
            .ThenBy(arc => arc.Id)
            .ToList();

        if (arcs.Count == 0) throw new EditValidationException(new(EditErrorCode.NoArcSelected));
        EditError? error = ValidateReferenceGroup(arcs);
        if (error != null) throw new EditValidationException(error);

        return new DockReferenceGroup(
            snapshot.ChartId, name,
            arcs,
            arcs.Select(arc => arc.Id).ToList());
    }

    /// <summary>请求 A+ 选中一组基准物件。</summary>
    public async Task<IReadOnlyList<long>> SelectReferenceAsync(DockReferenceGroup group, CancellationToken ct)
    {
        if (group.ChartId != _session.CurrentChart?.ChartId) throw new BridgeException(Ao.Bridge.BridgeErrorCode.ChartChanged);
        EditSnapshot snapshot = await _session.CaptureEditAsync(ct).ConfigureAwait(false);
        await RefreshReferenceAsync(snapshot, group, ct).ConfigureAwait(false);
        return await _session.SelectObjectsAsync(snapshot, group.ObjectIds, ct).ConfigureAwait(false);
    }

    /// <summary>验证一组基准物件的时间与坐标连续性。</summary>
    /// <param name="arcs">按时间排序的基准 Arc。</param>
    /// <returns>错误码及相关物件编号；合法时返回 null。</returns>
    public static EditError? ValidateReferenceGroup(IReadOnlyList<ArcObjectData> arcs)
    {
        if (arcs.Count == 0) return new(EditErrorCode.EmptyReference);
        for (int i = 1; i < arcs.Count; i++)
        {
            ArcObjectData previous = arcs[i - 1];
            ArcObjectData current = arcs[i];
            if (current.Timing < previous.EndTiming)
            {
                return new(EditErrorCode.OverlappingReferences, previous.Id, current.Id);
            }

            if (current.Timing == previous.EndTiming &&
                (!NearlyEqual(previous.XEnd, current.XStart) ||
                 !NearlyEqual(previous.YEnd, current.YStart)))
            {
                return new(EditErrorCode.DiscontinuousReferences, previous.Id, current.Id);
            }
        }

        return null;
    }

    private async Task<IReadOnlyList<ArcObjectData>> RefreshReferenceAsync(
        EditSnapshot snapshot, DockReferenceGroup group,
        CancellationToken ct)
    {
        if (group.ChartId != snapshot.ChartId) throw new BridgeException(Ao.Bridge.BridgeErrorCode.ChartChanged);
        GetObjectsResult result = await _session.GetObjectsAsync(snapshot, group.ObjectIds, ct).ConfigureAwait(false);
        if (result.MissingIds.Count > 0 || !group.ObjectIds.ToHashSet().SetEquals(result.Objects.Select(o => o.Id)))
        {
            throw new EditValidationException(new(EditErrorCode.MissingReferenceObjects, group.Name));
        }

        List<ArcObjectData> arcs = result.Objects
            .Select(obj => obj.AsArc())
            .Where(arc => arc != null)
            .Select(arc => arc!)
            .OrderBy(arc => arc.Timing)
            .ThenBy(arc => arc.Id)
            .ToList();
        EditError? error = ValidateReferenceGroup(arcs);
        if (error != null) throw new EditValidationException(error);
        return arcs;
    }

    private static int ScaleTiming(int timing, int center, double factor)
    {
        double value = center + Math.Round(((double)timing - center) * factor, MidpointRounding.AwayFromZero);
        if (value > int.MaxValue || !double.IsFinite(value)) throw new EditValidationException(new(EditErrorCode.TimeOverflow));
        return (int)Math.Max(0, value);
    }

    private static ArraySegment<int> Interior(int[] sorted, int start, int end)
    {
        int first = Array.BinarySearch(sorted, start);
        int last = Array.BinarySearch(sorted, end);
        first = first < 0 ? ~first : first + 1;
        last = last < 0 ? ~last : last;
        return new ArraySegment<int>(sorted, first, Math.Max(0, last - first));
    }

    private static int FindSegment(IReadOnlyList<ArcSplitSegment> segments, int timing)
    {
        // 切点归入右段，只有最后一段包含终点。
        int left = 0, right = segments.Count - 1;
        while (left <= right)
        {
            int mid = left + (right - left) / 2;
            var segment = segments[mid];
            if (timing < segment.Timing) right = mid - 1;
            else if (timing > segment.EndTiming || (timing == segment.EndTiming && mid < segments.Count - 1))
                left = mid + 1;
            else return mid;
        }
        return -1;
    }

    private static ArcPoint SampleReferencePath(IReadOnlyList<ArcObjectData> arcs, int timing)
    {
        if (arcs.Count == 0) throw new EditValidationException(new(EditErrorCode.EmptyReference));
        if (timing <= arcs[0].Timing) return new ArcPoint(arcs[0].XStart, arcs[0].YStart);

        for (int i = 0; i < arcs.Count; i++)
        {
            ArcObjectData arc = arcs[i];
            if (timing >= arc.Timing && timing <= arc.EndTiming)
            {
                if (arc.EndTiming == arc.Timing) return new ArcPoint(arc.XStart, arc.YStart);
                double t = (double)(timing - arc.Timing) / (arc.EndTiming - arc.Timing);
                return new ArcPoint(
                    ArcGeometry.X(arc.XStart, arc.XEnd, t, arc.CurveType),
                    ArcGeometry.Y(arc.YStart, arc.YEnd, t, arc.CurveType));
            }

            if (i + 1 < arcs.Count && timing < arcs[i + 1].Timing)
            {
                ArcPoint previousEnd = new(arc.XEnd, arc.YEnd);
                ArcPoint nextStart = new(arcs[i + 1].XStart, arcs[i + 1].YStart);
                int previousDistance = timing - arc.EndTiming;
                int nextDistance = arcs[i + 1].Timing - timing;
                return previousDistance <= nextDistance ? previousEnd : nextStart;
            }
        }

        ArcObjectData last = arcs[^1];
        return new ArcPoint(last.XEnd, last.YEnd);
    }

    private static bool NearlyEqual(double a, double b) => Math.Abs(a - b) < 1e-6;
}
