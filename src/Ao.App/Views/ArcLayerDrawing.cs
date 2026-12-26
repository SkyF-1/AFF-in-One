using Avalonia;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;

namespace Ao.App.Views;

internal sealed record ArcStroke(IReadOnlyList<(Point Point, Color Color)> Centers, double Thickness, bool StartCap, bool EndCap);

/// <summary>同色音弧覆盖层。每像素保留最高覆盖透明度，再整体合成一次，交接处不会叠深。</summary>
internal sealed class ArcLayerDrawing : ICustomDrawOperation
{
    private readonly SKImage _image;
    private readonly SKColor[] _pixels;
    private readonly int _pixelWidth, _pixelHeight;
    private readonly double _dpi;
    public Rect Bounds { get; }
    public ArcLayerDrawing(IEnumerable<ArcStroke> strokes, Rect bounds, double dpi)
    {
        Bounds = bounds; _dpi = dpi;
        _pixelWidth = Math.Max(1, (int)Math.Ceiling(bounds.Width * dpi - 1e-7));
        _pixelHeight = Math.Max(1, (int)Math.Ceiling(bounds.Height * dpi - 1e-7));
        _pixels = new SKColor[_pixelWidth * _pixelHeight];
        foreach (var stroke in strokes) AddStroke(stroke);
        using var bitmap = new SKBitmap(new SKImageInfo(_pixelWidth, _pixelHeight, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        bitmap.Pixels = _pixels;
        _image = SKImage.FromBitmap(bitmap);
        _pixels = Array.Empty<SKColor>();
    }
    private void AddStroke(ArcStroke stroke)
    {
        var centers = stroke.Centers;
        if (centers.Count < 2) return;
        double thickness = stroke.Thickness;
        var positions = new List<Point>(); var colors = new List<Color>();
        // 缩小到整谱时虚弧可能比一个物理像素还细。保留抗锯齿过渡宽度，
        // 同时按覆盖量降低峰值透明度，避免斜线断成一串点。
        double feather = 0.75 / Math.Min(1, _dpi);
        double radius = Math.Max(0, (thickness + 0.75 - feather) / 2);
        double strength = Math.Min(1, (thickness + 0.75) / feather);
        void Vertex(Point p, Color c, double coverage)
        { positions.Add(p); colors.Add(Color.FromArgb((byte)(c.A * coverage * strength), c.R, c.G, c.B)); }
        void Triangle(int a, int b, int c) => Raster(positions[a], colors[a], positions[b], colors[b], positions[c], colors[c]);
        Vector Tangent(int a, int b)
        {
            Vector v = centers[b].Point - centers[a].Point;
            double length = Math.Sqrt(v.X * v.X + v.Y * v.Y);
            return length > 1e-8 ? v / length : new Vector(0, 1);
        }
        for (int i = 0; i < centers.Count; i++)
        {
            Vector before = Tangent(Math.Max(0, i - 1), i == 0 ? 1 : i);
            Vector after = Tangent(i, Math.Min(centers.Count - 1, i + 1));
            if (i == centers.Count - 1) after = before;
            Vector n1 = new(-before.Y, before.X), n2 = new(-after.Y, after.X);
            Vector normal = n1 + n2;
            double length = Math.Sqrt(normal.X * normal.X + normal.Y * normal.Y);
            normal = length > 1e-8 ? normal / length : n2;
            double miter = Math.Min(2, 1 / Math.Max(0.5, normal.X * n2.X + normal.Y * n2.Y));
            Point center = centers[i].Point; Color color = centers[i].Color;
            Vertex(center + normal * ((radius + feather) * miter), color, 0);
            Vertex(center + normal * (radius * miter), color, 1);
            Vertex(center - normal * (radius * miter), color, 1);
            Vertex(center - normal * ((radius + feather) * miter), color, 0);
            if (i == 0) continue;
            int a = (i - 1) * 4, b = i * 4;
            for (int strip = 0; strip < 3; strip++)
            { Triangle(a + strip, a + strip + 1, b + strip); Triangle(b + strip, a + strip + 1, b + strip + 1); }
        }
        // 仅整条弧的两端使用半圆端帽，不在采样点叠加圆形。
        for (int end = 0; end < 2; end++)
        {
            if (end == 0 ? !stroke.StartCap : !stroke.EndCap) continue;
            int index = end == 0 ? 0 : centers.Count - 1;
            Vector direction = end == 0 ? -Tangent(0, 1) : Tangent(centers.Count - 2, centers.Count - 1);
            double angle = Math.Atan2(direction.Y, direction.X);
            int centerIndex = positions.Count;
            Vertex(centers[index].Point, centers[index].Color, 1);
            for (int step = 0; step <= 12; step++)
            {
                double theta = angle - Math.PI / 2 + Math.PI * step / 12;
                Vector normal = new(Math.Cos(theta), Math.Sin(theta));
                Vertex(centers[index].Point + normal * radius, centers[index].Color, 1);
                Vertex(centers[index].Point + normal * (radius + feather), centers[index].Color, 0);
                if (step == 0) continue;
                int a = centerIndex + 1 + (step - 1) * 2, b = a + 2;
                Triangle(centerIndex, a, b); Triangle(a, a + 1, b); Triangle(b, a + 1, b + 1);
            }
        }
    }
    private void Raster(Point pa, Color ca, Point pb, Color cb, Point pc, Color cc)
    {
        Point a = pa * _dpi, b = pb * _dpi, c = pc * _dpi;
        double area = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
        if (Math.Abs(area) < 1e-9) return;
        double inverseArea = 1 / area;
        byte maxAlpha = Math.Max(ca.A, Math.Max(cb.A, cc.A));
        int left = Math.Max(0, (int)Math.Floor(Math.Min(a.X, Math.Min(b.X, c.X))));
        int right = Math.Min(_pixelWidth - 1, (int)Math.Ceiling(Math.Max(a.X, Math.Max(b.X, c.X))));
        int top = Math.Max(0, (int)Math.Floor(Math.Min(a.Y, Math.Min(b.Y, c.Y))));
        int bottom = Math.Min(_pixelHeight - 1, (int)Math.Ceiling(Math.Max(a.Y, Math.Max(b.Y, c.Y))));
        for (int y = top; y <= bottom; y++)
        {
            // 扫描线只遍历三角形实际覆盖的像素，避免斜长线扫描整块包围矩形。
            double py = y + 0.5, minX = double.PositiveInfinity, maxX = double.NegativeInfinity;
            void Edge(Point first, Point second)
            {
                if (Math.Abs(second.Y - first.Y) < 1e-9 || py < Math.Min(first.Y, second.Y) - 1e-9 || py > Math.Max(first.Y, second.Y) + 1e-9) return;
                double hit = first.X + (py - first.Y) / (second.Y - first.Y) * (second.X - first.X);
                minX = Math.Min(minX, hit); maxX = Math.Max(maxX, hit);
            }
            Edge(a, b); Edge(b, c); Edge(c, a);
            if (!double.IsFinite(minX)) continue;
            int rowLeft = Math.Max(left, (int)Math.Ceiling(minX - 0.5 - 1e-8));
            int rowRight = Math.Min(right, (int)Math.Floor(maxX - 0.5 + 1e-8));
            for (int x = rowLeft; x <= rowRight; x++)
            {
                int index = y * _pixelWidth + x;
                if (_pixels[index].Alpha >= maxAlpha) continue;
                double px = x + 0.5;
                double u = ((b.X - px) * (c.Y - py) - (b.Y - py) * (c.X - px)) * inverseArea;
                double v = ((c.X - px) * (a.Y - py) - (c.Y - py) * (a.X - px)) * inverseArea;
                double w = 1 - u - v;
                if (u < -1e-8 || v < -1e-8 || w < -1e-8) continue;
                byte alpha = (byte)Math.Clamp(Math.Round(u * ca.A + v * cb.A + w * cc.A), 0, 255);
                if (alpha <= _pixels[index].Alpha) continue;
                _pixels[index] = new SKColor((byte)Math.Clamp(Math.Round(u * ca.R + v * cb.R + w * cc.R), 0, 255),
                    (byte)Math.Clamp(Math.Round(u * ca.G + v * cb.G + w * cc.G), 0, 255),
                    (byte)Math.Clamp(Math.Round(u * ca.B + v * cb.B + w * cc.B), 0, 255), alpha);
            }
        }
    }
    public bool HitTest(Point p) => false;
    public bool Equals(ICustomDrawOperation? other) => ReferenceEquals(this, other);
    public void Dispose() => _image.Dispose();
    public void Render(ImmediateDrawingContext context)
    {
        var feature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
        if (feature == null) return;
        using var lease = feature.Lease();
        // 保持物理像素一一对应，非整数DPI下不把取整后的图像重新压缩到逻辑尺寸。
        lease.SkCanvas.DrawImage(_image, new SKRect(0, 0, (float)(_pixelWidth / _dpi), (float)(_pixelHeight / _dpi)));
    }
}
