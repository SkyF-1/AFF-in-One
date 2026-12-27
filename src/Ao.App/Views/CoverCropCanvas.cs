using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Ao.App.Views;

/// <summary>裁剪框固定在控件中央。选区使用原图像素坐标，不随窗口大小改变。</summary>
public sealed class CoverCropCanvas : Control
{
    private static readonly IBrush Shade = new SolidColorBrush(Color.FromArgb(165, 0, 0, 0));
    private static readonly Pen Outline = new(Brushes.White, 1.5);
    private static readonly Pen Guide = new(new SolidColorBrush(Color.FromArgb(125, 255, 255, 255)));
    private Bitmap? _image;
    private IPointer? _pointer;
    private Point _last;

    internal Rect Selection { get; private set; }
    internal double Zoom { get; private set; } = 1;
    internal event Action? Changed;

    private Rect Frame
    {
        get
        {
            double side = Math.Max(1, Math.Min(Bounds.Width, Bounds.Height) - 40);
            return new((Bounds.Width - side) / 2, (Bounds.Height - side) / 2, side, side);
        }
    }

    internal void SetImage(Bitmap image)
    {
        _image = image;
        Zoom = 1;
        double side = Math.Min(image.Size.Width, image.Size.Height);
        Select((image.Size.Width - side) / 2, (image.Size.Height - side) / 2, side);
    }

    private void Select(double x, double y, double side)
    {
        if (_image == null) return;
        Selection = new(Math.Clamp(x, 0, _image.Size.Width - side),
            Math.Clamp(y, 0, _image.Size.Height - side), side, side);
        InvalidateVisual();
        Changed?.Invoke();
    }

    internal void SetZoom(double zoom, Point? anchor = null)
    {
        zoom = Math.Clamp(zoom, 1, 8);
        if (_image == null || Zoom == zoom) return;
        Zoom = zoom;
        var frame = Frame;
        var origin = (anchor ?? frame.Center) - frame.Position;
        double side = Math.Min(_image.Size.Width, _image.Size.Height) / zoom;
        double delta = (Selection.Width - side) / frame.Width;
        Select(Selection.X + origin.X * delta, Selection.Y + origin.Y * delta, side);
    }

    /// <inheritdoc/>
    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (_image == null) return;
        var frame = Frame;
        double scale = frame.Width / Selection.Width;
        var size = _image.Size;
        var image = new Rect(frame.X - Selection.X * scale, frame.Y - Selection.Y * scale,
            size.Width * scale, size.Height * scale);
        context.DrawImage(_image, image);
        context.FillRectangle(Shade, new(0, 0, Bounds.Width, frame.Top));
        context.FillRectangle(Shade, new(0, frame.Bottom, Bounds.Width, frame.Top));
        context.FillRectangle(Shade, new(0, frame.Y, frame.X, frame.Height));
        context.FillRectangle(Shade, new(frame.Right, frame.Y, frame.X, frame.Height));
        context.DrawRectangle(null, Outline, frame);
        if (_pointer == null) return;
        for (int i = 1; i < 3; i++)
        {
            double x = frame.X + frame.Width * i / 3;
            double y = frame.Y + frame.Height * i / 3;
            context.DrawLine(Guide, new(x, frame.Top), new(x, frame.Bottom));
            context.DrawLine(Guide, new(frame.Left, y), new(frame.Right, y));
        }
    }

    internal void RenderPreview(DrawingContext context, Rect target)
    {
        if (_image != null) context.DrawImage(_image, Selection, target);
    }

    /// <inheritdoc/>
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        SetZoom(Zoom * Math.Pow(1.12, e.Delta.Y), e.GetPosition(this));
        e.Handled = true;
    }

    /// <inheritdoc/>
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_image == null || _pointer != null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        Focus();
        _last = e.GetPosition(this);
        _pointer = e.Pointer;
        _pointer.Capture(this);
        InvalidateVisual();
        e.Handled = true;
    }

    /// <inheritdoc/>
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_pointer != e.Pointer) return;
        var position = e.GetPosition(this);
        var offset = (_last - position) * (Selection.Width / Frame.Width);
        _last = position;
        Select(Selection.X + offset.X, Selection.Y + offset.Y, Selection.Width);
        e.Handled = true;
    }

    /// <inheritdoc/>
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_pointer != e.Pointer) return;
        _pointer.Capture(null);
        e.Handled = true;
    }

    /// <inheritdoc/>
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        _pointer = null;
        InvalidateVisual();
        base.OnPointerCaptureLost(e);
    }
}

/// <summary>直接显示同一选区，拖动时不重新编码缩略图。</summary>
public sealed class CoverCropPreview : Control
{
    internal CoverCropCanvas? Crop { get; set; }

    /// <inheritdoc/>
    public override void Render(DrawingContext context)
    {
        base.Render(context);
        Crop?.RenderPreview(context, new Rect(Bounds.Size));
    }
}
