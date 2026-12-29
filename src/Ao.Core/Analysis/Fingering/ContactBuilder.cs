using Ao.Bridge.V6;

namespace Ao.Core.Analysis.Fingering;

/// <summary>把快照中的可输入物件还原为按下到松开的动作，不使用 Combo 显示时间。</summary>
internal static class ContactBuilder
{
    internal static Contact[] Build(NavigationSnapshot snapshot, List<FingeringIssue> issues, CancellationToken ct)
    {
        var contacts = new List<Contact>();
        var arcs = new List<NavigationNote>();
        var seen = new HashSet<long>();
        ct.ThrowIfCancellationRequested();
        foreach (NavigationNote note in snapshot.Notes)
        {
            ct.ThrowIfCancellationRequested();
            if (note.NoInput || note is { Kind: "arc", LineType: "designant" }) continue;
            var key = new ContactKey(note.Id);
            if (!seen.Add(note.Id))
            {
                Invalid(key, note.Timing, Loc.Get("Fingering.DuplicateObjectIDSkippedDuplicate"));
                continue;
            }

            if (note.Kind is "tap" or "hold")
            {
                bool hold = note.Kind == "hold";
                if (note.Track is < 0 or > 5 || hold && note.EndTiming <= note.Timing)
                {
                    Invalid(key, note.Timing, Loc.Get("Fingering.InvalidLaneOrHoldDuration"));
                    continue;
                }
                TouchPoint point = TouchPoint.Ground(note.Track);
                Add(hold ? ContactKind.Hold : ContactKind.Tap, key, note.Timing,
                    hold ? note.EndTiming : note.Timing, point);
                continue;
            }

            if (note.Kind != "arc" || note.LineType is not ("true" or "false") ||
                note.CurveType is not ("s" or "b" or "si" or "so" or "sisi" or "siso" or "sosi" or "soso") ||
                note.EndTiming < note.Timing || !float.IsFinite((float)note.XStart) || !float.IsFinite((float)note.XEnd) ||
                !float.IsFinite((float)note.YStart) || !float.IsFinite((float)note.YEnd))
            {
                Invalid(key, note.Timing, Loc.Get("Fingering.InvalidObjectTypeArcTimeCoordinates"));
                continue;
            }

            // 子天键只借用父弧的几何，不继承弧色，也不占用整段黑线。
            ContactSegment? segment = null;
            for (int i = 0; i < note.ArcTaps.Count; ++i)
            {
                ct.ThrowIfCancellationRequested();
                int timing = note.ArcTaps[i];
                var child = new ContactKey(note.Id, i);
                if (timing < note.Timing || timing > note.EndTiming)
                {
                    Invalid(child, timing, Loc.Get("Fingering.ArcTapOutsideArc"));
                    continue;
                }
                segment ??= Segment(note);
                if (note.Timing == note.EndTiming && segment.From != segment.To)
                {
                    Invalid(child, timing, Loc.Get("Fingering.AmbiguousArcTap"));
                    continue;
                }
                Add(ContactKind.ArcTap, child, timing, timing, segment.At(timing));
            }
            if (note.LineType == "true") continue;
            if (note.EndTiming == note.Timing && note.Color == 3 && note.YStart == note.YEnd)
                Add(ContactKind.WideArcTap, key, note.Timing, note.Timing,
                    new TouchPoint((note.XStart + note.XEnd) / 2, note.YStart));
            else arcs.Add(note); // 零时长实弧也可能连接两个有时长的段。
        }

        AppendArcs(arcs, contacts, issues, ct);
        ct.ThrowIfCancellationRequested();
        return contacts.OrderBy(c => c.Start).ThenBy(c => c.Key.ObjectId).ThenBy(c => c.Key.ArcTapIndex).ToArray();

        void Add(ContactKind kind, ContactKey key, int start, int end, TouchPoint point) =>
            contacts.Add(new Contact(kind, [new ContactSegment(key, start, end, point, point, "s")]));

        void Invalid(ContactKey key, int timing, string message) =>
            issues.Add(new FingeringIssue(FingeringIssueKind.InvalidObject, timing, [key], message));
    }

    private static ContactSegment Segment(NavigationNote note) => new(new ContactKey(note.Id), note.Timing,
        note.EndTiming, new TouchPoint(note.XStart, note.YStart), new TouchPoint(note.XEnd, note.YEnd),
        note.CurveType, note.Color);

    private static void AppendArcs(List<NavigationNote> arcs, List<Contact> contacts,
        List<FingeringIssue> issues, CancellationToken ct)
    {
        if (arcs.Count == 0) return;
        var ends = arcs.ToLookup(arc => Endpoint.Of(arc, start: false));
        var starts = arcs.Where(arc => !arc.HasHead).ToLookup(arc => Endpoint.Of(arc, start: true));
        var next = new Dictionary<NavigationNote, NavigationNote>();
        var linked = new HashSet<NavigationNote>();
        var forks = new HashSet<NavigationNote>();

        // 两条异色蛇在同一点交会时，优先各自延续。只有双向唯一的接点才合并。
        foreach (var b in arcs)
        {
            ct.ThrowIfCancellationRequested();
            if (b.HasHead) continue;
            var previous = Candidates(b, ends, findPrevious: true, ct);
            if (previous.Length != 1)
            {
                Report(b.Timing, b, previous, previous.Length == 0
                    ? Loc.Get("Fingering.NoPrecedingSegmentInTheSame")
                    : Loc.Get("Fingering.MultipleArcsMergeHereTheContinuing"));
                continue;
            }
            NavigationNote a = previous[0];
            if (forks.Contains(a)) continue;
            var following = Candidates(a, starts, findPrevious: false, ct);
            if (following.Length > 1)
            {
                forks.Add(a);
                Report(a.EndTiming, a, following, Loc.Get("Fingering.TheArcBranchesHereTheContinuing"));
                continue;
            }
            if (following.Length != 1 || following[0] != b) continue;
            next.Add(a, b);
            linked.Add(b);
        }

        foreach (var first in arcs)
        {
            if (linked.Contains(first)) continue;
            var chain = new List<ContactSegment>();
            for (var current = first; current != null; current = next.GetValueOrDefault(current))
            {
                ct.ThrowIfCancellationRequested();
                chain.Add(Segment(current));
            }
            // 零时横弧没有独立判定。链首尾以真正需要触摸的正时长段为准。
            if (chain[0].Start == chain[0].End) chain.RemoveAt(0);
            if (chain.Count > 0 && chain[^1].Start == chain[^1].End) chain.RemoveAt(chain.Count - 1);
            if (chain.Count > 0) contacts.Add(new Contact(ContactKind.Arc, chain));
        }

        void Report(int timing, NavigationNote arc, NavigationNote[] others, string message) =>
            issues.Add(new FingeringIssue(FingeringIssueKind.AmbiguousConnection, timing,
                others.Prepend(arc).Select(n => new ContactKey(n.Id)).ToArray(), message));
    }

    private static NavigationNote[] Candidates(NavigationNote note, ILookup<Endpoint, NavigationNote> index,
        bool findPrevious, CancellationToken ct)
    {
        var same = new List<NavigationNote>(2);
        var other = new List<NavigationNote>(2);
        foreach (var candidate in Neighbours(note, index, findPrevious, ct))
        {
            if (candidate.Color == note.Color) same.Add(candidate);
            else if (other.Count < 2) other.Add(candidate);
            if (same.Count == 2) break;
        }
        return (same.Count > 0 ? same : other).ToArray();
    }

    // 以 A+ 的三项容差划分桶，负时间、负坐标同样向下取整。
    private readonly record struct Endpoint(int Group, int Time, int X, int Y)
    {
        internal static Endpoint Of(NavigationNote n, bool start) => new(n.TimingGroup,
            (int)Math.Floor((start ? n.Timing : n.EndTiming) / 10d),
            int.CreateSaturating(Math.Floor((float)(start ? n.XStart : n.XEnd) * 10d)),
            int.CreateSaturating(Math.Floor((float)(start ? n.YStart : n.YEnd) * 100d)));
    }

    private static IEnumerable<NavigationNote> Neighbours(NavigationNote note, ILookup<Endpoint, NavigationNote> index,
        bool findPrevious, CancellationToken ct)
    {
        var p = Endpoint.Of(note, start: findPrevious);
        for (int t = -1; t <= 1; ++t)
        for (int x = -1; x <= 1; ++x)
        for (int y = -1; y <= 1; ++y)
        foreach (var other in index[new Endpoint(p.Group, p.Time + t, p.X + x, p.Y + y)])
        {
            ct.ThrowIfCancellationRequested();
            var a = findPrevious ? other : note;
            var b = findPrevious ? note : other;
            // 正时长段允许宿主的时间容差。零时连接只认同毫秒的正时长邻段，避免循环。
            bool instant = a.Timing == a.EndTiming || b.Timing == b.EndTiming;
            bool advances = instant
                ? a.EndTiming == b.Timing && a.Timing < b.EndTiming
                : a.Timing < b.Timing && a.EndTiming < b.EndTiming;
            if (advances &&
                Math.Abs((long)a.EndTiming - b.Timing) < 10 &&
                Math.Abs((float)a.XEnd - (float)b.XStart) < 0.1f &&
                Math.Abs((float)a.YEnd - (float)b.YStart) < 0.01f)
                yield return other;
        }
    }
}
