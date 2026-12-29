namespace Ao.Core.Navigation;

/// <summary>导航鼠标组合中的修饰键。</summary>
[Flags]
public enum NavigationModifiers
{
    /// <summary>无修饰键。</summary>
    None = 0,
    /// <summary>Ctrl。</summary>
    Control = 1,
    /// <summary>Shift。</summary>
    Shift = 2,
    /// <summary>Alt。</summary>
    Alt = 4
}
/// <summary>可绑定的鼠标输入。</summary>
public enum NavigationInput
{
    /// <summary>禁用。</summary>
    None,
    /// <summary>左键。</summary>
    Left,
    /// <summary>中键。</summary>
    Middle,
    /// <summary>右键。</summary>
    Right,
    /// <summary>滚轮。</summary>
    Wheel
}
/// <summary>鼠标组合的触发方式。</summary>
public enum NavigationTrigger
{
    /// <summary>按住并拖动。</summary>
    Drag,
    /// <summary>双击，可继续按住拖动。</summary>
    DoubleClick,
    /// <summary>滚轮变化。</summary>
    Wheel
}
/// <summary>导航拖动的命中范围。</summary>
public enum NavigationScope
{
    /// <summary>整个导航画布。</summary>
    Canvas,
    /// <summary>滑块外的轨道。</summary>
    Track,
    /// <summary>可视区域滑块。</summary>
    Slider,
    /// <summary>左侧时间尺。</summary>
    Ruler,
    /// <summary>轨道与滑块，排除时间尺。</summary>
    Lanes
}
/// <summary>导航操作及其默认绑定。</summary>
public sealed record NavigationShortcutDefinition(string Id, NavigationTrigger Trigger, NavigationScope Scope, string DefaultGesture);

/// <summary>在同一命中区域绑定了相同输入的两个动作。</summary>
public sealed record NavigationShortcutConflict(NavigationShortcutDefinition First, NavigationShortcutDefinition Second);

/// <summary>可保存的鼠标与修饰键组合，不依赖界面框架。</summary>
public readonly record struct NavigationGesture(NavigationInput Input, NavigationModifiers Modifiers)
{
    /// <summary>解析设置中的组合；空值代表禁用。</summary>
    public static bool TryParse(string? text, out NavigationGesture gesture)
    {
        gesture = default;
        if (string.IsNullOrWhiteSpace(text)) return true;
        var parts = text.Split('+', StringSplitOptions.TrimEntries);
        if (!Enum.TryParse<NavigationInput>(parts[^1], true, out var input) || !Enum.IsDefined(input) || input == NavigationInput.None) return false;
        NavigationModifiers modifiers = 0;
        foreach (var part in parts.Take(parts.Length - 1))
        {
            if (!Enum.TryParse<NavigationModifiers>(part.Equals("Ctrl", StringComparison.OrdinalIgnoreCase) ? "Control" : part, true, out var modifier) ||
                modifier is not (NavigationModifiers.Control or NavigationModifiers.Shift or NavigationModifiers.Alt) || (modifiers & modifier) != 0) return false;
            modifiers |= modifier;
        }
        gesture = new(input, modifiers); return true;
    }
    /// <summary>规范化后的保存文本。</summary>
    public override string ToString() => Input == NavigationInput.None ? "" :
        (Modifiers.HasFlag(NavigationModifiers.Control) ? "Ctrl+" : "") +
        (Modifiers.HasFlag(NavigationModifiers.Shift) ? "Shift+" : "") +
        (Modifiers.HasFlag(NavigationModifiers.Alt) ? "Alt+" : "") + Input;
}

/// <summary>导航绑定目录与按命中区域区分的冲突检查。</summary>
public static class NavigationShortcutCatalog
{
    /// <summary>拖动视图。</summary>
    public const string PanView = "panView";
    /// <summary>拖动轨道并滚动A+时间。</summary>
    public const string DragTrack = "dragTrack";
    /// <summary>直接拖动可视区域滑块。</summary>
    public const string DragSlider = "dragSlider";
    /// <summary>双击呼叫滑块。</summary>
    public const string SummonSlider = "summonSlider";
    /// <summary>纵向缩放视图。</summary>
    public const string ZoomView = "zoomView";
    /// <summary>滚轮滚动A+时间。</summary>
    public const string ScrollTime = "scrollTime";
    /// <summary>改变音符流速。</summary>
    public const string ChangeVelocity = "changeVelocity";
    /// <summary>时间尺定位与划定范围。</summary>
    public const string TimeRange = "timeRange";
    /// <summary>按 A+ 段落选择规则替换选择。</summary>
    public const string SelectRange = "selectRange";
    /// <summary>将段落中的物件追加到当前选择。</summary>
    public const string AppendRange = "appendRange";
    /// <summary>所有导航操作。</summary>
    public static IReadOnlyList<NavigationShortcutDefinition> All { get; } = new[]
    {
        new NavigationShortcutDefinition(PanView, NavigationTrigger.Drag, NavigationScope.Canvas, "Middle"),
        new NavigationShortcutDefinition(DragTrack, NavigationTrigger.Drag, NavigationScope.Track, "Left"),
        new NavigationShortcutDefinition(DragSlider, NavigationTrigger.Drag, NavigationScope.Slider, "Left"),
        new NavigationShortcutDefinition(SummonSlider, NavigationTrigger.DoubleClick, NavigationScope.Canvas, "Left"),
        new NavigationShortcutDefinition(ZoomView, NavigationTrigger.Wheel, NavigationScope.Canvas, "Wheel"),
        new NavigationShortcutDefinition(ScrollTime, NavigationTrigger.Wheel, NavigationScope.Canvas, "Shift+Wheel"),
        new NavigationShortcutDefinition(ChangeVelocity, NavigationTrigger.Wheel, NavigationScope.Canvas, "Ctrl+Wheel"),
        new NavigationShortcutDefinition(TimeRange, NavigationTrigger.Drag, NavigationScope.Ruler, "Left"),
        new NavigationShortcutDefinition(SelectRange, NavigationTrigger.Drag, NavigationScope.Lanes, "Shift+Left"),
        new NavigationShortcutDefinition(AppendRange, NavigationTrigger.Drag, NavigationScope.Lanes, "Ctrl+Shift+Left")
    };
    /// <summary>补齐旧设置并规范化有效组合，保留显式禁用。</summary>
    public static Dictionary<string, string> Normalize(IReadOnlyDictionary<string, string>? bindings)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var action in All)
        {
            string? text = bindings != null && bindings.TryGetValue(action.Id, out var value) ? value : action.DefaultGesture;
            if (text == null || !NavigationGesture.TryParse(text, out var gesture) ||
                gesture.Input != NavigationInput.None && (gesture.Input == NavigationInput.Wheel) != (action.Trigger == NavigationTrigger.Wheel)) text = action.DefaultGesture;
            NavigationGesture.TryParse(text, out var parsed); result[action.Id] = parsed.ToString();
        }
        // 升级时已有自定义手势优先，避免新增默认值覆盖用户的拖动操作。
        if (bindings != null)
            foreach (var action in All.Where(a => a.Scope is NavigationScope.Ruler or NavigationScope.Lanes))
                if (!bindings.ContainsKey(action.Id) && All.Any(b => bindings.ContainsKey(b.Id) &&
                    Overlaps(action, b) && result[action.Id] == result[b.Id])) result[action.Id] = "";
        return result;
    }

    private static bool Overlaps(NavigationShortcutDefinition a, NavigationShortcutDefinition b)
        => a.Trigger == b.Trigger && (a.Scope == b.Scope || a.Scope == NavigationScope.Canvas || b.Scope == NavigationScope.Canvas ||
            a.Scope != NavigationScope.Ruler && b.Scope != NavigationScope.Ruler &&
            (a.Scope == NavigationScope.Lanes || b.Scope == NavigationScope.Lanes));
    /// <summary>同类输入与重叠命中范围的冲突；轨道与滑块可共用左键。</summary>
    public static NavigationShortcutConflict? FindConflict(IReadOnlyDictionary<string, string> bindings)
    {
        var normalized = Normalize(bindings);
        for (int i = 0; i < All.Count; i++)
        for (int j = i + 1; j < All.Count; j++)
        {
            var a = All[i]; var b = All[j];
            if (!Overlaps(a, b)) continue;
            if (normalized[a.Id].Length > 0 && normalized[a.Id] == normalized[b.Id]) return new(a, b);
        }
        return null;
    }
}
