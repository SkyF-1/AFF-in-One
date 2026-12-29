using Ao.Core.Preferences;

namespace Ao.Core.Skins;

/// <summary>已发现的皮肤。程序目录中的包只读。</summary>
public sealed record SkinEntry(string Id, string Name, string Version, string Author, string FilePath, bool CanRemove);

/// <summary>管理本地 .aoskin 文件，用户安装的同 ID 皮肤优先于程序目录中的副本。</summary>
public sealed class SkinCatalog
{
    private readonly string _appFolder;
    private static readonly StringComparer FileNames =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>使用配置目录和程序目录下的 Skins 子目录。</summary>
    public SkinCatalog() : this(Path.Combine(SettingsPaths.ConfigDirectory, "Skins"),
        Path.Combine(AppContext.BaseDirectory, "Skins")) { }

    /// <summary>指定用户皮肤目录与只读的程序皮肤目录。</summary>
    public SkinCatalog(string userFolder, string appFolder)
    {
        UserFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(userFolder));
        _appFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(appFolder));
    }

    /// <summary>通过界面导入的皮肤存放位置。</summary>
    public string UserFolder { get; }

    /// <summary>检查可安全用作文件名的皮肤 ID。</summary>
    public static bool IsValidId(string? id)
    {
        static bool Alphanumeric(char c) => c is >= 'a' and <= 'z' or >= '0' and <= '9';
        if (id is not { Length: >= 1 and <= 64 } || !Alphanumeric(id[0]) || !Alphanumeric(id[^1]) ||
            id.Any(c => !Alphanumeric(c) && c is not ('-' or '_'))) return false;
        if (id is "default" or "con" or "prn" or "aux" or "nul") return false;
        return !(id.Length == 4 && (id[..3] is "com" or "lpt") && char.IsAsciiDigit(id[3]));
    }

    /// <summary>校验并读取独立皮肤包，不安装或提取任何文件。</summary>
    public static SkinPackage Read(string path) => SkinReader.Read(path, out _);

    /// <summary>列出可用皮肤，忽略无法访问或格式错误的包。</summary>
    public IReadOnlyList<SkinEntry> Discover() => Scan().Select(item => item.Entry)
        .DistinctBy(entry => entry.Id).OrderBy(entry => entry.Name, StringComparer.CurrentCulture).ToArray();

    /// <summary>按清单 ID 加载皮肤。缺失或无有效副本时抛出 FileNotFoundException。</summary>
    public SkinPackage Load(string id)
    {
        if (!IsValidId(id)) throw new InvalidDataException(Loc.Get("Skin.InvalidSkinID"));
        foreach (var item in Scan())
            if (item.Entry.Id == id) return item.Package;
        throw new FileNotFoundException(Loc.Get("Skin.SelectedSkinIsMissingOrDamaged"));
    }

    private IEnumerable<(SkinEntry Entry, SkinPackage Package)> Scan()
    {
        foreach (string folder in new[] { UserFolder, _appFolder }.Distinct(FileNames))
        {
            string[] paths;
            try
            {
                if (!Directory.Exists(folder) || File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint)) continue;
                paths = Directory.GetFiles(folder, "*.aoskin", new EnumerationOptions
                {
                    MatchCasing = MatchCasing.CaseInsensitive,
                    AttributesToSkip = FileAttributes.ReparsePoint
                });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }

            // 允许手动安装采用自定义文件名的包，同目录同 ID 按文件名稳定排序。
            Array.Sort(paths, FileNames);
            foreach (string path in paths)
            {
                SkinPackage skin;
                try { skin = Read(path); }
                catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
                {
                    continue;
                }
                yield return (Entry(skin, path, FileNames.Equals(folder, UserFolder)), skin);
            }
        }
    }

    private static SkinEntry Entry(SkinPackage skin, string path, bool removable) =>
        new(skin.Id, skin.Name, skin.Version, skin.Author, path, removable);

    /// <summary>将验证后的皮肤原子安装到用户目录。同 ID 的更新必须经确认。</summary>
    /// <param name="sourcePath">选中的 .aoskin 文件。</param>
    /// <param name="overwrite">允许更新同 ID 的用户包，或以用户副本覆盖只读包的显示。</param>
    /// <param name="expectedId">确认更新时显示的 ID，用于防止文件在确认期间被换成另一皮肤。</param>
    public SkinEntry Import(string sourcePath, bool overwrite = false, string? expectedId = null)
    {
        SkinPackage skin = SkinReader.Read(sourcePath, out var bytes);
        if (expectedId != null && expectedId != skin.Id)
            throw new InvalidDataException(Loc.Get("Skin.TheSkinChangedDuringConfirmationSelect"));
        var existing = Discover().FirstOrDefault(entry => entry.Id == skin.Id);
        if (existing != null && !overwrite) throw new IOException(Loc.Get("Skin.ConfirmUpdate"));

        Directory.CreateDirectory(UserFolder);
        CheckFolder();
        string target = existing is { CanRemove: true }
            ? existing.FilePath : Path.Combine(UserFolder, skin.Id + ".aoskin");
        string temporary = Path.Combine(UserFolder, $".{Guid.NewGuid():N}.tmp");
        var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (output) output.Write(bytes);
            // 即使允许更新，也只替换确实在此目录下发现的、ID 匹配的有效包。
            if (existing is { CanRemove: true }) CheckInstalled(existing);
            else if (File.Exists(target)) throw new IOException(Loc.Format("Skin.AFileWithThisNameExists", target));
            File.Move(temporary, target, overwrite: existing is { CanRemove: true });
        }
        finally { File.Delete(temporary); }
        return Entry(skin, target, true);
    }

    /// <summary>只移除仍与目录记录一致的用户皮肤，不删除程序目录或原始下载文件。</summary>
    public void Remove(SkinEntry entry)
    {
        CheckInstalled(entry);
        File.Delete(entry.FilePath);
    }

    private void CheckFolder()
    {
        if (File.GetAttributes(UserFolder).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException(Loc.Get("Skin.CannotModifyTheSkinFolderThrough"));
    }

    private void CheckInstalled(SkinEntry entry)
    {
        if (!entry.CanRemove || !FileNames.Equals(Path.GetDirectoryName(entry.FilePath), UserFolder) ||
            !FileNames.Equals(Path.GetFullPath(entry.FilePath), entry.FilePath))
            throw new IOException(Loc.Get("Skin.OnlySkinsInTheUserFolder"));
        CheckFolder();
        try
        {
            if (Entry(Read(entry.FilePath), entry.FilePath, true) == entry) return;
        }
        catch (InvalidDataException) { }
        throw new IOException(Loc.Get("Skin.SkinFileChangedRefreshTheList"));
    }
}
