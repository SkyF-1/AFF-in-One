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
            if (array.Count != 1) throw new InvalidDataException("请粘贴一首歌的 SLST。");
            node = array[0]?.DeepClone();
        }
        return node as JsonObject ?? throw new InvalidDataException("单曲 SLST 必须是 JSON 对象。");
    }

    public static JsonObject For(Song song)
    {
        var data = (song.Slst ?? song.Imported) is { } json ? ParseOne(json) : new JsonObject();
        data["id"] ??= song.Id;
        data["title_localized"] ??= new JsonObject { ["en"] = song.Title };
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
        if (node is not JsonValue v || !v.TryGetValue<int>(out int n)) throw new InvalidDataException($"{name} 必须是整数。");
        return n;
    }

    public static string Required(JsonNode? value, string name)
    {
        if (value is JsonValue val && val.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text)) return text;
        throw new InvalidDataException($"请填写{name}。");
    }

    public static string Validate(JsonObject data, bool complete)
    {
        string id = Required(data["id"], "曲目 ID");
        LibraryPath.ValidateName(id);
        if (id.StartsWith('.') || id.Equals("pack", StringComparison.OrdinalIgnoreCase) ||
            id.Equals("songlist", StringComparison.OrdinalIgnoreCase) || id.Equals("packlist", StringComparison.OrdinalIgnoreCase) ||
            id.Equals("unlocks", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("曲目 ID 与系统目录或文件冲突。");
        if (data["difficulties"] is not JsonArray array || array.Count == 0)
            throw new InvalidDataException("请至少配置一个难度。");
        var used = new HashSet<int>();
        foreach (var entry in array)
        {
            int n = Number(entry?["ratingClass"], "难度编号");
            if (n is < 0 or > 4 || !used.Add(n)) throw new InvalidDataException("难度编号越界或重复。");
            if (Number(entry?["rating"], "等级") < -1) throw new InvalidDataException("等级不能低于 -1。");
            if (entry?["ratingPlus"] is JsonNode plus && plus.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False))
                throw new InvalidDataException("ratingPlus 必须是布尔值。");
        }
        if (!complete) return id;
        Required(data["title_localized"]?["en"], "曲名");
        Required(data["artist"], "曲师");
        Required(data["set"], "曲包");
        Required(data["bg"], "背景");
        Required(data["bpm"], "显示 BPM");
        if (data["bpm_base"]?.GetValueKind() != JsonValueKind.Number ||
            !decimal.TryParse(data["bpm_base"]?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var bpm) || bpm <= 0)
            throw new InvalidDataException("基础 BPM 必须大于 0。");
        int start = Number(data["audioPreview"], "试听起点"), end = Number(data["audioPreviewEnd"], "试听终点");
        if (start < 0 || end <= start) throw new InvalidDataException("请检查试听起止时间（毫秒）。");
        if (Number(data["side"], "Side") is < 0 or > 2) throw new InvalidDataException("Side 必须为 0、1 或 2。");
        return id;
    }
}
