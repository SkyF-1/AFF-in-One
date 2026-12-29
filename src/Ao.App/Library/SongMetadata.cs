using System.Collections.ObjectModel;
using System.Text;
using System.Text.Json;

namespace Ao.App.Library;

internal sealed record Difficulty(int Number, string Rating, string? Designer = null, string? Illustrator = null,
    DateTime? Modified = null, string? BaseBpm = null, string? Cover = null, bool SeparateAudio = false)
{
    public string Label => (Number switch { 0 => "PST", 1 => "PRS", 2 => "FTR", 3 => "BYD", _ => "ETR" })
        + (Rating.Length == 0 ? "" : " " + Rating);
    public override string ToString() => Label;
}

internal sealed record Song(string Folder, string SourceTitle, string Artist, string Id, Difficulty[] Levels,
    string? Cover, string SearchText, bool Favorite)
{
    // 曲库索引使用固定的回退顺序。各语言原始值和扩展字段随 Imported / Slst 保存。
    public IReadOnlyDictionary<string, string> LocalizedTitles { get; init; } = ReadOnlyDictionary<string, string>.Empty;
    public string? EnglishTitle => LocalizedTitles.GetValueOrDefault("en");
    public string Title => EnglishTitle ?? LocalizedTitles.GetValueOrDefault("zh-Hans")
        ?? LocalizedTitles.GetValueOrDefault("ja") ?? SourceTitle;
    public bool Missing => Levels.Length == 0;
    public string? Imported { get; init; }
    public string? SharedCover { get; init; }
    public string? Slst { get; init; }
    public string Mapping { get; init; } = "01234";
    public string? BaseBpm { get; init; }
    public string? SlstBpm { get; init; }
    public string? Pack { get; init; }
    public string? Background { get; init; }
    public int PreviewStart { get; init; }
    public int PreviewEnd { get; init; }
    public string? ProjectBpm(Difficulty level) => level.SeparateAudio ? level.BaseBpm : BaseBpm;
    public static float? ValidBpm(string? value) => float.TryParse(value, System.Globalization.NumberStyles.Float,
        System.Globalization.CultureInfo.InvariantCulture, out float bpm) && float.IsFinite(bpm) && bpm > 0 ? bpm : null;
    public int Destination(int source) => Mapping[source] - '0';
    public string Summary => string.Join("   ", (Levels.Any(l => l.Rating != "—")
        ? Levels.Where(l => l.Rating != "—") : Levels).Select(level => level.Label));

    // 允许省略标点、空格和中间字母，例如 x2k 可找到 X-DAY2000。
    public bool Matches(string[] terms) => terms.All(term =>
    {
        int i = 0;
        foreach (char c in SearchText)
            if (c == term[i] && ++i == term.Length) return true;
        return false;
    });

    public static string Fold(string value) => value.Normalize(NormalizationForm.FormKC).ToUpperInvariant();
}

/// <summary>只枚举难度文件，元信息来自 SLST 和 A+ 工程。一次扫描只解析一次父目录总表。</summary>
internal sealed class SongMetadata
{
    private static readonly string[] Sidecars = ["songlist", "songlist.txt", "songlist.json", "songdata.json", "slst.txt"];
    private static readonly JsonDocumentOptions Options = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };
    private readonly Dictionary<string, Dictionary<string, JsonElement>> _lists = new(LibraryPath.Comparer);

    private static JsonElement Read(string path)
    {
        if (!File.Exists(path)) return default;
        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > 32 * 1024 * 1024) return default;
            using var json = JsonDocument.Parse(stream, Options);
            return json.RootElement.Clone();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return default; }
    }

    private static JsonElement Field(JsonElement e, string key) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var value) ? value : default;

    private static string? Text(JsonElement e, string key) => Text(Field(e, key));

    private static string? Text(JsonElement value)
    {
        if (value.ValueKind is not (JsonValueKind.String or JsonValueKind.Number)) return null;
        try { return value.ToString().Trim() is { Length: > 0 } s ? s : null; }
        catch (InvalidOperationException) { return null; }
    }

    private static IEnumerable<JsonElement> ArrayItems(JsonElement e) =>
        e.ValueKind == JsonValueKind.Array ? e.EnumerateArray() : [];

    private static IEnumerable<JsonElement> Records(JsonElement data)
    {
        if (data.ValueKind == JsonValueKind.Array) return ArrayItems(data);
        if (Field(data, "songs") is { ValueKind: JsonValueKind.Array } songs) return ArrayItems(songs);
        return data.ValueKind == JsonValueKind.Object ? [data] : [];
    }

    private JsonElement FindSong(string path)
    {
        string name = Path.GetFileName(path);
        if (Path.GetDirectoryName(path) is { } parent)
        {
            if (!_lists.TryGetValue(parent, out var list))
            {
                _lists[parent] = list = new(LibraryPath.Comparer);
                foreach (var row in Records(Read(Path.Combine(parent, "songlist"))))
                    if (Text(row, "id") is { } id) list.TryAdd(id, row);
            }
            if (list.TryGetValue(name, out var entry)) return entry;
        }
        foreach (string file in Sidecars.Append(name + ".slst.json"))
        {
            var records = Records(Read(Path.Combine(path, file))).Where(x => x.ValueKind == JsonValueKind.Object).ToArray();
            if (records.Length == 1) return records[0];
            foreach (var row in records)
                if (LibraryPath.Comparer.Equals(Text(row, "id"), name)) return row;
        }
        return default;
    }

    public static bool HasChart(string folder) =>
        Enumerable.Range(0, 5).Any(n => File.Exists(Path.Combine(folder, $"{n}.aff")));

    public Song Describe(LibraryRecord entry)
    {
        string path = entry.Folder, name = Path.GetFileName(path);
        var numbers = Enumerable.Range(0, 5).Where(n => File.Exists(Path.Combine(path, $"{n}.aff"))).ToArray();
        if (numbers.Length == 0)
            return new(path, entry.Title, entry.Artist, name, [], null,
                Song.Fold($"{entry.Title} {entry.Artist} {name}"), entry.Favorite);

        var song = FindSong(path);
        string? imported = song.ValueKind == JsonValueKind.Object ? song.GetRawText() : entry.Original;
        if ((entry.Slst ?? imported) is { } json)
        {
            using var parsed = JsonDocument.Parse(json, Options);
            song = parsed.RootElement.Clone();
        }
        var project = Read(Path.Combine(path, "Arcade", "Project.arcade"));
        var titles = Field(song, "title_localized");
        string sourceTitle = Text(song, "title") ?? Text(project, "Title") ?? name;
        string artist = Text(song, "artist") ?? Text(project, "Artist") ?? "";
        string id = Text(song, "id") ?? name;
        var search = new StringBuilder($"{sourceTitle} {artist} {id} {name}");
        Dictionary<string, string>? localizedTitles = null;
        if (titles.ValueKind == JsonValueKind.Object)
            foreach (var t in titles.EnumerateObject())
                if (Text(t.Value) is { } title)
                {
                    localizedTitles ??= new(StringComparer.Ordinal);
                    localizedTitles[t.Name] = title;
                    search.Append(' ').Append(title);
                }
        var levels = new List<Difficulty>();
        var metadata = ArrayItems(Field(project, "Difficulties")).ToArray();
        foreach (int n in numbers)
        {
            var source = ArrayItems(Field(song, "difficulties")).FirstOrDefault(x => Text(x, "ratingClass") == entry.Mapping[n].ToString());
            string? rating = Text(source, "rating");
            if (rating is "-1" or "0") rating = "—";
            else if (rating != null && Field(source, "ratingPlus").ValueKind == JsonValueKind.True) rating += "+";
            rating ??= n < metadata.Length ? Text(metadata[n], "Rating") : null;
            string? designer = Text(source, "chartDesigner");
            var coverPath = new[] { $"{n}_256.jpg", $"{n}.jpg", $"1080_{n}.jpg", $"1080_{n}_256.jpg" }
                .Select(file => Path.Combine(path, file)).FirstOrDefault(File.Exists);
            levels.Add(new(n, rating ?? "", designer, Text(source, "jacketDesigner"),
                File.GetLastWriteTime(Path.Combine(path, $"{n}.aff")),
                n < metadata.Length ? Text(metadata[n], "BaseBpm") : null, coverPath,
                new[] { "ogg", "mp3", "wav" }.Any(ext => File.Exists(Path.Combine(path, $"{n}.{ext}")))));
            search.Append(' ').Append(designer);
        }
        string? sharedCover = new[] { "base_256.jpg", "1080_base_256.jpg", "base.jpg", "1080_base.jpg", "base.png" }
            .Select(file => Path.Combine(path, file)).FirstOrDefault(File.Exists);
        string? cover = sharedCover ?? levels.Select(l => l.Cover).FirstOrDefault(p => p != null);
        return new(path, sourceTitle, artist, id, levels.ToArray(), cover, Song.Fold(search.ToString()), entry.Favorite)
        {
            LocalizedTitles = localizedTitles?.AsReadOnly() ?? ReadOnlyDictionary<string, string>.Empty,
            SharedCover = sharedCover,
            Imported = imported, Slst = entry.Slst, Mapping = entry.Mapping, BaseBpm = Text(project, "BaseBpm"),
            SlstBpm = Text(song, "bpm_base"), Pack = Text(song, "set"), Background = Text(song, "bg"),
            PreviewStart = int.TryParse(Text(song, "audioPreview"), out var start) ? start : 0,
            PreviewEnd = int.TryParse(Text(song, "audioPreviewEnd"), out var end) ? end : 0
        };
    }
}
