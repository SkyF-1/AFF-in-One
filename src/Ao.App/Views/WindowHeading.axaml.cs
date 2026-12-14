using Avalonia;
using Avalonia.Controls;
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
}
