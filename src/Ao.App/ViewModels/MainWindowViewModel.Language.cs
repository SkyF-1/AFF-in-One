using Avalonia;

namespace Ao.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    /// <summary>插件及本地界面使用的实际显示语言。</summary>
    public string DisplayLanguage => Loc.Current;

    private static bool ApplyLanguage(string preference) => Application.Current is App app
        ? app.ApplyLanguage(preference)
        : Loc.Apply(preference);

    // 仅刷新显示属性，保留编辑参数、选区、浮窗及旧日志。
    private void RefreshLanguage()
    {
        NotifyLanguage(nameof(DisplayLanguage), nameof(StatusText), nameof(ConnectLabel), nameof(VersionText));
        Project.NotifyLanguage(nameof(Project.DisplayName), nameof(Project.FolderText), nameof(Project.AffPathText));
        foreach (var panel in Panels) panel.NotifyLanguage(nameof(panel.Title), nameof(panel.FloatLabel));

        Overview.RefreshLanguage();
        Selection.NotifyLanguage(nameof(Selection.Summary));
        foreach (var row in Selection.Rows) row.NotifyLanguage(nameof(row.Transformable), nameof(row.Detail));
        Edit.NotifyLanguage(nameof(Edit.ApplyLabel), nameof(Edit.Hint));
        foreach (var category in Edit.Categories) category.NotifyLanguage(nameof(category.Title));
        foreach (var group in DockEditor.ReferenceGroups) group.NotifyLanguage(nameof(group.Summary));

        TransformEditor.NotifyLanguage(nameof(TransformEditor.Description));
        SplitEditor.NotifyLanguage(nameof(SplitEditor.Description));
        DockEditor.NotifyLanguage(nameof(DockEditor.Description));
        foreach (var option in TransformEditor.Operations.Concat(SplitEditor.Operations).Concat(DockEditor.Operations))
            option.NotifyLanguage(nameof(option.DisplayName), nameof(option.Description));
        foreach (var input in TransformEditor.Parameters.Concat(SplitEditor.Parameters).Concat(DockEditor.Parameters))
        {
            input.NotifyLanguage(nameof(input.DisplayName));
            foreach (var choice in input.Options)
                choice.NotifyLanguage(nameof(choice.Label), nameof(choice.Description));
        }
    }
}
