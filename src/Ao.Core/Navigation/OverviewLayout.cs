using Ao.Bridge.V5;

namespace Ao.Core.Navigation;

/// <summary>固定横向比例：一条地面轨道为 0.5 AFF 单位，宽 40 DIP。</summary>
public static class OverviewLayout
{
    /// <summary>每条轨道的固定逻辑像素宽度。</summary>
    public const double LaneWidth = 40;
    /// <summary>每 AFF 横坐标单位的逻辑像素数。</summary>
    public const double UnitsToPixels = LaneWidth * 2;
    /// <summary>紧凑时间标尺与绘图区间的宽度。</summary>
    public const double Left = 60;
    /// <summary>绘图区右侧的最小边距。</summary>
    public const double Right = 40;
    /// <summary>放大时为轨道外沿和固定字号标注保留空间。</summary>
    public static double LeftMargin(double zoom) => Left + 12 * Math.Max(0, zoom - 1);
    /// <summary>四轨或六轨画布左端的 AFF 坐标。</summary>
    public static double MinX(bool extended) => extended ? -1 : -0.5;
    /// <summary>四轨或六轨画布右端的 AFF 坐标。</summary>
    public static double MaxX(bool extended) => extended ? 2 : 1.5;
    /// <summary>地键中心的 AFF 坐标，轨道编号为 0 至 5。</summary>
    public static double TrackX(int track) => track * 0.5 - 0.75;
    /// <summary>包含紧凑标尺和边距的固定画布宽度。</summary>
    public static double ContentWidth(bool extended, double zoom = 1) => Math.Max(200, LeftMargin(zoom) + LaneWidth * (extended ? 6 : 4) * zoom + Right + 10 * Math.Max(0, zoom - 1));
    /// <summary>不依赖宿主窗口宽度或物件极值的横坐标映射。</summary>
    public static double PixelX(double x, bool extended, double zoom = 1) => LeftMargin(zoom) + (x - MinX(extended)) * UnitsToPixels * zoom;
    /// <summary>按当前 A+ 资源的实际 AFF 宽度绘制音符，不随宿主窗口拉伸。</summary>
    public static double NoteWidth(NavigationSkin? skin, string kind)
    {
        double fallback = kind is "tap" or "hold" ? 0.4446 : kind == "arctap" ? 0.525 : 0.5;
        double units = skin?.Widths.TryGetValue(kind, out double value) == true && double.IsFinite(value) && value > 0
            ? value : fallback;
        return units * UnitsToPixels;
    }
}
