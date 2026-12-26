using System.Globalization;
using Ao.App.ViewModels;
using Ao.Core.Navigation;
using Avalonia;
using Avalonia.Input;
using Avalonia.Media;

namespace Ao.App.Views;

public sealed partial class OverviewCanvas
{
    private sealed class RangeDrag(OverviewScene scene, double y, int anchor, bool handle, bool select, bool append)
    {
        internal readonly OverviewScene Scene = scene;
        internal readonly double StartY = y;
        internal readonly int Anchor = anchor;
        internal readonly bool Handle = handle, Select = select, Append = append;
        internal bool Moved;
        internal int Tip = anchor;
        internal (int From, int To) Range => (Math.Min(Anchor, Tip), Math.Max(Anchor, Tip));
    }

    private RangeDrag? _rangeDrag;
    private bool _rangeShift;

    // 框选结束后仍按住的 Shift 属于这次鼠标手势。鼠标操作仍读取真实修饰键。
    internal KeyModifiers ShortcutModifiers(KeyModifiers modifiers)
    {
        if (!modifiers.HasFlag(KeyModifiers.Shift)) ResetRangeShift();
        return _rangeShift && _rangeDrag == null ? modifiers & ~KeyModifiers.Shift : modifiers;
    }

    internal void ResetRangeShift() => _rangeShift = false;

    /// <inheritdoc />
    protected override void OnLostFocus(Avalonia.Interactivity.RoutedEventArgs e)
    {
        ResetRangeShift();
        base.OnLostFocus(e);
    }

    private double? _hoverY;
    private bool _freeTiming;
    private static readonly IBrush Amber = new SolidColorBrush(Color.Parse("#F4BF66"));
    private static readonly IPen Marker = new Pen(Amber, 1);
    private static readonly IPen Tick = new Pen(new SolidColorBrush(Color.Parse("#909E9AA9")), 1);
    private static readonly IBrush Highlight = new SolidColorBrush(Color.Parse("#24F4BF66"));
    private static readonly IBrush Badge = new SolidColorBrush(Color.Parse("#FF493624"));
    private const double Left = OverviewLayout.Left;

    private static int LowerBound(OverviewViewModel model, double ms)
    {
        var grid = model.Grid;
        int lo = 0, hi = grid.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (grid[mid].Timing < ms) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    private int PickTime(double y)
    {
        var model = Model!;
        var scene = model.Scene!;
        var axis = scene.ScrollAxis;
        double position = model.WindowTo() - Math.Clamp(y, 0, Bounds.Height) / model.PixelsPerUnit;
        double time = Math.Clamp(axis.Timing(position), scene.MinTime, scene.MaxTime);
        var grid = model.Grid;
        if (!_freeTiming && model.State?.BeatlineEnabled == true && grid.Count > 0)
        {
            int i = LowerBound(model, time);
            // 比较屏幕距离，BPM 变化两侧的同一毫秒间隔并不等长。
            if (i > 0 && (i == grid.Count ||
                position - axis.Position(grid[i - 1].Timing) <= axis.Position(grid[i].Timing) - position)) --i;
            int snapped = grid[i].Timing;
            // 谱首负时间或最后一拍以外仍允许选择整段。
            if (time >= grid[0].Timing && time <= grid[^1].Timing) time = snapped;
        }
        return (int)Math.Round(time);
    }

    private void UpdateRulerHover(Point point, KeyModifiers modifiers)
    {
        _freeTiming = modifiers.HasFlag(KeyModifiers.Alt);
        double? hover = point.X >= 0 && point.X < Left && point.Y >= 0 && point.Y <= Bounds.Height ? point.Y : null;
        if (hover == null && _hoverY == null) return;
        _hoverY = hover;
        InvalidateVisual();
    }

    /// <inheritdoc />
    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _hoverY = null;
        InvalidateVisual();
    }

    /// <inheritdoc />
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape && CancelRangeDrag()) e.Handled = true;
        if (e.Key is Key.LeftAlt or Key.RightAlt) SetFreeTiming(true);
    }

    /// <inheritdoc />
    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e.Key is Key.LeftShift or Key.RightShift) ResetRangeShift();
        if (e.Key is Key.LeftAlt or Key.RightAlt) SetFreeTiming(false);
    }

    private void SetFreeTiming(bool value)
    {
        _freeTiming = value;
        if (_rangeDrag != null) UpdateRange(_dragY);
        InvalidateVisual();
    }

    private bool BeginRange(Point p, NavigationInput input, NavigationModifiers modifiers)
    {
        var model = Model!;
        var scene = model.Scene!;
        bool Match(string id) => model.MatchesNavigation(id, input, modifiers);
        bool ruler = p.X < Left;
        string? ActionForPoint() => ruler
            ? Match(NavigationShortcutCatalog.TimeRange) ? NavigationShortcutCatalog.TimeRange : null
            : Match(NavigationShortcutCatalog.SelectRange) ? NavigationShortcutCatalog.SelectRange
            : Match(NavigationShortcutCatalog.AppendRange) ? NavigationShortcutCatalog.AppendRange : null;
        _freeTiming = modifiers.HasFlag(NavigationModifiers.Alt);
        string? action = ActionForPoint();
        if (_freeTiming && action == null)
        {
            modifiers &= ~NavigationModifiers.Alt;
            action = ActionForPoint();
        }
        if (action == null) return false;
        model.BeginViewDrag();
        _hoverY = ruler ? p.Y : null;
        int anchor = PickTime(p.Y);
        bool handle = false;
        if (ruler && p.X >= Left - 15 && model.TimeRange is { } range)
        {
            double Distance(int time) => Math.Abs((model.WindowTo() - scene.ScrollAxis.Position(time)) * model.PixelsPerUnit - p.Y);
            double a = Distance(range.From), b = Distance(range.To);
            if (Math.Min(a, b) <= 7)
            {
                handle = true;
                anchor = a <= b ? range.To : range.From;
            }
        }
        _rangeDrag = new RangeDrag(scene, p.Y, anchor, handle, !ruler, action == NavigationShortcutCatalog.AppendRange)
            { Tip = PickTime(p.Y) };
        _rangeShift = !ruler && modifiers.HasFlag(NavigationModifiers.Shift);
        return true;
    }

    private bool RangeStillValid() => Model?.Scene is { } scene && _rangeDrag?.Scene == scene &&
        Model.State?.ChartId == scene.Snapshot.ChartId && Model.State.Revision == scene.Snapshot.Revision &&
        Model.State.ScrollGroup == scene.Snapshot.ScrollGroup;

    private void UpdateRange(double y)
    {
        if (_rangeDrag is not { } drag || !RangeStillValid()) return;
        drag.Moved |= Math.Abs(y - drag.StartY) >= (drag.Handle ? 1 : 4);
        drag.Tip = PickTime(y);
        InvalidateVisual();
    }

    private void FinishRange(double y, KeyModifiers modifiers)
    {
        var drag = _rangeDrag!;
        var model = Model!;
        bool carryShift = _rangeShift && modifiers.HasFlag(KeyModifiers.Shift);
        ResetRangeShift();
        if (RangeStillValid())
        {
            UpdateRange(y);
            if (!drag.Moved && !drag.Select && !drag.Handle) model.QueueSeek(drag.Tip);
            if (drag.Moved)
            {
                var (from, to) = drag.Range;
                model.SetTimeRange(from, to);
                if (drag.Select && from < to)
                {
                    _rangeShift = carryShift;
                    _ = model.SelectRangeAsync(drag.Scene, from, to, drag.Append);
                }
            }
        }
        _rangeDrag = null;
        model.EndViewDrag();
    }

    internal bool CancelRangeDrag()
    {
        if (_rangeDrag == null) return false;
        ResetRangeShift();
        _rangeDrag = null;
        var pointer = _dragPointer;
        _dragPointer = null;
        Model?.EndViewDrag();
        pointer?.Capture(null);
        InvalidateVisual();
        return true;
    }

    // 独立绘制交互层，不把动态刻度、手柄和时间标签烘入轨道缓存。
    private void DrawRuler(DrawingContext context, OverviewViewModel model, OverviewScene scene)
    {
        double top = model.WindowTo(), scale = model.PixelsPerUnit;
        double Y(int timing) => (top - scene.ScrollAxis.Position(timing)) * scale;
        double right = OverviewLayout.PixelX(scene.MaxX, scene.HasExtendedLanes);
        bool active = _hoverY != null || _rangeDrag != null;
        if (active)
        {
            int i = LowerBound(model, scene.ScrollAxis.Timing(top - Bounds.Height / scale));
            double previous = Bounds.Height + 6;
            for (; i < model.Grid.Count; i++)
            {
                var marker = model.Grid[i];
                double y = Y(marker.Timing);
                if (y < 0) break;
                if (previous - y < 4) continue;
                context.DrawLine(Tick, new Point(Left - (marker.Importance == 0 ? 9 : 5), y), new Point(Left, y));
                previous = y;
            }
        }

        var range = _rangeDrag is { Moved: true } drag ? drag.Range : model.TimeRange;
        if (range is { } span && span.From < span.To)
        {
            double a = Y(span.To), b = Y(span.From);
            if (active)
            {
                context.FillRectangle(Highlight, new Rect(Left, a, right - Left, b - a));
                context.DrawLine(Marker, new Point(Left, a), new Point(right, a));
                context.DrawLine(Marker, new Point(Left, b), new Point(right, b));
            }
            context.DrawLine(Marker, new Point(Left - 6, a), new Point(Left - 6, b));
            void DrawEnd(double y)
            {
                context.DrawLine(Marker, new Point(Left - 6, y), new Point(Left, y));
                if (active) context.FillRectangle(Amber, new Rect(Left - 10, y - 2.5, 10, 5), 1);
            }
            DrawEnd(a);
            DrawEnd(b);
        }

        if (!active) return;
        int ms = _rangeDrag?.Tip ?? PickTime(_hoverY!.Value);
        double line = Y(ms);
        if (_rangeDrag?.Moved != true) context.DrawLine(Marker, new Point(Left, line), new Point(right, line));
        long t = Math.Abs((long)ms);
        string value = (ms < 0 ? "-" : "") + FormattableString.Invariant($"{t / 60000}:{t / 1000 % 60:00}.{t % 1000:000}");
        bool duration = _rangeDrag?.Moved == true;
        double labelY = Math.Clamp(line - 8, 0, Math.Max(0, Bounds.Height - (duration ? 31 : 16)));
        DrawTimeLabel(context, value, labelY);
        if (duration && range is { } selected)
            DrawTimeLabel(context, FormattableString.Invariant($"{(selected.To - (double)selected.From) / 1000:0.000} s"), labelY + 15);
    }

    private static void DrawTimeLabel(DrawingContext context, string value, double y)
    {
        var label = new FormattedText(value, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface("Consolas"), Math.Min(10, 82.0 / value.Length), Amber);
        context.FillRectangle(Badge, new Rect(1, y, Left - 13, 15), 2);
        context.DrawText(label, new Point((Left - 11 - label.Width) / 2, y + (15 - label.Height) / 2));
    }
}
