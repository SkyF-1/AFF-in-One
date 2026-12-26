using Ao.Core.Preferences;
using static Ao.App.Library.LibraryPath;

namespace Ao.App.Library;

internal sealed record LibrarySnapshot(string Root, string[] Folders, Song[] Songs, string[] Added, string? Focus,
    string[] Notices);

/// <summary>只在用户选定的根目录内自动发现谱面。根目录外只跟踪手动收录过的工程。</summary>
internal sealed partial class ChartLibrary(string database, string defaultRoot)
{
    public static ChartLibrary Create()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        string home = SettingsPaths.IsPortable || string.IsNullOrEmpty(local) ||
            !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("AO_CONFIG_DIR"))
            ? SettingsPaths.ConfigDirectory : Path.Combine(local, "AFF in One");
        return new(Path.Combine(SettingsPaths.ConfigDirectory, "library.db"), Path.Combine(home, "谱面"));
    }

    internal Song ReadSong(string path)
    {
        path = Full(path);
        using var db = new LibraryIndex(database);
        var entry = db.Records.GetValueOrDefault(path);
        return new SongMetadata().Describe(entry is { Excluded: false } ? entry : new(path, Path.GetFileName(path)));
    }

    public LibrarySnapshot Scan(string? selectedRoot = null, string[]? imports = null, CancellationToken ct = default)
    {
        using var db = new LibraryIndex(database);
        string root = Full(selectedRoot ?? db.Root ?? defaultRoot);
        if (selectedRoot != null && !Directory.Exists(root)) throw new IOException($"目录不可用：{root}");
        if (selectedRoot == null && db.Root == null) Directory.CreateDirectory(root);
        var notices = new List<string>();
        var folders = new List<string>();
        var added = new List<string>();
        var relink = db.Records.Values.Where(s => s.FileId != null && !Directory.Exists(s.Folder))
            .ToLookup(s => s.FileId, StringComparer.Ordinal);
        string? focus = null;

        void Include(string path, bool explicitlyAdded)
        {
            var entry = db.Records.GetValueOrDefault(path);
            string? id = Identity(path);
            if (entry == null && id != null && relink[id].FirstOrDefault() is { } previous &&
                db.Records.Remove(previous.Folder))
                entry = previous with { Folder = path };
            if (explicitlyAdded)
            {
                focus ??= path;
                if (entry == null || entry.Excluded) added.Add(path);
            }
            entry ??= new(path, Path.GetFileName(path));
            db.Records[path] = entry with { Folder = path, FileId = id, Excluded = entry.Excluded && !explicitlyAdded };
        }

        void Discover(string start, bool importing)
        {
            var pending = new Stack<string>();
            pending.Push(start);
            int count = 0;
            while (pending.TryPop(out string? path))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (SongMetadata.HasChart(path))
                    {
                        if (Comparer.Equals(path, root)) throw new InvalidOperationException("所选目录是单曲工程，请将它的上级文件夹设为谱面目录。");
                        Include(path, importing);
                        count++;
                        continue; // 不进入 Arcade/Backup 等工程内部目录。
                    }
                    if (!importing) folders.Add(path);
                    foreach (var child in new DirectoryInfo(path).EnumerateDirectories())
                    {
                        if ((child.Attributes & (FileAttributes.ReparsePoint | FileAttributes.System)) != 0 ||
                            child.Name.StartsWith(".ao-", StringComparison.OrdinalIgnoreCase)) continue;
                        pending.Push(child.FullName);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    notices.Add($"无法扫描 {path}（{ex.Message}）");
                }
            }
            if (importing && count == 0) notices.Add($"未找到 0.aff 至 4.aff：{start}");
        }

        if (Directory.Exists(root)) Discover(root, false);
        else notices.Add($"谱面目录不可用：{root}");
        if (imports != null)
            foreach (var folder in imports.Select(Full).Distinct(Comparer))
                Discover(folder, true);

        var reader = new SongMetadata();
        var songs = new List<Song>();
        foreach (LibraryRecord record in db.Records.Values.ToArray())
        {
            ct.ThrowIfCancellationRequested();
            if (record.Excluded) continue;
            Song song = reader.Describe(record);
            db.Records[record.Folder] = record with
            {
                Title = song.Title, Artist = song.Artist, Original = song.Imported ?? record.Original
            };
            songs.Add(song);
        }
        ct.ThrowIfCancellationRequested();
        db.Commit(root);
        return new(root, folders.Order(Comparer).ToArray(), songs.OrderBy(s => s.Title, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(s => s.Folder, Comparer).ToArray(), added.ToArray(), focus, notices.ToArray());
    }

    public void SetFavorite(string folder, bool favorite) => Update(folder, entry => entry with { Favorite = favorite });

    public void SaveSlst(string folder, string? slst, string mapping) =>
        Update(folder, entry => entry with { Slst = slst, Mapping = mapping });

    public void Remove(string folder) => Update(folder, entry => entry with { Excluded = true });

    private void Update(string folder, Func<LibraryRecord, LibraryRecord> change)
    {
        using var db = new LibraryIndex(database);
        if (!db.Records.TryGetValue(folder, out var entry) || entry.Excluded)
            throw new IOException("谱面记录已更改，请刷新。");
        db.Records[folder] = change(entry);
        db.Commit(db.Root!);
    }

    public string CreateFolder(string parent, string name)
    {
        using var db = new LibraryIndex(database);
        CheckParent(db, parent);
        return Directory.CreateDirectory(Child(parent, name)).FullName;
    }

    private static void CheckParent(LibraryIndex db, string parent)
    {
        if (db.Root == null || !Contains(db.Root, parent)) throw new IOException("目标必须位于当前谱面目录内。");
        CheckPlainDirectory(parent);
        for (string? path = parent; path != null && Contains(db.Root, path); path = Path.GetDirectoryName(path))
            if (SongMetadata.HasChart(path)) throw new IOException("不能将文件夹放进另一个谱面工程。");
    }
}
