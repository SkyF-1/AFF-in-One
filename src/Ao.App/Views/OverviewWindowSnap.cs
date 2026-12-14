using Avalonia;

namespace Ao.App.Views;

/// <summary>右侧吸附几何使用物理像素定位，窗口高度使用目标显示器的逻辑像素。</summary>
internal static class OverviewWindowSnap
{
    internal static PixelPoint SnapEdges(PixelRect area, PixelRect bounds, PixelPoint pointer, double scale)
    {
        double threshold = 18 * scale;
        int Edge(int start, int end, int from, int to, int cursor)
        {
            if (Math.Abs(start - from) <= threshold || Math.Abs(cursor - from) <= threshold) return from;
            if (Math.Abs(end - to) <= threshold || Math.Abs(cursor - to) <= threshold)
                return Math.Max(from, to - (end - start));
            return start;
        }
        return new PixelPoint(Edge(bounds.X, bounds.Right, area.X, area.Right, pointer.X),
            Edge(bounds.Y, bounds.Bottom, area.Y, area.Bottom, pointer.Y));
    }

    internal static bool NearRight(PixelRect workArea, PixelRect window, PixelPoint pointer, double scale)
    {
        double distance = 18 * scale;
        return Math.Abs(window.Right - workArea.Right) <= distance ||
            Math.Abs(pointer.X - workArea.Right) <= distance;
    }

    internal static (PixelPoint Position, double Height) Placement(PixelRect workArea, double width, double scale)
        => (new PixelPoint(workArea.Right - (int)Math.Round(width * scale), workArea.Y), workArea.Height / scale);
}
