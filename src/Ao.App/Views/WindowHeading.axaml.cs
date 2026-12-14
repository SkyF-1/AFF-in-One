using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Ao.App.Views;

/// <summary>扩展标题栏中的窗口标识。系统已绘制标题时让出空间。</summary>
public partial class WindowHeading : UserControl
{
    /// <summary>窗口标题图标。</summary>
    public static readonly StyledProperty<Geometry?> GlyphProperty =
        AvaloniaProperty.Register<WindowHeading, Geometry?>(nameof(Glyph));

    /// <summary>窗口标题图标。</summary>
    public Geometry? Glyph
    {
        get => GetValue(GlyphProperty);
        set => SetValue(GlyphProperty, value);
    }

    /// <summary>创建标题。</summary>
    public WindowHeading() => InitializeComponent();

    private void OnTitlePressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.Pointer.IsPrimary || e.GetCurrentPoint(this).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed ||
            TopLevel.GetTopLevel(this) is not Window window) return;

        e.Handled = true;
        if (e.ClickCount == 2)
        {
            if (window.CanResize && window.CanMaximize)
                window.WindowState = window.WindowState == WindowState.Maximized
                    ? WindowState.Normal : WindowState.Maximized;
            return;
        }

        window.BeginMoveDrag(e);
    }
}
