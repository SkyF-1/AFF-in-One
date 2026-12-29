using Ao.Core.Skins;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace Ao.App;

/// <summary>界面皮肤只覆盖应用资源，不接触 A+ 的谱面皮肤或导览缓存。</summary>
internal sealed class InterfaceSkins(IResourceDictionary resources, SkinCatalog catalog)
{
    private ResourceDictionary? _active;
    internal string CurrentId { get; private set; } = "";

    internal string? Apply(string id, bool reload = false)
    {
        if (!reload && id == CurrentId) return null;
        string? warning = null;
        ResourceDictionary? next = null;
        try
        {
            if (id.Length != 0)
            {
                var skin = catalog.Load(id);
                // 两套资源都解析成功后再发布，避免切换过程中留下半套皮肤。
                next = new ResourceDictionary
                {
                    ThemeDictionaries =
                    {
                        [ThemeVariant.Light] = Palette(skin, ThemeVariant.Light, skin.Light),
                        [ThemeVariant.Dark] = Palette(skin, ThemeVariant.Dark, skin.Dark)
                    }
                };
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                                    or FormatException or ArgumentException or InvalidOperationException or OverflowException)
        {
            warning = Loc.Format("Skin.RestoreDefault", id, ex.Message);
        }

        // 新资源优先于原资源，取消预览时直接移除覆盖层。
        if (next != null) resources.MergedDictionaries.Add(next);
        if (_active != null) resources.MergedDictionaries.Remove(_active);
        _active = next;
        CurrentId = next == null ? "" : id;
        return warning;
    }

    private ResourceDictionary Palette(SkinPackage package, ThemeVariant variant,
        IReadOnlyDictionary<string, string> colors)
    {
        var palette = new ResourceDictionary();
        foreach (var (key, value) in colors)
            palette[key] = new SolidColorBrush(Color.Parse(value));

        Color Resolve(string key)
        {
            if (key.StartsWith('#')) return Color.Parse(key);
            if (palette.TryGetValue(key, out var brush) && brush is ISolidColorBrush solid) return solid.Color;
            foreach (var defaults in resources.MergedDictionaries.Reverse())
                if (defaults != _active && defaults.TryGetResource(key, variant, out var original)
                    && original is ISolidColorBrush fallback)
                    return fallback.Color;
            throw new InvalidDataException(Loc.Format("Skin.UndefinedColor", key));
        }

        // Fluent 的选中态和强调按钮使用模板自己的颜色资源。
        if (colors.ContainsKey("PrimaryBrush"))
        {
            var ink = new SolidColorBrush(Resolve("PrimaryForeground"));
            foreach (string state in new[] { "", "PointerOver", "Pressed" })
            {
                var fill = new SolidColorBrush(Resolve(state == "PointerOver" ? "PrimaryHover" : "PrimaryBrush"));
                palette["AccentButtonBackground" + state] = fill;
                palette["AccentButtonForeground" + state] = ink;
                palette["RadioButtonOuterEllipseCheckedFill" + state] = fill;
                palette["RadioButtonOuterEllipseCheckedStroke" + state] = fill;
                palette["RadioButtonCheckGlyphFill" + state] = ink;
                palette["CheckBoxCheckBackgroundFillChecked" + state] = fill;
                palette["CheckBoxCheckGlyphForegroundChecked" + state] = ink;
            }
        }
        var focus = Resolve("FocusBrush");
        Color Tint(byte alpha) => Color.FromArgb(alpha, focus.R, focus.G, focus.B);
        palette["FocusShadow"] = new BoxShadows(new BoxShadow { Spread = 2, Color = Tint(34) });
        palette["WaveEdge"] = new SolidColorBrush(focus);
        palette["WaveMask"] = new SolidColorBrush(Tint(48));
        bool ribbon = colors.ContainsKey("RibbonBackground");
        palette["PanelRadius"] = new CornerRadius(ribbon ? 3 : 9);
        palette["RibbonForeground"] = new SolidColorBrush(Resolve(ribbon ? "RibbonForeground" : "StrongForeground"));
        palette["RibbonIcon"] = new SolidColorBrush(Resolve(ribbon ? "RibbonForeground" : "SubtleForeground"));
        if (ribbon) palette["RibbonPadding"] = new Thickness(12, 0, 26, 0);

        foreach (var (slot, art) in package.Artwork)
        {
            string key = slot switch
            {
                "title" => "SkinTitleArt",
                "panel" => "SkinPanelArt",
                "corner" => "SkinCornerArt",
                "action" => "SkinActionArt",
                _ => throw new InvalidDataException(Loc.Get("Skin.UnsupportedDecorationPosition"))
            };
            var bounds = new Rect(0, 0, art.Width, art.Height);
            var group = new DrawingGroup();
            group.Children.Add(new GeometryDrawing { Brush = Brushes.Transparent, Geometry = new RectangleGeometry(bounds) });
            foreach (var layer in art.Layers)
            {
                var brush = new SolidColorBrush(Resolve(layer.Fill)) { Opacity = layer.Opacity };
                group.Children.Add(new GeometryDrawing { Brush = brush, Geometry = StreamGeometry.Parse(layer.Path) });
            }
            palette[key] = new DrawingBrush(group)
            {
                SourceRect = new RelativeRect(bounds, RelativeUnit.Absolute),
                Stretch = slot switch
                {
                    "corner" => Stretch.Uniform,
                    "action" => Stretch.Fill,
                    _ => Stretch.UniformToFill
                },
                AlignmentX = slot == "title" ? AlignmentX.Center : AlignmentX.Right,
                AlignmentY = slot == "corner" ? AlignmentY.Bottom : AlignmentY.Center
            };
        }
        return palette;
    }
}
