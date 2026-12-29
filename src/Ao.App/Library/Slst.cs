using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ao.App.Library;

/// <summary>导出配置使用游戏原有的字段名。难度文件映射单独保存在库中，不写入 SLST。</summary>
internal static class Slst
{
    public static readonly JsonSerializerOptions Format = new(JsonSerializerOptions.Default)
    {
        WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static JsonObject ParseOne(string json)
    {
        var node = JsonNode.Parse(json, documentOptions: new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        if (node is JsonObject wrapper && wrapper["songs"] != null) node = wrapper["songs"];
        if (node is JsonArray array)
        {
            if (array.Count != 1) throw new InvalidDataException(Loc.Get("Slst.PasteTheSLSTForOneSong"));
            node = array[0]?.DeepClone();
        }
        return node as JsonObject ?? throw new InvalidDataException(Loc.Get("Slst.ASingleSongSLSTMustBe"));
    }

    public static JsonObject For(Song song)
    {
        var data = (song.Slst ?? song.Imported) is { } json ? ParseOne(json) : new JsonObject();
        data["id"] ??= song.Id;
        // 新建 SLST 时只取源曲名，已有多语言对象按原样保存，包括缺少 en 的情况。
        data["title_localized"] ??= new JsonObject { ["en"] = song.SourceTitle };
        data["artist"] ??= song.Artist;
        data["bpm"] ??= data["bpm_base"]?.ToString() ?? (Song.ValidBpm(song.BaseBpm) != null ? song.BaseBpm : "");
        if (decimal.TryParse(song.BaseBpm, NumberStyles.Float, CultureInfo.InvariantCulture, out var bpm) && bpm > 0)
            data["bpm_base"] ??= bpm;
        data["set"] ??= "base";
        data["purchase"] ??= "";
        data["side"] ??= 0;
        data["bg"] ??= "base_light";
        data["audioPreview"] ??= 0;
        data["audioPreviewEnd"] ??= 0;
        data["date"] ??= 0;
        data["version"] ??= "";
        if (data["difficulties"] is not JsonArray)
        {
            var levels = new JsonArray();
            foreach (var level in song.Levels)
            {
                int.TryParse(level.Rating.TrimEnd('+'), out int rating);
                var row = EmptyLevel(level.Number);
                row["rating"] = rating;
                if (level.Rating.EndsWith('+')) row["ratingPlus"] = true;
                levels.Add(row);
            }
            data["difficulties"] = levels;
        }
        return data;
    }

    public static JsonObject EmptyLevel(int n) => new()
    {
        ["ratingClass"] = n, ["rating"] = 0, ["chartDesigner"] = "", ["jacketDesigner"] = ""
    };

    public static JsonObject? Level(JsonObject data, int n) =>
        (data["difficulties"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(l => l["ratingClass"]?.ToString() == n.ToString());

    public static int Number(JsonNode? node, string name)
    {
        if (node is not JsonValue v || !v.TryGetValue<int>(out int n)) throw new InvalidDataException(Loc.Format("Slst.MustBeAnInteger", name));
        return n;
    }

    public static string Required(JsonNode? value, string name)
    {
        if (value is JsonValue val && val.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text)) return text;
        throw new InvalidDataException(Loc.Format("Slst.RequiredField", name));
    }

    public static string Validate(JsonObject data, bool complete)
    {
        string id = Required(data["id"], Loc.Get("Slst.SongID"));
        LibraryPath.ValidateName(id);
        if (id.StartsWith('.') || id.Equals("pack", StringComparison.OrdinalIgnoreCase) ||
            id.Equals("songlist", StringComparison.OrdinalIgnoreCase) || id.Equals("packlist", StringComparison.OrdinalIgnoreCase) ||
            id.Equals("unlocks", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(Loc.Get("Slst.ReservedSongId"));
        if (data["difficulties"] is not JsonArray array || array.Count == 0)
            throw new InvalidDataException(Loc.Get("Slst.SetUpAtLeastOneDifficulty"));
        var used = new HashSet<int>();
        foreach (var entry in array)
        {
            int n = Number(entry?["ratingClass"], Loc.Get("Export.DifficultyIndex"));
            if (n is < 0 or > 4 || !used.Add(n)) throw new InvalidDataException(Loc.Get("Slst.InvalidDifficulty"));
            if (Number(entry?["rating"], Loc.Get("Slst.Rating")) < -1) throw new InvalidDataException(Loc.Get("Slst.TheRatingMustBeAtLeast"));
            if (entry?["ratingPlus"] is JsonNode plus && plus.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False))
                throw new InvalidDataException(Loc.Get("Slst.RatingPlusMustBeABoolean"));
        }
        if (!complete) return id;
        Required(data["title_localized"]?["en"], Loc.Get("Slst.Title"));
        Required(data["artist"], Loc.Get("Slst.Artist"));
        Required(data["set"], Loc.Get("Library.Pack"));
        Required(data["bg"], Loc.Get("Library.Background"));
        Required(data["bpm"], Loc.Get("Slst.DisplayBPM"));
        if (data["bpm_base"]?.GetValueKind() != JsonValueKind.Number ||
            !decimal.TryParse(data["bpm_base"]?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var bpm) || bpm <= 0)
            throw new InvalidDataException(Loc.Get("Slst.BaseBPMMustBePositive"));
        int start = Number(data["audioPreview"], Loc.Get("Slst.PreviewStart")), end = Number(data["audioPreviewEnd"], Loc.Get("Slst.PreviewEnd"));
        if (start < 0 || end <= start) throw new InvalidDataException(Loc.Get("Slst.CheckThePreviewStartAndEnd"));
        if (Number(data["side"], "Side") is < 0 or > 2) throw new InvalidDataException(Loc.Get("Slst.InvalidSide"));
        return id;
    }
}
