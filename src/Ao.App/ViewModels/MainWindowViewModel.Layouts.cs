using Ao.App.Settings;
using Ao.Core.Preferences;

namespace Ao.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal const string StandardLayout = "标准编辑";
    internal const string CompactLayout = "紧凑工具";
    internal const string FullLayout = "完整工作区";
    internal static readonly string[] Presets = { StandardLayout, CompactLayout, FullLayout };
    internal event Action<WorkspaceLayout>? LayoutApplied;

    private List<PanelLayoutState> CapturePanels() => Panels.Select(panel => new PanelLayoutState
    {
        Id = panel.Id,
        Dock = panel.Dock.ToString(),
        IsOpen = panel.IsOpen,
        IsFloating = panel.IsFloating,
        IsTopmost = panel.IsTopmost,
        FloatingWindow = panel.FloatingWindow
    }).ToList();

    private void RestorePanels(WorkspaceLayout layout)
    {
        // 必须先让旧窗口写回自己的位置，再赋新布局，避免覆盖刚读到的浮窗尺寸。
        foreach (var panel in Panels) panel.IsFloating = false;
        var used = new HashSet<DockPosition>();
        foreach (var panel in Panels)
        {
            var saved = layout.Panels.FirstOrDefault(p => p.Id == panel.Id);
            var dock = Enum.TryParse<DockPosition>(saved?.Dock, true, out var parsed) && Enum.IsDefined(parsed)
                ? parsed : panel.DefaultDock;
            panel.IsOpen = saved?.IsOpen ?? (panel.Id is "selection" or "edit" or "overview");
            bool floating = panel.IsOpen && saved?.IsFloating == true;
            if (panel.IsOpen && !floating && !used.Add(dock))
            {
                dock = Enum.GetValues<DockPosition>().First(d => !used.Contains(d));
                used.Add(dock);
            }
            panel.Dock = dock;
            panel.IsTopmost = saved?.IsTopmost == true;
            panel.FloatingWindow = saved?.FloatingWindow;
            panel.IsFloating = floating;
        }
        SetDropTarget(null);
        RefreshZones();
    }

    internal void ApplyLayout(string name)
    {
        if (Presets.Contains(name))
        {
            var preset = new WorkspaceLayout();
            foreach (var panel in Panels)
            {
                bool floatEdit = name == CompactLayout && panel.Id == "edit";
                preset.Panels.Add(new PanelLayoutState
                {
                    Id = panel.Id,
                    Dock = panel.DefaultDock.ToString(),
                    IsOpen = name == FullLayout || panel.Id is "selection" or "edit" ||
                             name == StandardLayout && panel.Id == "overview",
                    IsFloating = floatEdit,
                    IsTopmost = floatEdit
                });
            }
            Apply(preset);
        }
        else if (_workspace.Layouts.TryGetValue(name, out var saved)) Apply(saved);

        void Apply(WorkspaceLayout layout)
        {
            RestorePanels(layout);
            LayoutApplied?.Invoke(layout);
            Log.Append($"已切换到“{name}”。");
        }
    }

    internal void DockAll()
    {
        foreach (var panel in Panels.Where(p => p.IsFloating).ToArray()) ToggleFloat(panel);
    }
}
