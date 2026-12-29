using System.IO.Compression;
using System.Text.Json.Nodes;
using SkiaSharp;
using static Ao.App.Library.LibraryPath;

namespace Ao.App.Library;

internal enum ExportKind { Shell, Zip, Folder, Slst, Aff }

internal sealed record SongPackage(Song Source, string Id, JsonObject Metadata, Dictionary<string, string> Files)
{
    internal static SongPackage Prepare(Song song, int? onlySource = null, bool requireAssets = true)
    {
        var data = Slst.For(song);
        string id = Slst.Validate(data, requireAssets);
        var files = new Dictionary<string, string>(Comparer);
        void Add(string source, string target, bool required = false)
        {
            string path = Path.Combine(song.Folder, source);
            if (!File.Exists(path))
            {
                if (required) throw new IOException(Loc.Format("Package.IsMissing", song.Title, source));
                return;
            }
            var file = new FileInfo(path);
            if (file.Attributes.HasFlag(FileAttributes.ReparsePoint) || file.Length == 0)
                throw new IOException(Loc.Format("Package.InvalidAsset", path));
            files.Add(target, path);
        }

        var levels = new Dictionary<int, JsonObject>();
        foreach (var level in song.Levels)
        {
            int source = level.Number;
            if (onlySource != null && source != onlySource) continue;
            int n = song.Destination(source);
            if (n is < 0 or > 4) continue;
            if (levels.ContainsKey(n)) throw new InvalidDataException(Loc.Format("Package.DuplicateExportDifficulty", n));
            levels[n] = Slst.Level(data, n)?.DeepClone().AsObject() ?? Slst.EmptyLevel(n);
            if (!requireAssets) continue;
            foreach (string suffix in new[] { ".aff", ".ogg", ".jpg", "_256.jpg" })
                Add(source + suffix, n + suffix, suffix == ".aff");
            foreach (string suffix in new[] { ".jpg", "_256.jpg" })
                Add($"1080_{source}{suffix}", $"1080_{n}{suffix}");
        }
        if (levels.Count == 0) throw new InvalidDataException(Loc.Get("Package.TheSelectedDifficultyIsExcludedFrom"));
        if (onlySource == null)
            foreach (var item in data["difficulties"]!.AsArray().OfType<JsonObject>())
            {
                int n = Slst.Number(item["ratingClass"], Loc.Get("Export.DifficultyIndex"));
                if (Slst.Number(item["rating"], Loc.Get("Slst.Rating")) > 0 && !levels.ContainsKey(n))
                    throw new InvalidDataException(Loc.Format("Package.MissingDifficultyFile", n));
            }
        if (requireAssets)
        {
            if (!levels.Values.Any(v => Slst.Number(v["rating"], Loc.Get("Slst.Rating")) > 0))
                throw new InvalidDataException(Loc.Get("Package.SetAtLeastOnePlayableRating"));
            Add("base.ogg", "base.ogg", true);
            Add("base.jpg", "base.jpg", true);
            foreach (var file in new[] { "base_256.jpg", "1080_base.jpg", "1080_base_256.jpg", "preview.ogg" })
                Add(file, file);
        }
        var array = new JsonArray();
        for (int i = 0; i <= Math.Max(2, levels.Keys.Max()); i++)
        {
            var old = Slst.Level(data, i);
            array.Add(levels.GetValueOrDefault(i) ?? (old != null && Slst.Number(old["rating"], Loc.Get("Slst.Rating")) <= 0
                ? old.DeepClone().AsObject() : Slst.EmptyLevel(i)));
        }
        data["difficulties"] = array;
        return new(song, id, data, files);
    }

    public string SingleList() => new JsonObject { ["songs"] = new JsonArray(Metadata.DeepClone()) }.ToJsonString(Slst.Format);

    public void WriteNew(string folder, bool withSlst, CancellationToken ct)
    {
        Directory.CreateDirectory(folder);
        foreach (var (name, source) in Files)
        {
            ct.ThrowIfCancellationRequested();
            File.Copy(source, Path.Combine(folder, name));
        }
        if (!Files.ContainsKey("base_256.jpg"))
        {
            using var image = SKBitmap.Decode(Path.Combine(folder, "base.jpg")) ?? throw new IOException(Loc.Format("Package.CannotReadCover", Id));
            using var small = image.Resize(new SKImageInfo(256,256), SKFilterQuality.High);
            using var jpeg = small?.Encode(SKEncodedImageFormat.Jpeg, 90) ?? throw new IOException(Loc.Get("Package.CouldNotCreateThumbnail"));
            using var stream = File.Open(Path.Combine(folder, "base_256.jpg"), FileMode.CreateNew);
            jpeg.SaveTo(stream);
        }
        if (withSlst) File.WriteAllText(Path.Combine(folder, "songlist.txt"), SingleList());
    }

    public static string ExportSingle(Song song, string output, ExportKind kind, int? source, CancellationToken ct)
    {
        output = Full(output);
        CheckPlainDirectory(output);
        if (Contains(song.Folder, output)) throw new IOException(Loc.Get("Package.InvalidExportFolder"));
        if (kind == ExportKind.Aff)
        {
            int number = source ?? throw new InvalidDataException(Loc.Get("Package.SelectTheSourceDifficulty"));
            if (!song.Levels.Any(l => l.Number == number)) throw new InvalidDataException(Loc.Get("Package.SourceChartFileNotFound"));
            string target = Child(output, $"{number}.aff");
            File.Copy(Path.Combine(song.Folder, $"{number}.aff"), target);
            return target;
        }
        var package = Prepare(song, source, kind != ExportKind.Slst);
        string filename = kind switch
        {
            ExportKind.Folder => package.Id,
            ExportKind.Slst => package.Id + ".slst.json",
            ExportKind.Zip => package.Id + ".zip",
            _ => throw new ArgumentException(Loc.Get("Package.UnsupportedExportFormat"))
        };
        string result = Child(output, filename);
        using var stage = new ExportStage(output);
        if (kind == ExportKind.Slst)
        {
            var list = Path.Combine(stage.Path, "songlist.txt");
            File.WriteAllText(list, package.SingleList());
            File.Move(list, result);
        }
        else
        {
            string dir = Path.Combine(stage.Path, package.Id);
            package.WriteNew(dir, true, ct);
            if (kind == ExportKind.Folder) Directory.Move(dir, result);
            else
            {
                string zip = Path.Combine(stage.Path, filename);
                ZipFile.CreateFromDirectory(dir, zip, CompressionLevel.Fastest, includeBaseDirectory: true);
                ct.ThrowIfCancellationRequested();
                File.Move(zip, result);
            }
        }
        return result;
    }
}

/// <summary>临时文件放在输出卷。只清除本次创建的暂存子目录。</summary>
internal sealed class ExportStage : IDisposable
{
    private readonly string _parent;
    public string Path { get; }
    public ExportStage(string output)
    {
        _parent = output;
        Path = Child(output, ".ao-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public void Dispose()
    {
        if (Comparer.Equals(System.IO.Path.GetDirectoryName(Path), _parent) && Directory.Exists(Path))
            Directory.Delete(Path, true);
    }
}
