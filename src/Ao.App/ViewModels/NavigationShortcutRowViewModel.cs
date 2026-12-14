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
    public override string DisplayName => Definition.DisplayName;

    internal bool UsesWheel => Definition.Trigger == NavigationTrigger.Wheel;
    internal override string Prompt => UsesWheel ? "请在此滚动滚轮…" : "请在此按鼠标键…";
    internal override string FormattedGesture => Gesture
        .Replace("Wheel", "滚轮").Replace("Left", "左键").Replace("Middle", "中键").Replace("Right", "右键");
}
