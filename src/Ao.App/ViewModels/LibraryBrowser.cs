using Ao.App.Library;
using Avalonia;
using static Ao.App.Library.LibraryPath;

namespace Ao.App.ViewModels;

internal sealed class LibraryRow(Song song, string root, string? titleLanguage = null) : ObservableObject
{
    private bool _active;
    private bool _favorite = song.Favorite;

    public Song Song => song;
    public string DisplayTitle => song.LocalizedTitles.GetValueOrDefault(titleLanguage ?? Loc.Current) ?? song.Title;
    public string Folder => song.Folder;
    public bool External { get; } = !Contains(root, song.Folder);
    public string Location => External ? Loc.Get("Library.External") :
        Comparer.Equals(root, Path.GetDirectoryName(Folder)) ? Loc.Get("Library.LibraryFolder") : Path.GetRelativePath(root, Path.GetDirectoryName(Folder)!);
    public string Subtitle => song.Artist.Length != 0 ? song.Artist : song.Id != DisplayTitle ? song.Id : "";
    public bool HasSubtitle => Subtitle.Length > 0;
    public bool Active { get => _active; set => Set(ref _active, value); }
    public bool Favorite { get => _favorite; set => Set(ref _favorite, value); }
}

internal enum SectionKind { All, Favorites, Managed, External, Parent }

internal sealed record LibrarySection(SectionKind Kind, string Label, int Count, string? Path = null, int Level = 0)
{
    public bool IsAll => Kind == SectionKind.All;
    public bool IsFavorites => Kind == SectionKind.Favorites;
    public bool IsExternal => Kind == SectionKind.External;
    public bool IsFolder => Kind is SectionKind.Managed or SectionKind.Parent;
    public bool IsRoot => Kind == SectionKind.Managed && Level == 0;
    public bool IsCategory => Kind == SectionKind.Managed && Level > 0;
    public bool Branch { get; init; }
    public bool Expanded { get; init; }
    public string Key => Path ?? Kind.ToString();
    public Thickness Indent => new((Branch ? 0 : IsAll || IsFavorites ? 9 : 22) + Math.Min(5, Level) * 14, 0, 0, 0);
    public string Tooltip => Path ?? Label;

    public bool Includes(LibraryRow row) => Kind switch
    {
        SectionKind.Favorites => row.Favorite,
        SectionKind.Managed => Contains(Path!, row.Folder),
        SectionKind.External => row.External,
        SectionKind.Parent => row.External && Comparer.Equals(Path, System.IO.Path.GetDirectoryName(row.Folder)),
        _ => true
    };
}

internal sealed class LibraryBrowser
{
    public string Root { get; private set; } = "";
    public LibraryRow[] Rows { get; private set; } = [];
    private string[] _folders = [];

    public void Load(LibrarySnapshot snapshot, string? active, string? titleLanguage = null)
    {
        Root = snapshot.Root;
        _folders = snapshot.Folders;
        Rows = snapshot.Songs.Select(s => new LibraryRow(s, Root, titleLanguage)).ToArray();
        MarkActive(active);
    }

    public void MarkActive(string? active)
    {
        foreach (var row in Rows) row.Active = Comparer.Equals(row.Folder, active);
    }

    public LibrarySection[] Sections(ISet<string>? folded = null, string? search = null, LibrarySection? scope = null)
    {
        var result = new List<LibrarySection>
        {
            new(SectionKind.All, Loc.Get("Library.AllCharts"), Rows.Length),
            new(SectionKind.Favorites, Loc.Get("Library.Favorites"), Rows.Count(r => r.Favorite)),
            new(SectionKind.Managed, Loc.Get("Library.LibraryFolder"), Rows.Count(r => !r.External), Root)
        };
        // 按父子关系展开，避免 “A 组” 排到 “A\子目录” 之前。
        var children = _folders.Where(f => !Comparer.Equals(f, Root)).ToLookup(f => Path.GetDirectoryName(f), Comparer);
        var counts = new Dictionary<string, int>(Comparer);
        foreach (var row in Rows.Where(r => !r.External))
            for (string? p = Path.GetDirectoryName(row.Folder); p != null && !Comparer.Equals(p, Root); p = Path.GetDirectoryName(p))
                counts[p] = counts.GetValueOrDefault(p) + 1;
        void Append(string parent, int level)
        {
            foreach (string path in children[parent])
            {
                result.Add(new(SectionKind.Managed, Path.GetFileName(path), counts.GetValueOrDefault(path), path, level));
                Append(path, level + 1);
            }
        }
        Append(Root, 1);
        var external = Rows.Where(r => r.External).ToArray();
        result.Add(new(SectionKind.External, Loc.Get("Library.External"), external.Length));
        foreach (var group in external.GroupBy(row => Path.GetDirectoryName(row.Folder)!, Comparer).OrderBy(g => g.Key, Comparer))
        {
            string leaf = Path.GetFileName(group.Key);
            string label = group.Key.Length < 15 || leaf.Length == 0 ? group.Key :
                leaf + "  ·  " + Path.GetDirectoryName(group.Key);
            result.Add(new(SectionKind.Parent, label, group.Count(), group.Key, 1));
        }
        // 搜索保留当前范围，即便一个结果也没有，避免把子目录搜索悄悄变成全库搜索。
        if (!string.IsNullOrWhiteSpace(search))
        {
            var keep = new HashSet<string>(Comparer);
            void Include(string? folder, bool external)
            {
                while (folder != null && keep.Add(folder) && !external && !Comparer.Equals(folder, Root))
                    folder = Path.GetDirectoryName(folder);
            }
            if (scope?.Path != null) Include(scope.Path, scope.Kind == SectionKind.Parent);
            foreach (var row in Filter(null, search)) Include(Path.GetDirectoryName(row.Folder), row.External);
            result.RemoveAll(c => c.Level > 0 && !keep.Contains(c.Key));
        }
        var visible = new List<LibrarySection>();
        int hiddenBelow = int.MaxValue;
        for (int i = 0; i < result.Count; i++)
        {
            var item = result[i];
            if (item.Level > hiddenBelow) continue;
            hiddenBelow = int.MaxValue;
            bool branch = i + 1 < result.Count && result[i + 1].Level > item.Level;
            bool open = branch && folded?.Contains(item.Key) != true;
            if (branch && !open) hiddenBelow = item.Level;
            visible.Add(item with { Branch = branch, Expanded = open });
        }
        return visible.ToArray();
    }

    public LibraryRow[] Filter(LibrarySection? section, string? query)
    {
        string[] terms = Song.Fold(query ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return Rows.Where(row => (section?.Includes(row) ?? true) && row.Song.Matches(terms)).ToArray();
    }
}
