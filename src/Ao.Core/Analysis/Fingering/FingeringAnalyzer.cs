using Ao.Bridge.V6;

namespace Ao.Core.Analysis.Fingering;

/// <summary>在不可变的动作序列上求双指最小代价手序。与播放器、窗口和帧率无关。</summary>
public static class FingeringAnalyzer
{
    // 状态只需两只手最后一次动作的下标。-1 代表未出手或已充分休息。
    private readonly record struct State(int Left, int Right);
    private readonly record struct Prefix(State State, double Cost);
    private readonly record struct Onset(int Index, bool Pair);
    private readonly record struct Step(State Next, FingeringCost First, FingeringCost Second)
    {
        public double Cost => First.Total + Second.Total;
    }
    private static ReadOnlySpan<Hand> Hands => [Hand.Left, Hand.Right];

    /// <summary>分析一份完整导航快照，包括未保存物件。调用期间不得修改输入。</summary>
    public static FingeringReport Analyze(NavigationSnapshot snapshot, FingeringOptions? options = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ct.ThrowIfCancellationRequested();
        options ??= new FingeringOptions();
        options.Validate();
        var issues = new List<FingeringIssue>();
        Contact[] contacts = ContactBuilder.Build(snapshot, issues, ct);
        var result = new FingeringDecision[contacts.Length];
        var onsets = GroupOnsets(contacts, result, issues, ct);
        var layers = Forward(contacts, onsets, options, ct);
        double optimum = layers[^1].Min(p => p.Cost);
        Backward(contacts, onsets, layers, result, options, ct);
        return new FingeringReport(snapshot.ChartId, snapshot.Revision, Array.AsReadOnly(result),
            Array.AsReadOnly(issues.OrderBy(i => i.Timing).ToArray()), optimum);
    }

    // 持续动作占用 [Start, End)，同毫秒的所有新按下必须共同分配。
    // 冲突时整组保留为未分配，不能由输入排列决定丢掉哪颗键。
    private static List<Onset> GroupOnsets(Contact[] contacts, FingeringDecision[] result,
        List<FingeringIssue> issues, CancellationToken ct)
    {
        var onsets = new List<Onset>();
        var active = new PriorityQueue<Contact, int>();
        int unresolvedUntil = int.MinValue;
        for (int i = 0, end; i < contacts.Length; i = end)
        {
            ct.ThrowIfCancellationRequested();
            int time = contacts[i].Start;
            end = i + 1;
            while (end < contacts.Length && contacts[end].Start == time) end++;
            while (active.TryPeek(out _, out int release) && release <= time) active.Dequeue();

            bool conflict = active.Count + (end - i) > 2;
            bool skip = conflict || time < unresolvedUntil;
            if (skip)
            {
                var keys = active.UnorderedItems.Select(a => a.Element.Key).Take(2)
                    .Concat(contacts[i..end].Select(c => c.Key)).ToArray();
                issues.Add(new FingeringIssue(conflict ? FingeringIssueKind.FingerConflict : FingeringIssueKind.UnresolvedHold,
                    time, keys, conflict
                        ? Loc.Format("Fingering.SustainingAllNotesRequiresContactPoints", active.Count + end - i)
                        : Loc.Get("Fingering.EarlierUnassignedNotesStillOccupyFingers")));
            }
            else onsets.Add(new Onset(i, end - i == 2));

            for (int j = i; j < end; j++)
            {
                Contact current = contacts[j];
                if (current.End > time) active.Enqueue(current, current.End);
                if (!skip) continue;
                result[j] = new FingeringDecision(current, Hand.Unassigned, default, null, false);
                unresolvedUntil = Math.Max(unresolvedUntil, current.End);
            }
        }
        return onsets;
    }

    // 同一状态的后续选择完全一致，只需保留到达它的最小前缀成本。
    private static Prefix[][] Forward(Contact[] contacts, List<Onset> onsets, FingeringOptions options,
        CancellationToken ct)
    {
        var layers = new Prefix[onsets.Count + 1][];
        layers[0] = [new Prefix(new State(-1, -1), 0)];
        var best = new Dictionary<State, double>();
        for (int i = 0; i < onsets.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            best.Clear();
            foreach (var prefix in layers[i])
            foreach (var hand in Hands)
            {
                if (!TryStep(contacts, onsets[i], options, prefix.State, hand, out var step)) continue;
                double cost = prefix.Cost + step.Cost;
                if (!double.IsFinite(cost)) throw new ArithmeticException(Loc.Get("Fingering.HandAssignmentScoreOutOfRange"));
                if (!best.TryGetValue(step.Next, out double old) || cost < old) best[step.Next] = cost;
            }
            layers[i + 1] = best.Select(kv => new Prefix(kv.Key, kv.Value)).ToArray();
        }
        return layers;
    }

    // 反向重算边，无需存整张转移图。对每个时刻分别求强制首个动作左手/右手的全谱最优值。
    // 回溯只沿已选后继走，避免独立挑选同分解时拼出一条不合法的手序。
    private static void Backward(Contact[] contacts, List<Onset> onsets, Prefix[][] layers,
        FingeringDecision[] result, FingeringOptions options, CancellationToken ct)
    {
        var suffix = new Dictionary<State, double>();
        var previous = new Dictionary<State, double>();
        foreach (var final in layers[^1]) suffix[final.State] = 0;
        State? target = null;
        for (int i = onsets.Count - 1; i >= 0; i--)
        {
            ct.ThrowIfCancellationRequested();
            Onset onset = onsets[i];
            double left = double.PositiveInfinity, right = double.PositiveInfinity;
            double chosenCost = double.PositiveInfinity;
            var chosen = default(Step);
            var predecessor = default(State);
            Hand chosenHand = Hand.Unassigned;
            previous.Clear();
            foreach (var prefix in layers[i])
            {
                double tail = double.PositiveInfinity;
                foreach (var hand in Hands)
                {
                    if (!TryStep(contacts, onset, options, prefix.State, hand, out var step)) continue;
                    double remaining = step.Cost + suffix[step.Next];
                    tail = Math.Min(tail, remaining);
                    double total = prefix.Cost + remaining;
                    if (hand == Hand.Left) left = Math.Min(left, total);
                    else right = Math.Min(right, total);
                    if (target.HasValue && target.Value != step.Next) continue;
                    double cost = prefix.Cost + step.Cost;
                    if (cost >= chosenCost) continue;
                    (chosenCost, chosen, predecessor, chosenHand) = (cost, step, prefix.State, hand);
                }
                previous[prefix.State] = tail;
            }
            (suffix, previous) = (previous, suffix);
            target = predecessor;
            double? delta = double.IsFinite(left) && double.IsFinite(right) ? Math.Abs(left - right) : null;
            if (delta < 1e-9) delta = 0;
            bool ambiguous = delta <= options.AmbiguityMargin;
            Hand opposite = chosenHand == Hand.Left ? Hand.Right : Hand.Left;
            Contact current = contacts[onset.Index];
            // 全谱允许重排时的差值是单独翻手的下界。只有候选天键需要复核固定手序。
            bool either = ambiguous && !onset.Pair && current.Kind is (ContactKind.ArcTap or ContactKind.WideArcTap)
                && TryStep(contacts, onset, options, predecessor, opposite, out var flipped)
                && CanKeepOtherHands(contacts, onsets, i, flipped, chosen.Cost, result, options);
            result[onset.Index] = new FingeringDecision(current, chosenHand, chosen.First, delta, ambiguous)
                { CanUseEitherHand = either };
            if (onset.Pair)
                result[onset.Index + 1] = new FingeringDecision(contacts[onset.Index + 1],
                    opposite, chosen.Second, delta, ambiguous);
        }
    }

    // 后续推荐手序已回溯完成。只替换当前天键，其余动作按原手重放，连同位移和交叉成本一起比较。
    private static bool CanKeepOtherHands(Contact[] contacts, List<Onset> onsets, int index, Step flipped,
        double originalCost, FingeringDecision[] result, FingeringOptions options)
    {
        int first = onsets[index].Index;
        State state = flipped.Next;
        double delta = flipped.Cost - originalCost;
        for (int i = index + 1; i < onsets.Count; i++)
        {
            Onset onset = onsets[i];
            // 翻手可行意味着两只手此前都已松开。满休息窗口时，更早的历史和该天键都不再计分。
            if ((long)contacts[onset.Index].Start - contacts[first].Start >= FingeringScoring.RestMs) break;
            FingeringDecision fixedFirst = result[onset.Index];
            if (!TryStep(contacts, onset, options, state, fixedFirst.Hand, out var step)) return false;
            delta += step.First.Total - fixedFirst.Cost.Total;
            if (onset.Pair) delta += step.Second.Total - result[onset.Index + 1].Cost.Total;
            state = step.Next;
            // 两只手都已接过后续动作，左右最近动作与推荐方案再次相同。
            if (state.Left > first && state.Right > first) break;
        }
        return delta <= options.AmbiguityMargin;
    }

    private static bool TryStep(Contact[] contacts, Onset onset, FingeringOptions options,
        State state, Hand hand, out Step step)
    {
        step = default;
        int first = onset.Index;
        int time = contacts[first].Start;
        bool left = hand == Hand.Left;
        int own = left ? state.Left : state.Right;
        int other = left ? state.Right : state.Left;
        if (own >= 0 && contacts[own].End > time) return false;
        if (onset.Pair && other >= 0 && contacts[other].End > time) return false;

        Contact? previous = own >= 0 ? contacts[own] : null;
        if (other >= 0 && (long)time - contacts[other].End >= FingeringScoring.RestMs) other = -1;
        Contact? opposite = other >= 0 ? contacts[other] : null;
        var firstCost = FingeringScoring.Evaluate(options, contacts[first], hand, previous,
            onset.Pair ? contacts[first + 1] : opposite);
        var secondCost = default(FingeringCost);
        if (onset.Pair)
        {
            other = first + 1;
            secondCost = FingeringScoring.Evaluate(options, contacts[other], left ? Hand.Right : Hand.Left,
                opposite, contacts[first]);
        }
        step = new Step(left ? new State(first, other) : new State(other, first), firstCost, secondCost);
        return true;
    }
}
