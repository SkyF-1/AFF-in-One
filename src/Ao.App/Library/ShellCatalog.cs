using System.Text.Json.Nodes;
using Ao.Core.Preferences;

namespace Ao.App.Library;

internal sealed record ShellChoice(string Id, string Name, string? Image = null, bool Used = false)
{
    public string Label => Name == Id ? Id : $"{Name}  ·  {Id}";
}

internal sealed record ShellCatalog(ShellChoice[] Packs, ShellChoice[] Backgrounds, bool HasBackgroundFolder)
{
    public static ShellCatalog Read(string root, JsonArray? songs = null)
    {
        var packs = new List<ShellChoice>();
        string packlist = Path.Combine(root, "packlist");
        if (File.Exists(packlist))
        {
            var rows = JsonNode.Parse(File.ReadAllText(packlist))?["packs"] as JsonArray
                ?? throw new InvalidDataException(Loc.Get("Export.ThePacksArrayIsMissingFrom"));
            foreach (var row in rows.OfType<JsonObject>())
            {
                if (row["id"]?.ToString() is not { Length: > 0 } id) continue;
                var titles = row["name_localized"] as JsonObject;
                packs.Add(new(id, titles?["zh-Hans"]?.ToString() ?? titles?["en"]?.ToString() ?? row["name"]?.ToString() ?? id));
            }
        }
        string list = Path.Combine(root, "songlist");
        if (songs == null && File.Exists(list)) songs = JsonNode.Parse(File.ReadAllText(list))?["songs"] as JsonArray;
        var used = (songs ?? []).OfType<JsonObject>().Select(s => s["bg"]?.ToString()).ToHashSet(StringComparer.Ordinal);
        string dir = Path.Combine(Path.GetDirectoryName(root) ?? root, "img", "bg");
        bool found = Directory.Exists(dir);
        var images = (found ? Directory.EnumerateFiles(dir) : [])
            .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".webp")
            .Select(path => new ShellChoice(Path.GetFileNameWithoutExtension(path), Path.GetFileNameWithoutExtension(path), path,
                used.Contains(Path.GetFileNameWithoutExtension(path))))
            .DistinctBy(c => c.Id).OrderByDescending(c => c.Used).ThenBy(c => c.Id, StringComparer.Ordinal).ToArray();
        return new(packs.DistinctBy(p => p.Id).ToArray(), images, found);
    }
}

internal sealed class ShellProfile
{
    public string Folder { get; set; } = "";
    public Dictionary<string, string> Packs { get; set; } = [];
    public Dictionary<string, string> Backgrounds { get; set; } = [];
    public Dictionary<string, string> Overrides(bool pack) => pack ? Packs : Backgrounds;
    public override string ToString() => Folder;
}

internal sealed class ExportPaths
{
    public string? Shell { get; set; }
    public string? Single { get; set; }
    public List<ShellProfile> Profiles { get; set; } = [];

    private static string FileName => Path.Combine(SettingsPaths.ConfigDirectory, "library-exports.json");
    public static ExportPaths Load()
    {
        var data = JsonFile<ExportPaths>.Load(FileName, out _);
        data.Profiles ??= [];
        data.Profiles.RemoveAll(p => string.IsNullOrWhiteSpace(p?.Folder));
        if (!string.IsNullOrWhiteSpace(data.Shell)) data.Profile(data.Shell);
        return data;
    }
    public ShellProfile Profile(string folder)
    {
        var profile = Profiles.FirstOrDefault(p => LibraryPath.Comparer.Equals(p.Folder, folder));
        if (profile == null) Profiles.Add(profile = new() { Folder = folder });
        profile.Packs ??= [];
        profile.Backgrounds ??= [];
        return profile;
    }
    public void Save()
    {
        if (JsonFile<ExportPaths>.Save(FileName, this) is { } error) throw new IOException(error);
    }
}
