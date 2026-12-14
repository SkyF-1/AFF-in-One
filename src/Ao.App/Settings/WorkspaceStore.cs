using Ao.Core.Preferences;

namespace Ao.App.Settings;

/// <summary>
/// 工作区状态：用户不主动“设置”、但希望下次启动时还在的界面信息。
/// </summary>
/// <remarks>
/// 与 <see cref="AoPreferences"/> 分开保存：这里的内容由程序自动维护，
/// 不放进首选项对话框，否则用户拖完面板还得点“确定”。
/// </remarks>
public sealed class WorkspaceState : WorkspaceLayout
{
    /// <summary>当前结构版本。</summary>
    public const int CurrentSchemaVersion = 1;

    /// <summary>结构版本。</summary>
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    /// <summary>主窗口宽度。</summary>
    public double WindowWidth { get; set; } = 1180;

    /// <summary>主窗口高度。</summary>
    public double WindowHeight { get; set; } = 760;

    /// <summary>主窗口 X 坐标；<c>null</c> 表示交给系统居中。</summary>
    public int? WindowX { get; set; }

    /// <summary>主窗口 Y 坐标；<c>null</c> 表示交给系统居中。</summary>
    public int? WindowY { get; set; }

    /// <summary>主窗口是否最大化。</summary>
    public bool WindowMaximized { get; set; }

    /// <summary>用户保存的具名布局。与当前窗口的自动恢复状态分开。</summary>
    public Dictionary<string, WorkspaceLayout> Layouts { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>可在同一主窗口内切换的面板及分隔条布局。</summary>
public class WorkspaceLayout
{
    /// <summary>左侧面板宽度。</summary>
    public double LeftWidth { get; set; } = 300;

    /// <summary>右侧面板宽度。</summary>
    public double RightWidth { get; set; } = 320;

    /// <summary>右侧导航区域宽度。</summary>
    public double OverviewWidth { get; set; } = 240;

    /// <summary>底部面板高度。</summary>
    public double BottomHeight { get; set; } = 220;

    /// <summary>各面板的停靠、开关与浮动状态。</summary>
    public List<PanelLayoutState> Panels { get; set; } = new();
}

/// <summary>单个面板的工作区状态。</summary>
public sealed class PanelLayoutState
{
    /// <summary>面板稳定标识。</summary>
    public string Id { get; set; } = "";

    /// <summary>停靠区域名称。</summary>
    public string Dock { get; set; } = "Left";

    /// <summary>是否打开。</summary>
    public bool IsOpen { get; set; } = true;

    /// <summary>是否浮动。</summary>
    public bool IsFloating { get; set; }

    /// <summary>浮动时是否置顶。</summary>
    public bool IsTopmost { get; set; }

    /// <summary>上次浮动的位置与尺寸；早期工作区没有此字段。</summary>
    public FloatingWindowState? FloatingWindow { get; set; }
}

/// <summary>位置用屏幕物理像素，尺寸用逻辑像素。贴边总览保留拖离时的高度。</summary>
public sealed record FloatingWindowState(int X, int Y, double Width, double Height, bool RightSnapped = false);

/// <summary>工作区状态文件的读写。</summary>
public static class WorkspaceStore
{
    /// <summary>读取并规范化工作区状态。</summary>
    /// <param name="path">文件路径。</param>
    /// <param name="warning">需要显示给用户的警告；正常时为 <c>null</c>。</param>
    /// <returns>工作区状态。</returns>
    public static WorkspaceState Load(string path, out string? warning)
    {
        WorkspaceState state = JsonFile<WorkspaceState>.Load(path, out warning);
        state.WindowWidth = Math.Clamp(state.WindowWidth, 1000, 10000);
        state.WindowHeight = Math.Clamp(state.WindowHeight, 680, 10000);
        Normalize(state);
        var layouts = new Dictionary<string, WorkspaceLayout>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, layout) in state.Layouts ?? new())
        {
            if (string.IsNullOrWhiteSpace(name) || layout == null) continue;
            Normalize(layout);
            layouts[name.Trim()] = layout;
        }
        state.Layouts = layouts;
        return state;
    }

    private static void Normalize(WorkspaceLayout state)
    {
        state.Panels ??= new();
        state.Panels.RemoveAll(p => p == null || string.IsNullOrWhiteSpace(p.Id));
        state.LeftWidth = Math.Clamp(state.LeftWidth, 120, 1200);
        state.RightWidth = Math.Clamp(state.RightWidth, 120, 1200);
        state.OverviewWidth = double.IsFinite(state.OverviewWidth) ? Math.Clamp(state.OverviewWidth, 160, 1200) : 240;
        state.BottomHeight = Math.Clamp(state.BottomHeight, 80, 900);
    }

    /// <summary>保存工作区状态。</summary>
    /// <param name="path">文件路径。</param>
    /// <param name="state">状态。</param>
    /// <returns>成功时为 <c>null</c>，失败时为错误说明。</returns>
    public static string? Save(string path, WorkspaceState state)
        => JsonFile<WorkspaceState>.Save(path, state);
}
