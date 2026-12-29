using System.Globalization;
using System.IO.Compression;
using System.Text.Json;

namespace Ao.Core.Skins;

/// <summary>界面皮肤的数据。配色中未指定的项沿用 AO 默认配色。</summary>
public sealed record SkinPackage(string Id, string Name, string Version, string Author,
    IReadOnlyDictionary<string, string> Light, IReadOnlyDictionary<string, string> Dark,
    IReadOnlyDictionary<string, SkinArt> Artwork);

/// <summary>按指定画布尺寸和绘制顺序排列的装饰图层。</summary>
public sealed record SkinArt(int Width, int Height, IReadOnlyList<SkinLayer> Layers);

/// <summary>一条填充路径，仅允许色值或已知的配色键。</summary>
public sealed record SkinLayer(string Path, string Fill, double Opacity = 1);

internal static class SkinReader
{
    private const int MiB = 1024 * 1024;
    private static readonly HashSet<string> Brushes = new(StringComparer.Ordinal)
    {
        "FieldBackground", "ButtonSurface", "PopupBackground", "FocusBrush", "PrimaryBrush", "PrimaryHover",
        "ToolActiveBackground", "ToolActiveForeground", "ConnectedBrush", "ErrorForeground", "AppBackground",
        "MenuBackground", "PanelBackground", "PanelHeaderBackground", "HoverBackground", "PanelBorderBrush",
        "StrongForeground", "SubtleForeground", "MutedForeground", "TableHeaderForeground", "DropHighlight",
        "MenuFlyoutPresenterBackground", "MenuFlyoutPresenterBorderBrush", "MenuFlyoutItemForeground",
        "MenuFlyoutItemBackgroundPointerOver", "MenuFlyoutItemKeyboardAcceleratorTextForeground",
        "RibbonBackground", "RibbonForeground", "RibbonAccent", "PrimaryForeground"
    };

    // 安装时写入已检查的同一份字节，避免校验后重新打开来源文件。
    internal static SkinPackage Read(string path, out byte[] bytes)
    {
        if (!string.Equals(Path.GetExtension(path), ".aoskin", StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileName(path).Contains(':') || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException(Loc.Get("Skin.SelectARegularAoskinFile"));
        using (var stream = File.OpenRead(path))
        {
            if (stream.Length is < 4 or > 4 * MiB)
                throw new InvalidDataException(Loc.Get("Skin.InvalidSkinPackageOrLargerThan"));
            bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
        }

        try
        {
            using var zip = new ZipArchive(new MemoryStream(bytes, writable: false), ZipArchiveMode.Read);
            var manifest = zip.GetEntry("skin.json");
            var preview = zip.GetEntry("preview.png");
            if (manifest == null || manifest.Length is <= 0 or > MiB || preview?.Length > 2 * MiB ||
                zip.Entries.Count != (preview == null ? 1 : 2) || zip.Entries.Any(IsLink))
                throw new InvalidDataException(Loc.Get("Skin.OnlySkinJsonUpTo1"));

            // 不解包到磁盘，不加载预览图，不根据包内的路径打开其他文件。
            using var source = manifest.Open();
            var json = new byte[manifest.Length];
            source.ReadExactly(json);
            if (source.ReadByte() != -1) throw new InvalidDataException(Loc.Get("Skin.SkinManifestSizeDoesNotMatch"));
            int offset = json.AsSpan().StartsWith("\uFEFF"u8) ? 3 : 0;
            using var doc = JsonDocument.Parse(json.AsMemory(offset), new JsonDocumentOptions { MaxDepth = 8 });
            return Parse(doc.RootElement);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or
                                   FormatException or EndOfStreamException or ArgumentException)
        {
            throw new InvalidDataException(Loc.Get("Skin.InvalidManifest"), ex);
        }
    }

    private static bool IsLink(ZipArchiveEntry entry)
    {
        int flags = entry.ExternalAttributes;
        return (flags & (int)(FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 ||
               ((flags >> 16) & 0xf000) is not (0 or 0x8000);
    }

    private static SkinPackage Parse(JsonElement root)
    {
        CheckKeys(root, "schemaVersion", "id", "name", "version", "author", "light", "dark", "artwork");
        if (root.GetProperty("schemaVersion").GetInt32() != 1)
            throw new InvalidDataException(Loc.Get("Skin.UnsupportedSkinFormatVersion"));
        string id = Text(root, "id");
        if (!SkinCatalog.IsValidId(id)) throw new InvalidDataException(Loc.Get("Skin.InvalidOrReservedSkinID"));
        var artwork = new Dictionary<string, SkinArt>(StringComparer.Ordinal);
        if (root.TryGetProperty("artwork", out var graphics))
        {
            CheckKeys(graphics, "title", "panel", "corner", "action");
            foreach (var graphic in graphics.EnumerateObject())
                artwork.Add(graphic.Name, ReadArt(graphic.Value));
        }

        return new SkinPackage(id, Text(root, "name"), Text(root, "version"), Text(root, "author"),
            Palette(root.GetProperty("light")), Palette(root.GetProperty("dark")), artwork);
    }

    private static void CheckKeys(JsonElement obj, params string[] allowed)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in obj.EnumerateObject())
            if (!allowed.Contains(field.Name) || !seen.Add(field.Name))
                throw new InvalidDataException(Loc.Get("Skin.TheManifestContainsUnknownOrDuplicate"));
    }

    private static string Text(JsonElement obj, string key)
    {
        string? value = obj.GetProperty(key).GetString();
        if (string.IsNullOrWhiteSpace(value) || value.Length > 64 || value.Trim() != value ||
            value.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) is UnicodeCategory.Format or
                UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator))
            throw new InvalidDataException(Loc.Format("Skin.SkinFieldMustBeOneLine", key));
        return value;
    }

    private static bool IsColor(string? value) =>
        value is { Length: 7 or 9 } && value[0] == '#' && value.Skip(1).All(char.IsAsciiHexDigit);

    private static Dictionary<string, string> Palette(JsonElement obj)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in obj.EnumerateObject())
        {
            string? color = pair.Value.GetString();
            if (!Brushes.Contains(pair.Name) || !IsColor(color) || !result.TryAdd(pair.Name, color!))
                throw new InvalidDataException(Loc.Get("Skin.ThePaletteContainsAnUnknownName"));
        }
        return result;
    }

    private static SkinArt ReadArt(JsonElement art)
    {
        CheckKeys(art, "width", "height", "layers");
        int width = art.GetProperty("width").GetInt32(), height = art.GetProperty("height").GetInt32();
        var layers = art.GetProperty("layers");
        if (width is < 1 or > 4096 || height is < 1 or > 4096 || layers.GetArrayLength() is < 1 or > 64)
            throw new InvalidDataException(Loc.Get("Skin.CanvasDimensionsMustBe14096"));
        var result = new List<SkinLayer>();
        foreach (var layer in layers.EnumerateArray())
        {
            CheckKeys(layer, "path", "fill", "opacity");
            string fill = Text(layer, "fill");
            double opacity = layer.TryGetProperty("opacity", out var alpha) ? alpha.GetDouble() : 1;
            if ((!IsColor(fill) && !Brushes.Contains(fill)) || !double.IsFinite(opacity) || opacity is < 0 or > 1)
                throw new InvalidDataException(Loc.Get("Skin.InvalidLayerColorOrOpacity"));
            string path = layer.GetProperty("path").GetString() ?? "";
            if (!IsPath(path)) throw new InvalidDataException(Loc.Get("Skin.InvalidOrOversizedVectorPathOnly"));
            result.Add(new SkinLayer(path, fill, opacity));
        }
        return new SkinArt(width, height, result);
    }

    // 只接受有限范围的十进制绝对坐标，逐组检查指令参数，禁止引用、表达式或其他标记语言。
    private static bool IsPath(ReadOnlySpan<char> path)
    {
        if (path.Length is 0 or > 32768) return false;
        path = path.Trim();
        if (path.IsEmpty || path[0] != 'M') return false;
        int arity = 0, count = 0;
        while (!path.IsEmpty)
        {
            if (char.IsAsciiLetter(path[0]))
            {
                if (arity > 0 && (count == 0 || count % arity != 0)) return false;
                if (arity == 0 && path[0] != 'M') return false;
                arity = path[0] switch
                {
                    'H' or 'V' => 1, 'M' or 'L' => 2, 'Q' => 4, 'C' => 6, 'Z' => 0, _ => -1
                };
                if (arity < 0) return false;
                count = 0;
                path = path[1..].TrimStart();
                continue;
            }
            if (arity == 0) return false;
            if (path[0] == ',')
            {
                if (count == 0) return false;
                path = path[1..].TrimStart();
                if (path.IsEmpty) return false;
            }
            int n = path[0] is '-' or '+' ? 1 : 0;
            while (n < path.Length && (char.IsAsciiDigit(path[n]) || path[n] == '.')) n++;
            if (n is 0 or > 24 || !double.TryParse(path[..n], NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out var value) || Math.Abs(value) > 16384) return false;
            count++;
            path = path[n..].TrimStart();
        }
        return arity == 0 || count != 0 && count % arity == 0;
    }
}
