using Ao.App.Settings;
using Ao.Core.Preferences;

namespace Ao.App.ViewModels;

internal enum LayoutPreset { Standard, Compact, Full }

public sealed partial class MainWindowViewModel
{
    internal static string PresetName(LayoutPreset preset) => preset switch
    {
        LayoutPreset.Standard => Loc.Get("Layout.Standard"),
        LayoutPreset.Compact => Loc.Get("Layout.CompactTools"),
        LayoutPreset.Full => Loc.Get("Layout.FullWorkspace"),
        _ => throw new ArgumentOutOfRangeException(nameof(preset))
    };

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

    internal void ApplyLayout(LayoutPreset preset)
    {
        var layout = new WorkspaceLayout();
        foreach (var panel in Panels)
        {
            bool floatEdit = preset == LayoutPreset.Compact && panel.Id == "edit";
            layout.Panels.Add(new PanelLayoutState
            {
                Id = panel.Id,
                Dock = panel.DefaultDock.ToString(),
                IsOpen = preset == LayoutPreset.Full || panel.Id is "selection" or "edit" ||
                         preset == LayoutPreset.Standard && panel.Id == "overview",
                IsFloating = floatEdit,
                IsTopmost = floatEdit
            });
        }
        ApplyLayout(layout, PresetName(preset));
    }

    internal void ApplySavedLayout(string name)
    {
        if (_workspace.Layouts.TryGetValue(name, out var saved)) ApplyLayout(saved, name);
    }

    private void ApplyLayout(WorkspaceLayout layout, string displayName)
    {
        RestorePanels(layout);
        LayoutApplied?.Invoke(layout);
        Log.Append(Loc.Format("Layout.SwitchedTo", displayName));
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
        if (name.Length is 0 or > 40) return Loc.Get("Layout.InvalidNameLength");
        var layouts = _workspace.Layouts;
        layouts.TryGetValue(name, out var previous);
        if (layout != null) layouts[name] = layout;
        else if (!layouts.Remove(name)) return Loc.Get("Layout.LayoutNotFound");
        string? error = WorkspaceStore.Save(SettingsPaths.WorkspaceFile, _workspace);
        if (error != null)
        {
            if (previous == null) layouts.Remove(name);
            else layouts[name] = previous;
            return Loc.Format("Layout.CouldNotSaveWorkspace", error);
        }
        Log.Append(layout == null ? Loc.Format("Layout.DeletedLayout", name) : Loc.Format("Layout.SavedLayout", name));
        return null;
    }
}
