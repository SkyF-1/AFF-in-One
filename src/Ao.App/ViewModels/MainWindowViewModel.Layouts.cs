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

    internal string? SaveLayout(string name, double left, double right, double bottom, double farRight)
        => UpdateLayout(name, new WorkspaceLayout
        {
            LeftWidth = left, RightWidth = right, BottomHeight = bottom, OverviewWidth = farRight,
            Panels = CapturePanels()
        });

    internal string? DeleteLayout(string name) => UpdateLayout(name, null);

    private string? UpdateLayout(string name, WorkspaceLayout? layout)
    {
        name = name.Trim();
        if (name.Length is 0 or > 40) return "请输入 1 到 40 个字符的名称。";
        if (Presets.Contains(name)) return "该名称已用于内置布局。";
        var layouts = _workspace.Layouts;
        layouts.TryGetValue(name, out var previous);
        if (layout != null) layouts[name] = layout;
        else if (!layouts.Remove(name)) return "未找到该布局。";
        string? error = WorkspaceStore.Save(SettingsPaths.WorkspaceFile, _workspace);
        if (error != null)
        {
            if (previous == null) layouts.Remove(name);
            else layouts[name] = previous;
            return $"保存工作区失败：{error}";
        }
        Log.Append(layout == null ? $"已删除布局“{name}”。" : $"已保存布局“{name}”。");
        return null;
    }
}
