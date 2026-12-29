using Ao.Core.Navigation;

namespace Ao.App.ViewModels;

/// <summary>导航鼠标组合使用中文显示，保存时沿用原有的手势格式。</summary>
public sealed class NavigationShortcutRowViewModel : BindingRowViewModel
{
    internal NavigationShortcutRowViewModel(NavigationShortcutDefinition definition, string gesture,
        Action<BindingRowViewModel> change, Action<BindingRowViewModel> clear)
        : base(gesture, change, clear) => Definition = definition;

    /// <summary>导航动作定义。</summary>
    public NavigationShortcutDefinition Definition { get; }

    /// <inheritdoc />
    public override string DisplayName => NameOf(Definition);

    internal static string NameOf(NavigationShortcutDefinition action) => action.Id switch
    {
        NavigationShortcutCatalog.PanView => Loc.Get("Navigation.PanView"),
        NavigationShortcutCatalog.DragTrack => Loc.Get("Navigation.DragTrackOutsideSlider"),
        NavigationShortcutCatalog.DragSlider => Loc.Get("Navigation.DragSlider"),
        NavigationShortcutCatalog.SummonSlider => Loc.Get("Navigation.DoubleClickToBringSliderHere"),
        NavigationShortcutCatalog.ZoomView => Loc.Get("Navigation.ZoomVertically"),
        NavigationShortcutCatalog.ScrollTime => Loc.Get("Navigation.ScrollATimeline"),
        NavigationShortcutCatalog.ChangeVelocity => Loc.Get("Navigation.AdjustNoteSpeed"),
        NavigationShortcutCatalog.TimeRange => Loc.Get("Navigation.SeekOrMarkARangeOn"),
        NavigationShortcutCatalog.SelectRange => Loc.Get("Navigation.SelectObjectsInRange"),
        NavigationShortcutCatalog.AppendRange => Loc.Get("Navigation.AddObjectsInRange"),
        _ => action.Id
    };

    internal bool UsesWheel => Definition.Trigger == NavigationTrigger.Wheel;
    internal override string Prompt => UsesWheel ? Loc.Get("Navigation.ScrollHere") : Loc.Get("Navigation.ClickHere");
    internal override string FormattedGesture => Gesture
        .Replace("Wheel", Loc.Get("Navigation.Wheel")).Replace("Left", Loc.Get("Navigation.Left")).Replace("Middle", Loc.Get("Navigation.Middle")).Replace("Right", Loc.Get("Navigation.Right"));
}
