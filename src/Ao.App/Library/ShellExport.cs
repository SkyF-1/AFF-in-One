using System.Text.Json.Nodes;
using static Ao.App.Library.LibraryPath;

namespace Ao.App.Library;

/// <summary>对选定的 songs 生成变更预览。原有问题只报告，选中 ID 有歧义时禁止写入。</summary>
internal sealed class ShellExport
{
    private readonly string _root;
    private readonly string _list;
    private readonly string _before;
    private readonly JsonObject _after;
    private readonly List<(SongPackage Package, bool Update)> _jobs = [];
    public readonly List<string> Issues = [];
    public readonly List<string> Changes = [];
    public readonly List<string> Errors = [];
    public string? Backup { get; private set; }
    public bool CanExport => _jobs.Count > 0 && Errors.Count == 0;
    public string Summary => Loc.Format("Export.NewUpdated", _jobs.Count(j => !j.Update), _jobs.Count(j => j.Update));

    private static bool IsLegacyShell(string root)
    {
        string plist = Path.Combine(Path.GetDirectoryName(root)!, "Info.plist");
        if (File.Exists(plist) && new FileInfo(plist).Length < 1024 * 1024)
        {
            var bytes = File.ReadAllBytes(plist).AsSpan();
            // 二进制 plist 的短 ASCII 字符串使用 0x55 表示五个字符。
            return bytes.IndexOf("U4.1.0"u8) >= 0 || bytes.IndexOf("<string>4.1.0</string>"u8) >= 0;
        }
        return root.Contains("4.1.0", StringComparison.OrdinalIgnoreCase);
    }

    internal ShellCatalog Catalog { get; }
    internal HashSet<(bool Pack, string Id)> Missing { get; } = [];

    public ShellExport(string output, Song[] selected, ShellProfile? profile = null)
    {
        _root = Full(output);
        CheckPlainDirectory(_root);
        _list = Path.Combine(_root, "songlist");
        if (!File.Exists(_list)) throw new IOException(Loc.Get("Export.SelectTheShellsSongsFolderContaining"));
        _before = File.ReadAllText(_list);
        _after = JsonNode.Parse(_before) as JsonObject ?? throw new InvalidDataException(Loc.Get("Export.InvalidSonglist"));
        if (_after["songs"] is not JsonArray songs) throw new InvalidDataException(Loc.Get("Export.TheSongsArrayIsMissingFrom"));
        Catalog = ShellCatalog.Read(_root, songs);
        var packs = Catalog.Packs.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        var backgrounds = Catalog.HasBackgroundFolder
            ? Catalog.Backgrounds.Select(c => c.Id).ToHashSet(StringComparer.Ordinal) : null;
        if (profile != null && !Comparer.Equals(Full(profile.Folder), _root)) throw new IOException(Loc.Get("Export.TheShellSettingsDoNotMatch"));
        if (packs.Count == 0) Issues.Add(Loc.Get("Export.NoValidPacklistFoundPacksCould"));
        if (backgrounds == null) Issues.Add(Loc.Get("Export.FolderImgBgNotFoundBackgrounds"));
        var existing = new Dictionary<string, List<int>>(Comparer);
        for (int i = 0; i < songs.Count; i++)
        {
            var entry = songs[i] as JsonObject ?? throw new InvalidDataException(Loc.Format("Export.InvalidSongEntry", i+1));
            string id = Slst.Required(entry["id"], Loc.Format("Export.SongIDAtEntry", i+1));
            if (!existing.TryGetValue(id, out var indices)) existing[id] = indices = [];
            indices.Add(i);
            if (indices.Count == 2) Issues.Add(Loc.Format("Export.DuplicateID", id));
            try
            {
                string dir = Child(_root, id, true);
                if (!Directory.Exists(dir)) { Issues.Add(Loc.Format("Export.MissingSongFolder", id)); continue; }
                foreach (string file in new[] { "base.ogg", "base.jpg", "base_256.jpg" })
                    if (!File.Exists(Path.Combine(dir, file))) Issues.Add(Loc.Format("Export.Missing", id, file));
                if (entry["difficulties"] is JsonArray levels)
                {
                    foreach (var item in levels.OfType<JsonObject>())
                    {
                        int n = Slst.Number(item["ratingClass"], Loc.Get("Export.DifficultyIndex"));
                        if (Slst.Number(item["rating"], Loc.Get("Slst.Rating")) > 0 && !File.Exists(Path.Combine(dir, $"{n}.aff")))
                            Issues.Add(Loc.Format("Export.MissingAff", id, n));
                    }
                }
                else Issues.Add(Loc.Format("Export.MissingDifficultyList", id));
                VerifyReferences(entry);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException)
            {
                Issues.Add($"{id}　{ex.Message}");
            }
        }

        void VerifyReferences(JsonObject entry)
        {
            string set = Slst.Required(entry["set"], Loc.Get("Library.Pack"));
            if (packs.Count > 0 && !packs.Contains(set)) throw new InvalidDataException(Loc.Format("Export.PackNotFound", set));
            string background = Slst.Required(entry["bg"], Loc.Get("Library.Background"));
            if (backgrounds != null && !backgrounds.Contains(background))
                throw new InvalidDataException(Loc.Format("Export.BackgroundNotFound", background));
        }

        bool legacy = IsLegacyShell(_root);
        var seen = new HashSet<string>(Comparer);
        foreach (var song in selected)
        {
            try
            {
                var job = SongPackage.Prepare(song);
                if (!seen.Add(job.Id)) throw new InvalidDataException(Loc.Format("Export.MultipleSelectedChartsUseID", job.Id));
                if (job.Files.ContainsKey("4.aff") && legacy)
                    throw new InvalidDataException(Loc.Get("Export.Shell410DoesNot"));
                // 仅改本次生成的副本，原 SLST 以及单曲导出仍保留原 ID。
                void Map(bool pack, string key, HashSet<string> available)
                {
                    string value = Slst.Required(job.Metadata[key], key);
                    if (available.Contains(value)) return;
                    string? replacement = profile?.Overrides(pack).GetValueOrDefault(value);
                    if (replacement != null && available.Contains(replacement))
                    {
                        job.Metadata[key] = replacement;
                        Changes.Add($"{song.Title}　{(pack ? Loc.Get("Library.Pack") : Loc.Get("Library.Background"))} {value} → {replacement}");
                    }
                    else Missing.Add((pack, value));
                }
                if (packs.Count > 0) Map(true, "set", packs);
                if (backgrounds != null) Map(false, "bg", backgrounds);
                VerifyReferences(job.Metadata);
                bool update = existing.TryGetValue(job.Id, out var positions);
                var dir = Child(_root, job.Id, true);
                if (selected.Any(s => Contains(dir, s.Folder) || Contains(s.Folder, dir)))
                    throw new IOException(Loc.Get("Export.TheDestinationOverlapsTheSourceProject"));
                if (File.Exists(dir) || !update && Directory.Exists(dir)) throw new IOException(Loc.Get("Export.TheDestinationContainsAFileWith"));
                if (update)
                {
                    if (positions!.Count != 1) throw new InvalidDataException(Loc.Get("Export.DuplicateIDInTheMainSonglist"));
                    int index = positions[0];
                    var previous = songs[index]!.AsObject();
                    if (previous["id"]?.ToString() != job.Id) throw new InvalidDataException(Loc.Get("Export.SongIDsDifferOnlyInCase"));
                    foreach (var (key, value) in job.Metadata)
                    {
                        if (key == "idx" && previous.ContainsKey(key)) continue;
                        previous[key] = value?.DeepClone();
                    }
                }
                else songs.Add(job.Metadata.DeepClone());
                _jobs.Add((job, update));
                Changes.Add($"{(update ? Loc.Get("Export.Update") : Loc.Get("Export.Add"))}　{job.Id}　{song.Title}" +
                    (job.Files.ContainsKey("base_256.jpg") ? "" : Loc.Get("Export.GenerateThumbnail")));
            }
            catch (Exception ex) { Errors.Add($"{song.Title}　{ex.Message}"); }
        }
    }

    public async Task ApplyAsync(Func<Task<string?>> activeFolder, CancellationToken ct)
    {
        if (!CanExport) throw new InvalidOperationException(Loc.Get("Export.ExportChecksFailed"));
        using var stage = new ExportStage(_root);
        var writes = new List<(string File, string Target, string Relative)>();
        foreach (var (job, _) in _jobs)
        {
            string temp = Path.Combine(stage.Path, job.Id);
            job.WriteNew(temp, false, ct);
            foreach (string file in Directory.EnumerateFiles(temp))
            {
                string relative = Path.Combine(job.Id, Path.GetFileName(file));
                writes.Add((file, Path.Combine(_root, relative), relative));
            }
        }
        string list = Path.Combine(stage.Path, "songlist");
        File.WriteAllText(list, _after.ToJsonString(Slst.Format));
        writes.Add((list, _list, "songlist")); // 所有曲目资源就绪后才替换总表。
        string? active = _jobs.Any(job => job.Update) ? await activeFolder() : null;
        foreach (var (job, update) in _jobs)
        {
            string dir = Child(_root, job.Id, update);
            ChartLibrary.CheckOccupancy(dir, active);
            if (Directory.Exists(dir)) CheckPlainDirectory(dir);
        }
        if (_before != File.ReadAllText(_list)) throw new IOException(Loc.Get("Export.TheSonglistChangedAfterPreviewStart"));
        var current = ShellCatalog.Read(_root);
        foreach (var (job, _) in _jobs)
        {
            if (Catalog.Packs.Length > 0 && !current.Packs.Any(x => x.Id == job.Metadata["set"]!.ToString()) ||
                Catalog.HasBackgroundFolder && !current.Backgrounds.Any(x => x.Id == job.Metadata["bg"]!.ToString()))
                throw new IOException(Loc.Get("Export.PackOrBackgroundAssetsChangedAfter"));
        }
        ct.ThrowIfCancellationRequested();
        string backup = Child(_root, $".ao-backup-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
        Backup = Directory.CreateDirectory(backup).FullName;
        var undo = new Stack<Action>();
        try
        {
            foreach (var (file, target, relative) in writes)
            {
                string parent = Path.GetDirectoryName(target)!;
                if (!Directory.Exists(parent))
                {
                    Directory.CreateDirectory(parent);
                    undo.Push(() => Directory.Delete(parent, false));
                }
                if (File.Exists(target))
                {
                    if (File.GetAttributes(target).HasFlag(FileAttributes.ReparsePoint))
                        throw new IOException(Loc.Format("Export.CannotOverwriteLink", target));
                    string old = Path.Combine(backup, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(old)!);
                    File.Replace(file, target, old);
                    undo.Push(() => File.Copy(old, target, overwrite: true));
                }
                else
                {
                    File.Move(file, target);
                    undo.Push(() => File.Move(target, file));
                }
            }
            if (!JsonNode.DeepEquals(_after, JsonNode.Parse(File.ReadAllText(_list))) || writes.Any(w => !File.Exists(w.Target)))
                throw new IOException(Loc.Get("Export.ExportVerificationFailed"));
        }
        catch (Exception error)
        {
            var failures = new List<string>();
            while (undo.TryPop(out var rollback))
                try { rollback(); } catch (Exception ex) { failures.Add(ex.Message); }
            if (failures.Count > 0)
                throw new IOException(Loc.Format("Export.RollbackIncompleteBackupFolder", backup, error.Message, string.Join(" ", failures)), error);
            throw new IOException(Loc.Format("Export.ExportRolledBack", error.Message), error);
        }
    }
}
