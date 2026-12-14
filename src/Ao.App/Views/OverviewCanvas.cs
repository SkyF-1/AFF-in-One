using System.Globalization;
using Ao.App.Shortcuts;
using Ao.App.ViewModels;
using Ao.Bridge.V5;
using Ao.Core.Navigation;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Ao.App.Views;

/// <summary>分块缓存二维位图。播放时平移缓存，不重新采样或绘制每个音符。</summary>
public sealed class OverviewCanvas : Control
{
    private const double TileHeight = 256;
    private const int GutterPixels = 2;
    private readonly Dictionary<long, RenderTargetBitmap> _tiles = new();
    private readonly Dictionary<(string, int), Color> _colors = new();
    private readonly Dictionary<(string, IBrush), FormattedText> _labels = new();
    private readonly List<OverviewNote> _visible = new();
    private OverviewScene? _scene;
    private OverviewSkin? _skin;
    private double _width, _scale, _dpiScale, _paintHeight = TileHeight;
    private double _to, _dragY, _dragOffset;
    private bool _sliderNeedsSeek;
    private bool _dragSlider, _dragView;
    private NavigationInput _dragInput;
    private IPointer? _dragPointer;
    /// <summary>当前导航的同步与浏览状态。</summary>
    public OverviewViewModel? Model { get; set; }
    private double Left => OverviewLayout.Left;
    private double X(double x) => OverviewLayout.PixelX(x, _scene!.HasExtendedLanes);
    private double PlotRight => X(_scene!.MaxX);
    private int TilePixelHeight => Math.Max(1, (int)Math.Round(TileHeight * _dpiScale));
    private double TileStride => TilePixelHeight / _dpiScale;
    private double Gutter => GutterPixels / _dpiScale;

    /// <inheritdoc />
    public override void Render(DrawingContext context)
    {
        base.Render(context);
        RenderFrame(context, TopLevel.GetTopLevel(this)?.RenderScaling ?? 1, false, true);
    }
    private void RenderFrame(DrawingContext context, double dpiScale, bool continuous, bool drawViewport)
    {
        Model?.SetHeight(Bounds.Height);
        OverviewScene? scene = Model?.Scene;
        if (scene == null || Bounds.Width < 5 || Bounds.Height < 30) return;
        double width = Model!.ContentWidth;
        context.FillRectangle(new SolidColorBrush(Color.Parse("#25232B")), new Rect(0, 0, width, Bounds.Height));
        double span = Model.AxisSpan;
        double scale = Model.PixelsPerUnit;
        if (_scene != scene || _skin != Model.Skin || _width != width || _scale != scale || _dpiScale != dpiScale)
        {
            ClearTiles(); _colors.Clear(); _scene = scene; _skin = Model.Skin;
            _width = width; _scale = scale; _dpiScale = dpiScale;
        }
        double framePixel = Math.Round(Model.WindowTo() * scale * dpiScale);
        double to = framePixel / (scale * dpiScale); _to = to;
        double from = to - span, duration = TileStride / scale;
        long first = (long)Math.Floor(from / duration), last = (long)Math.Floor(to / duration);
        using (context.PushClip(new Rect(Bounds.Size)))
        {
            if (continuous)
            {
                int height = (int)Math.Ceiling(Bounds.Height * dpiScale - 1e-7);
                using var full = CreateStrip(to, height);
                context.DrawImage(full, new Rect(0, 0, _width * dpiScale, height), new Rect(0, 0, _width, height / dpiScale));
            }
            else for (long index = first; index <= last; index++)
            {
                if (!_tiles.TryGetValue(index, out RenderTargetBitmap? tile))
                {
                    tile = CreateTile((index + 1) * duration);
                    _tiles[index] = tile;
                }
                double offset = (framePixel - (index + 1) * TilePixelHeight) / dpiScale;
                context.DrawImage(tile, new Rect(0, GutterPixels, _width * dpiScale, TilePixelHeight), new Rect(0, offset, _width, TileStride));
            }
            DrawLabels(context, from, to, Bounds.Height);
            Rect viewport = ViewportRect();
            if (drawViewport) context.DrawRectangle(new SolidColorBrush(Color.Parse("#224FC3F7")),
                new Pen(new SolidColorBrush(Color.Parse("#B083D7FF")), 1), viewport);

        }
        // 有界缓存；浏览长谱时不累计整首谱面的栅格或绘图指令。
        foreach (long key in _tiles.Keys.Where(k => k < first - 2 || k > last + 2).ToArray())
        { _tiles[key].Dispose(); _tiles.Remove(key); }
    }

    private sealed class TileSurface : Control
    {
        /// <summary>绘制一个可缓存的导航分块。</summary>
        public Action<DrawingContext>? Paint { get; init; }
        /// <inheritdoc />
        public override void Render(DrawingContext context) => Paint?.Invoke(context);
    }

    private RenderTargetBitmap CreateTile(double to)
    {
        // 扩展上下文供采样读取，显示时只裁取中心区域；相邻块绝不重复合成透明内容。
        return CreateStrip(to + Gutter / _scale, TilePixelHeight + 2 * GutterPixels);
    }

    private RenderTargetBitmap CreateStrip(double to, int pixelHeight)
    {
        double height = pixelHeight / _dpiScale, from = to - height / _scale;
        var surface = new TileSurface { Paint = context => { _paintHeight = height; DrawTile(context, from, to); } };
        surface.Measure(new Size(_width, height));
        surface.Arrange(new Rect(0, 0, _width, height));
        var bitmap = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(_width * _dpiScale),
            pixelHeight), new Vector(96 * _dpiScale, 96 * _dpiScale));
        try { bitmap.Render(surface); return bitmap; }
        catch { bitmap.Dispose(); throw; }
    }

    /// <summary>在明确的输出DPI下取得画布快照；连续绘制用于检验分块边界的一致性。</summary>
    internal RenderTargetBitmap RenderSnapshot(double dpi, bool continuous = false)
    {
        var surface = new TileSurface { Paint = context => RenderFrame(context, dpi, continuous, false) };
        surface.Measure(Bounds.Size); surface.Arrange(new Rect(Bounds.Size));
        var bitmap = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(Bounds.Width * dpi),
            (int)Math.Ceiling(Bounds.Height * dpi)), new Vector(96 * dpi, 96 * dpi));
        try { bitmap.Render(surface); return bitmap; }
        catch { bitmap.Dispose(); throw; }
    }

    private void ClearTiles()
    {
        foreach (RenderTargetBitmap tile in _tiles.Values) tile.Dispose();
        _tiles.Clear();
    }

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _dragPointer?.Capture(null); _dragPointer = null; Model?.EndDrag(); Model?.EndViewDrag();
        ClearTiles(); _scene = null; base.OnDetachedFromVisualTree(e);
    }

    private void DrawTile(DrawingContext context, double from, double to)
    {
        using (context.PushClip(new Rect(0, 0, _width, _paintHeight)))
        {
            double trackLeft = X(-0.5), trackRight = X(1.5);
            context.FillRectangle(new SolidColorBrush(Color.Parse("#393142")), new Rect(trackLeft, 0, trackRight - trackLeft, _paintHeight));
            if (_skin?.Info.TrackParts.Count > 0)
            {
                foreach (var part in _skin.Info.TrackParts)
                    if (part.Right > part.Left) DrawTrackPart(context, part, to);
            }
            else TileImage(context, "track", trackLeft - 2, trackRight - trackLeft + 4, to);
            if (_scene!.HasExtendedLanes) DrawExtraLanes(context, to);
            var divider = new Pen(new SolidColorBrush(Color.Parse("#405F586A")), 1);
            for (int lane = 1; lane < 4; lane++)
            {
                double x = X(-0.5 + lane * 0.5);
                if (!TileImage(context, "divider", x - 0.5, 1, to))
                    context.DrawLine(divider, new Point(x, 0), new Point(x, _paintHeight));
            }
            DrawGrid(context, from, to);
            _scene.Query(Time(from - 30 / _scale), Time(to + 30 / _scale), _visible);
            using (context.PushClip(new Rect(Left, 0, PlotRight - Left, _paintHeight)))
            {
                foreach (OverviewNote note in _visible.Where(n => n.Note.Kind != "arc")) DrawGround(context, note.Note, to);
                // 空中物件位于地键之上，避免 Hold 贴图遮断 Arc 走势。
                DrawArcs(context, from, to);
                foreach (OverviewNote note in _visible.Where(n => n.Note.Kind == "arc")) DrawArcTaps(context, note.Note, from, to);
            }
        }
    }

    private void DrawTrackPart(DrawingContext context, NavigationTrackPart part, double to)
    {
        bool border = part.Right <= -0.5 + 1e-5 || part.Left >= 1.5 - 1e-5;
        bool extra = part.Right < -0.7 || part.Left > 1.7;
        if (!border) { TileImage(context, part.Asset, X(part.Left), X(part.Right) - X(part.Left), to); return; }
        if (extra && !_scene!.HasExtendedLanes) return;
        for (double y = 0; y < _paintHeight;)
        {
            double widening = _scene!.LaneOpacity(Time(to - (y + 1) / _scale));
            double bottom = OpacityBandEnd(y, _paintHeight, widening, to);
            double top = y; y = bottom;
            double opacity = extra ? widening : 1 - widening;
            if (opacity <= 0) continue;
            using (context.PushClip(new Rect(0, top, _width, bottom - top)))
            using (context.PushOpacity(opacity))
                TileImage(context, part.Asset, X(part.Left), X(part.Right) - X(part.Left), to, top, bottom);
        }
    }

    private void DrawExtraLanes(DrawingContext context, double to)
    {
        // SC 渐变是谱面时间上的可见度，而非当前播放位置上的全屏开关。
        // 按 2 DIP 分条缓存，过渡随时间连续，禁用区间完全不绘制扩展轨道。
        var line = new Pen(new SolidColorBrush(Color.Parse("#405F586A")), 1);
        var background = new SolidColorBrush(Color.Parse("#393142"));
        for (double y = 0; y < _paintHeight;)
        {
            double opacity = _scene!.LaneOpacity(Time(to - (y + 1) / _scale));
            double bottom = OpacityBandEnd(y, _paintHeight, opacity, to);
            double top = y;
            y = bottom;
            if (opacity <= 0) continue;
            using (context.PushClip(new Rect(0, top, _width, bottom - top)))
            using (context.PushOpacity(opacity))
            {
                for (int side = 0; side < 2; side++)
                {
                    double left = side == 0 ? -1 : 1.5;
                    double x = X(left), w = OverviewLayout.LaneWidth;
                    context.FillRectangle(background, new Rect(x, top, w, bottom - top));
                    TileImage(context, "extra", x, w, to, top, bottom);
                    context.DrawLine(line, new Point(x, top), new Point(x, bottom));
                    context.DrawLine(line, new Point(x + w, top), new Point(x + w, bottom));
                }
            }
        }
    }

    private double OpacityBandEnd(double top, double limit, double opacity, double to)
    {
        double bottom = Math.Min(limit, top + 2);
        while (bottom < limit && Math.Abs(_scene!.LaneOpacity(Time(to - (bottom + 1) / _scale)) - opacity) < 0.0001)
            bottom = Math.Min(limit, bottom + 2);
        return bottom;
    }

    private bool TileImage(DrawingContext context, string name, double left, double width, double to,
        double minY = 0, double maxY = double.NaN)
    {
        if (double.IsNaN(maxY)) maxY = _paintHeight;
        if (_skin == null || !_skin.Images.TryGetValue(name, out Bitmap? image) || image == null) return false;
        double height = Math.Clamp(width * image.Size.Height / image.Size.Width, 16, 1024);
        double start = ((to * _scale) % height + height) % height - height;
        start += Math.Floor((minY - start) / height) * height;
        for (double y = start; y < maxY; y += height)
            context.DrawImage(image, new Rect(left, y, width, height));
        return true;
    }

    private void DrawGround(DrawingContext context, NavigationNote note, double to)
    {
        bool extra = note.Track == 0 || note.Track == 5;
        if (extra && !_scene!.HasExtendedLanes) return;
        double width = NoteWidth(note.Kind);
        double x = X(OverviewLayout.TrackX(note.Track)) - width / 2;
        double y = Y(note.Timing, to);
        if (note.Kind == "hold")
        {
            double end = Y(note.EndTiming, to);
            var rect = new Rect(x, end, width, Math.Max(1, y - end));
            if (!extra) DrawNote(context, "hold", rect, 1, Brushes.MediumPurple);
            else
            {
                for (double row = Math.Max(0, end); row < Math.Min(_paintHeight, rect.Bottom);)
                {
                    double opacity = _scene!.LaneOpacity(Time(to - (row + 1) / _scale));
                    double bottom = OpacityBandEnd(row, Math.Min(_paintHeight, rect.Bottom), opacity, to);
                    double top = row;
                    row = bottom;
                    if (opacity <= 0) continue;
                    using (context.PushClip(new Rect(x, top, width, bottom - top)))
                        DrawNote(context, "hold", rect, opacity, Brushes.MediumPurple);
                }
            }
        }
        else DrawNote(context, "tap", new Rect(x, y - width / 6, width, width / 3),
            extra ? _scene!.LaneOpacity(note.Timing) : 1, Brushes.LightSkyBlue);
    }

    private double NoteWidth(string kind) => OverviewLayout.NoteWidth(_skin?.Info, kind);

    private void DrawNote(DrawingContext context, string name, Rect rect, double opacity, IBrush fallback)
    {
        using (context.PushOpacity(opacity))
        {
            if (_skin?.Images.TryGetValue(name, out Bitmap? image) == true) context.DrawImage(image, rect);
            else context.FillRectangle(fallback, rect);
        }
    }

    private Color ArcColor(NavigationNote note, double height)
    {
        string key = note.LineType == "true" ? "void" : note.LineType == "designant" ? "designant" : note.Color switch
        { 0 => "blue", 1 => "red", 2 => "green", _ => "unknown" };
        int level = (int)Math.Round(Math.Clamp(height, 0, 1) * 32);
        if (_colors.TryGetValue((key, level), out Color cached)) return cached;
        double h = level / 32.0;
        Color low = SkinColor(key + "Low", key == "blue" ? Colors.Turquoise : key == "red" ? Colors.HotPink : Colors.LightGreen);
        Color high = SkinColor(key + "High", low);
        Color color = key is "void" or "designant" ? SkinColor(key, Colors.SlateGray) : Color.FromArgb(
            (byte)(low.A + (high.A - low.A) * h), (byte)(low.R + (high.R - low.R) * h),
            (byte)(low.G + (high.G - low.G) * h), (byte)(low.B + (high.B - low.B) * h));
        color = Color.FromArgb((byte)(color.A * OverviewScene.HeightOpacity(h)), color.R, color.G, color.B);
        _colors[(key, level)] = color;
        return color;
    }

    private Color SkinColor(string key, Color fallback)
        => _skin?.Info.Colors.TryGetValue(key, out string? value) == true && Color.TryParse(value, out Color color) ? color : fallback;

    private double Time(double position) => _scene!.ScrollAxis.Timing(position);
    private double Y(double timing, double to) => (to - _scene!.ScrollAxis.Position(timing)) * _scale;
    private static bool IsScaled(NavigationNote n) => n.Color == 3 && n.Timing == n.EndTiming && n.YStart == n.YEnd && n.LineType == "false";
    private static int Layer(NavigationNote n) => n.LineType == "true" ? 5 : n.LineType == "designant" ? 4 : n.Color switch { 1 => 0, 0 => 1, 2 => 2, _ => 3 };
    private void DrawArcs(DrawingContext context, double from, double to)
    {
        foreach (var note in _visible.Where(n => n.Note.Kind == "arc" && IsScaled(n.Note)))
        {
            var n = note.Note;
            double width = Math.Abs(n.XEnd - n.XStart) * 2 * NoteWidth("arctap");
            if (width > 0) DrawNote(context, "arctap", new Rect(X((n.XStart + n.XEnd) / 2) - width / 2,
                Y(n.Timing, to) - NoteWidth("arctap") / 9, width, NoteWidth("arctap") * 2 / 9),
                OverviewScene.HeightOpacity(n.YStart), Brushes.Plum);
        }
        var paths = _visible.Where(n => n.Note.Kind == "arc" && !IsScaled(n.Note)).Select(_scene!.ArcPath).Distinct();
        foreach (var group in paths.GroupBy(p => (Layer: Layer(p.Style), p.Style.Color)).OrderBy(g => g.Key.Layer).ThenBy(g => g.Key.Color))
        {
            var strokes = group.Select(p => MakeStroke(p, from, to)).Where(s => s != null).Cast<ArcStroke>().ToArray();
            if (strokes.Length > 0) context.Custom(new ArcLayerDrawing(strokes, new Rect(0, 0, _width, _paintHeight), _dpiScale));
        }
    }
    private ArcStroke? MakeStroke(OverviewArcPath path, double from, double to)
    {
        OverviewPoint[] points = path.Points;
        var centers = new List<(Point Point, Color Color)>();
        double padding = OverviewLayout.LaneWidth / _scale;
        double timeFrom = Time(from - padding), timeTo = Time(to + padding);
        for (int i = 1; i < points.Length; i++)
        {
            OverviewPoint a = points[i - 1], b = points[i];
            if (b.Timing < timeFrom || a.Timing > timeTo) continue;
            if (b.Timing > a.Timing)
            {
                OverviewPoint original = a;
                OverviewPoint Blend(double time)
                {
                    double p = Math.Clamp((time - original.Timing) / (b.Timing - original.Timing), 0, 1);
                    return new OverviewPoint(time, original.X + (b.X - original.X) * p, original.Height + (b.Height - original.Height) * p);
                }
                if (a.Timing < timeFrom) a = Blend(timeFrom);
                if (b.Timing > timeTo) b = Blend(timeTo);
            }
            var first = (new Point(X(a.X), Y(a.Timing, to)), ArcColor(path.Style, a.Height));
            if (centers.Count == 0) centers.Add(first);
            var last = (new Point(X(b.X), Y(b.Timing, to)), ArcColor(path.Style, b.Height));
            if (centers[^1].Point != last.Item1) centers.Add(last);
        }
        double thickness = (path.Style.LineType == "true" ? 1 : OverviewLayout.LaneWidth / 6);
        if (centers.Count == 1) centers.Add((centers[0].Point + new Vector(0, 0.001), centers[0].Color));
        return centers.Count > 1 ? new ArcStroke(centers, thickness,
            points[0].Timing >= timeFrom, points[^1].Timing <= timeTo) : null;
    }

    private void DrawArcTaps(DrawingContext context, NavigationNote note, double from, double to)
    {
        double width = NoteWidth(note.Sfx ? "sfx" : "arctap");
        foreach (int timing in note.ArcTaps)
        {
            if (timing < Time(from - width / _scale) || timing > Time(to + width / _scale)) continue;
            double p = note.EndTiming == note.Timing ? 0 : Math.Clamp((double)(timing - note.Timing) / (note.EndTiming - note.Timing), 0, 1);
            OverviewPoint point = OverviewScene.At(note, p);
            DrawNote(context, note.Sfx ? "sfx" : "arctap", new Rect(X(point.X) - width / 2, Y(timing, to) - width / 9, width, width * 2 / 9),
                OverviewScene.HeightOpacity(point.Height), Brushes.Plum);
        }
    }

    private void DrawGrid(DrawingContext context, double from, double to)
    {
        var line = new Pen(new SolidColorBrush(Color.Parse("#606E6778")), 1);
        foreach (double time in _scene!.Annotations.Bars(Time(from), Time(to), 24 / _scale / _scene.ScrollAxis.Rate(Time(from))))
            context.DrawLine(line, new Point(X(-0.5) - 2, Y(time, to)),
                new Point(X(1.5) + 2, Y(time, to)));
    }

    private void DrawLabels(DrawingContext context, double from, double to, double height)
    {
        foreach (double time in _scene!.Annotations.Bars(Time(from - 25 / _scale), Time(to + 25 / _scale), 24 / _scale / _scene.ScrollAxis.Rate(Time(from))))
        {
            double y = Y(time, to);
            RightText(context, _scene.Annotations.ComboBefore(time).ToString(CultureInfo.InvariantCulture), Left - 12, y - 22);
            RightText(context, OverviewAnnotations.FormatTime(time), Left - 12, y - 11);
        }
        foreach (var timing in _scene.Annotations.BpmChanges)
        {
            double y = Y(timing.Timing, to);
            if (y < -15 || y > height + 15) continue;
            Text(context, timing.Bpm.ToString("0.##", CultureInfo.InvariantCulture),
                new Point(X(-0.5) + 3, y), Brushes.CornflowerBlue);
        }
        foreach (var rhythm in _scene.Annotations.Rhythms(Time(from - 12 / _scale), Time(to + 12 / _scale)))
        {
            double right = _scene.LaneOpacity(rhythm.Timing) > 0 ? X(2) : X(1.5);
            Text(context, rhythm.Text, new Point(right + 10, Y(rhythm.Timing, to) - 5), Brushes.LightGray);
        }
    }

    private void RightText(DrawingContext context, string value, double right, double top)
    {
        var text = Label(value, Brushes.LightGray);
        context.DrawText(text, new Point(right - text.Width, top));
    }

    private void Text(DrawingContext context, string text, Point point, IBrush brush)
        => context.DrawText(Label(text, brush), point);

    private FormattedText Label(string text, IBrush brush)
    {
        if (_labels.TryGetValue((text, brush), out var cached)) return cached;
        if (_labels.Count >= 1024) _labels.Clear();
        var label = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface("Consolas"), 10, brush);
        _labels[(text, brush)] = label;
        return label;
    }

    /// <summary>当前可拖动高亮的屏幕区域。</summary>
    public Rect ViewportRect()
    {
        if (Model == null || _scene == null || _scale <= 0) return default;
        return new Rect(Left, Model.AnchorBottom - Model.ViewportHeight, PlotRight - Left, Model.ViewportHeight);
    }

    private void SeekDraggedPointer(double y)
    {
        if (Model?.Scene == null) return;
        double point = Model.WindowTo() - (Math.Clamp(y, 0, Bounds.Height) + _dragOffset) / Model.PixelsPerUnit;
        Model.QueueSeek(Model.Scene.ScrollAxis.Timing(point));
    }
    /// <summary>双击后拖动滑块到边缘时，持续平移轨道视图。</summary>
    public void AdvanceDrag(double seconds)
    {
        if (_dragPointer == null || !_dragSlider || Model == null) return;
        double edge = 24;
        double speed = _dragY < edge ? Math.Clamp((edge - _dragY) / edge, 0, 2)
            : _dragY > Bounds.Height - edge ? -Math.Clamp((_dragY - Bounds.Height + edge) / edge, 0, 2) : 0;
        if (speed == 0) return;
        Model.Pan(speed * Model.AxisSpan * seconds * 0.6);
        _to = Model.WindowTo(); _sliderNeedsSeek = true; SeekDraggedPointer(_dragY); InvalidateVisual();
    }
    /// <inheritdoc />
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (Model?.Scene == null || _scale <= 0 || _dragPointer != null) return;
        var input = ShortcutGestureHelper.NavigationButton(e.GetCurrentPoint(this).Properties.PointerUpdateKind);
        if (input == NavigationInput.None || !ShortcutGestureHelper.TryNavigationModifiers(e.KeyModifiers, out var modifiers)) return;
        Point p = e.GetPosition(this);
        bool called = e.ClickCount == 2 && Model.MatchesNavigation(NavigationShortcutCatalog.SummonSlider, input, modifiers);
        bool grabbed = ViewportRect().Contains(p);
        _dragView = !called && Model.MatchesNavigation(NavigationShortcutCatalog.PanView, input, modifiers);
        _dragSlider = called || !_dragView && grabbed && Model.MatchesNavigation(NavigationShortcutCatalog.DragSlider, input, modifiers);
        bool track = !grabbed && Model.MatchesNavigation(NavigationShortcutCatalog.DragTrack, input, modifiers);
        if (!_dragView && !_dragSlider && !track) return;
        _dragY = p.Y; _dragPointer = e.Pointer; _dragInput = input;
        _dragOffset = !called && grabbed ? Model.AnchorBottom - p.Y : 0;
        _sliderNeedsSeek = called;
        if (_dragSlider) { Model.BeginDrag(); if (called) SeekDraggedPointer(p.Y); }
        else if (_dragView) Model.BeginViewDrag();
        e.Pointer.Capture(this); e.Handled = true;
    }
    /// <inheritdoc />
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragPointer != e.Pointer || Model == null) return;
        double y = e.GetPosition(this).Y;
        if (_dragSlider)
        {
            if (Math.Abs(y - _dragY) > 0.001) { _sliderNeedsSeek = true; SeekDraggedPointer(y); }
        }
        else if (_dragView) Model.PanViewByPixels(y - _dragY);
        else if (Math.Abs(y - _dragY) > 0.001) Model.ScrollByPixels(y - _dragY);
        _dragY = y; InvalidateVisual(); e.Handled = true;
    }
    /// <inheritdoc />
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragPointer != e.Pointer || Model == null) return;
        var released = ShortcutGestureHelper.NavigationButton(e.GetCurrentPoint(this).Properties.PointerUpdateKind);
        if (released != _dragInput) return;
        double y = e.GetPosition(this).Y;
        if (_dragSlider) { if (_sliderNeedsSeek || Math.Abs(y - _dragY) > 0.001) SeekDraggedPointer(y); Model.EndDrag(); }
        else if (_dragView) { Model.PanViewByPixels(y - _dragY); Model.EndViewDrag(); }
        else if (Math.Abs(y - _dragY) > 0.001) Model.ScrollByPixels(y - _dragY);
        _dragPointer = null; e.Pointer.Capture(null); e.Handled = true; InvalidateVisual();
    }
    /// <inheritdoc />
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _dragPointer = null; Model?.EndDrag(); Model?.EndViewDrag();
    }
    /// <summary>统一处理整个导航区域的滚轮输入，包括右侧滚动条上方。</summary>
    public void HandleNavigationWheel(PointerWheelEventArgs e)
    {
        if (Model?.Scene == null || e.Delta.Y == 0) return;
        double factor = Math.Pow(1.25, -e.Delta.Y);
        if (!ShortcutGestureHelper.TryNavigationModifiers(e.KeyModifiers, out var modifiers)) return;
        if (Model.MatchesNavigation(NavigationShortcutCatalog.ChangeVelocity, NavigationInput.Wheel, modifiers)) Model.Zoom(factor);
        else if (Model.MatchesNavigation(NavigationShortcutCatalog.ScrollTime, NavigationInput.Wheel, modifiers)) Model.ScrollByPixels(e.Delta.Y * Bounds.Height / 12);
        else if (Model.MatchesNavigation(NavigationShortcutCatalog.ZoomView, NavigationInput.Wheel, modifiers)) Model.ZoomView(factor, e.GetPosition(this).Y);
        InvalidateVisual(); e.Handled = true;
    }

    /// <inheritdoc />
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (!e.Handled) HandleNavigationWheel(e);
    }
}
