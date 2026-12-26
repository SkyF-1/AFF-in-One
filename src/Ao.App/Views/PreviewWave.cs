using System.Globalization;
using Ao.App.Library;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Ao.App.Views;

/// <summary>按音频实际时长绘制波形和可移动的试听区间。</summary>
public sealed class PreviewWave : Control
{
    private enum Drag { None, Start, End, Move, New }
    private Drag _drag;
    private int _anchor, _cursor;
    private double _down;
    private bool _moved;
    private PreviewRange _original, _range;
    private PreviewAudio? _audio;
    private int _left, _span;
    private IPointer? _pointer;
    private static readonly IBrush Mask = new SolidColorBrush(Color.Parse("#3029AFBE"));
    private static readonly IBrush Edge = new SolidColorBrush(Color.Parse("#2299AC"));
    private static readonly IBrush Head = new SolidColorBrush(Color.Parse("#EBA043"));

    internal event Action<PreviewRange>? RangeChanged;
    internal event Action<int>? Seek;
    internal Func<int, int>? Snap { get; set; }
    internal PreviewAudio? Audio { get => _audio; set { _audio = value; ResetZoom(); } }
    internal PreviewRange Range { get => _range; set { _range = value; InvalidateVisual(); } }
    internal int Playhead { get => _cursor; set { _cursor = value; InvalidateVisual(); } }
    internal static string Stamp(int ms) => $"{ms / 60000}:{ms / 1000 % 60:00}.{ms % 1000:000}";

    internal void ResetZoom()
    {
        _left = 0;
        _span = _audio?.Duration ?? 1;
        InvalidateVisual();
    }
    internal int VisibleDuration => _span;
    private double X(int time) => 10 + (time - _left) * (Bounds.Width - 20) / _span;
    private int Time(double x) => _left + (int)Math.Round(Math.Clamp((x - 10) / Math.Max(1, Bounds.Width - 20), 0, 1) * _span);

    /// <inheritdoc/>
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (_audio == null || _pointer != null || e.Delta.Y == 0) return;
        double x = e.GetPosition(this).X;
        int anchor = Time(x), length = _audio.Duration;
        _span = Math.Clamp((int)Math.Round(_span * (e.Delta.Y > 0 ? 0.65 : 1 / 0.65)), Math.Min(500, length), length);
        _left = Math.Clamp(_left + anchor - Time(x), 0, length - _span);
        InvalidateVisual();
        e.Handled = true;
    }
    private IBrush Brush(string key) => this.TryFindResource(key, ActualThemeVariant, out var brush) && brush is IBrush b ? b : Brushes.Gray;

    /// <inheritdoc/>
    public override void Render(DrawingContext context)
    {
        base.Render(context);
        double w = Bounds.Width, h = Bounds.Height - 23;
        if (w < 30 || h < 40) return;
        context.DrawRectangle(Brush("FieldBackground"), null, new Rect(0, 0, w, h), 5, 5);
        if (_audio == null) return;
        var normal = Brush("SubtleForeground");
        var accent = Brush("ToolActiveForeground");
        var data = _audio.Peaks;
        double a = X(_range.Start), b = X(_range.End);
        if (b > a) context.FillRectangle(Mask, new Rect(a, 0, b - a, h).Intersect(new Rect(0, 0, w, h)));
        int bars = (int)((w - 20) / 3);
        for (int i = 0; i < bars; i++)
        {
            int Index(int bar) => (int)((_left + (double)_span * bar / bars) / _audio.Duration * data.Count);
            int start = Math.Min(Index(i), data.Count - 1);
            int end = Index(i + 1);
            float peak = data[start];
            for (int j = start + 1; j < end; j++) peak = Math.Max(peak, data[j]);
            double height = Math.Max(2, peak * (h - 16));
            double x = 10 + i * (w - 20) / bars;
            context.FillRectangle(x >= a && x <= b ? accent : normal, new Rect(x, (h - height) / 2, 2, height));
        }
        for (int tick = 0; tick <= 4; tick++)
        {
            int ms = _left + _span * tick / 4;
            var label = new FormattedText(_span == _audio.Duration && _span > 20000 ? $"{ms / 60000}:{ms / 1000 % 60:00}" : Stamp(ms), CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, Typeface.Default, 11, normal);
            context.DrawText(label, new Point(Math.Clamp(X(ms) - label.Width / 2, 0, w - label.Width), h + 5));
        }
        foreach (double x in new[] { a, b })
        {
            if (x < 0 || x > w) continue;
            context.FillRectangle(Edge, new Rect(x - 1, 0, 2, h));
            context.DrawRectangle(Edge, null, new Rect(x - 7, h / 2 - 17, 14, 34), 3, 3);
            context.FillRectangle(Brushes.White, new Rect(x - 2, h / 2 - 6, 1, 12));
            context.FillRectangle(Brushes.White, new Rect(x + 1, h / 2 - 6, 1, 12));
        }
        if (Playhead >= _left && Playhead <= _left + _span)
            context.FillRectangle(Head, new Rect(X(Playhead) - 1, 0, 2, h));
    }

    private Drag Hit(double x)
    {
        var a = X(_range.Start);
        var b = X(_range.End);
        if (Math.Min(Math.Abs(x - a), Math.Abs(x - b)) <= 10)
            return Math.Abs(x - a) <= Math.Abs(x - b) ? Drag.Start : Drag.End;
        return x > a && x < b ? Drag.Move : Drag.New;
    }

    /// <inheritdoc/>
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_audio == null || _pointer != null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        Focus();
        _down = e.GetPosition(this).X;
        _drag = e.KeyModifiers.HasFlag(KeyModifiers.Control) ? Drag.New : Hit(_down);
        _anchor = Time(_down);
        _original = _range;
        _moved = false;
        _pointer = e.Pointer;
        _pointer.Capture(this);
        e.Handled = true;
    }

    /// <inheritdoc/>
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_audio == null) return;
        double x = e.GetPosition(this).X;
        if (_pointer != e.Pointer)
        {
            var kind = Hit(x);
            var cursor = kind is Drag.Start or Drag.End ? StandardCursorType.SizeWestEast :
                kind == Drag.Move ? StandardCursorType.SizeAll : StandardCursorType.Cross;
            if (_lastCursor != cursor) { _lastCursor = cursor; Cursor = new Cursor(cursor); }
            return;
        }
        if (!_moved && Math.Abs(x - _down) < 2) return;
        _moved = true;
        int SnapTime(int ms) => e.KeyModifiers.HasFlag(KeyModifiers.Alt) ? ms : Snap?.Invoke(ms) ?? ms;
        int time = Time(x), duration = _audio.Duration;
        var range = _drag switch
        {
            Drag.Start => _original with { Start = Math.Clamp(SnapTime(time), 0, _original.End - 1) },
            Drag.End => _original with { End = Math.Clamp(SnapTime(time), _original.Start + 1, duration) },
            Drag.Move => _original.Slide(SnapTime(_original.Start + time - _anchor) - _original.Start, duration),
            _ => new PreviewRange(Math.Min(SnapTime(_anchor), SnapTime(time)), Math.Max(SnapTime(_anchor), SnapTime(time)))
        };
        if (range.Duration > 0) RangeChanged?.Invoke(range);
        e.Handled = true;
    }
    private StandardCursorType? _lastCursor;

    /// <inheritdoc/>
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (e.Pointer != _pointer) return;
        if (!_moved) Seek?.Invoke(_anchor);
        _pointer = null;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    /// <inheritdoc/>
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        _pointer = null;
        _drag = Drag.None;
        base.OnPointerCaptureLost(e);
    }
}
