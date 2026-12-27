using Ao.App.Library;

internal static class CoverSaveSmoke
{
    public static void Run(string temp, Action<string, bool> check)
    {
        var root = Path.Combine(temp, "cover-save");
        var library = new ChartLibrary(Path.Combine(root, "library.db"), Path.Combine(root, "songs"));
        var folder = Directory.CreateDirectory(Path.Combine(root, "songs", "demo")).FullName;
        string FileInSong(string name) => Path.Combine(folder, name);
        bool Has(string name, byte value) => File.ReadAllBytes(FileInSong(name)) is [var b] && b == value;
        bool Clean() => !Directory.EnumerateDirectories(folder, ".ao-cover-*").Any();
        static bool Refuses(Action action)
        {
            try { action(); return false; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
        }

        File.WriteAllText(FileInSong("2.aff"), "fixture");
        foreach (string name in new[] { "base.jpg", "1080_base.jpg", "base.png", "2.jpg", "2_256.jpg" })
            File.WriteAllBytes(FileInSong(name), [1]);
        library.Scan();
        var edit = new CoverEdit([2], [3], [4]);
        bool applied = false;
        bool failed = Refuses(() => library.SaveCover(folder, edit, () =>
        {
            applied = Has("base.jpg", 2) && Has("base_256.jpg", 3) && Has("1080_base.jpg", 4);
            throw new IOException("metadata");
        }));
        check("配置提交失败恢复全部旧曲绘并移除新建的缩略图", applied && failed && Clean() &&
            Has("base.jpg", 1) && Has("1080_base.jpg", 1) && !File.Exists(FileInSong("base_256.jpg")));

        library.SaveCover(folder, edit with { HighResolution = null });
        check("可单独保存两张曲绘，不改高清图、独立曲绘、原图及 SLST", Clean() &&
            Has("base.jpg", 2) && Has("base_256.jpg", 3) && Has("1080_base.jpg", 1) &&
            Has("2.jpg", 1) && Has("2_256.jpg", 1) && Has("base.png", 1) && library.ReadSong(folder).Slst == null);

        var changed = new CoverEdit([5], [6], [7]);
        using (File.Open(FileInSong("base_256.jpg"), FileMode.Open, FileAccess.Read, FileShare.None))
            failed = Refuses(() => library.SaveCover(folder, changed));
        check("缩略图被锁定时回滚已替换的主图", failed && Clean() && Has("base.jpg", 2) && Has("base_256.jpg", 3));

        library.SaveCover(folder, changed, () => library.SaveSlst(folder, """{"id":"demo"}""", "01234"));
        check("同步高清图仅更新已有规格，并可同时保存配置", Clean() && Has("base.jpg", 5) &&
            Has("base_256.jpg", 6) && Has("1080_base.jpg", 7) && !File.Exists(FileInSong("1080_base_256.jpg")) &&
            library.ReadSong(folder).Slst != null);
        File.WriteAllBytes(FileInSong("1080_base_256.jpg"), [1]);
        library.SaveCover(folder, edit);
        check("已有高清缩略图与普通缩略图同步更新", Has("1080_base_256.jpg", 3) && Has("base_256.jpg", 3));

        Directory.Move(folder, folder + "-old");
        Directory.CreateDirectory(folder);
        File.WriteAllText(FileInSong("2.aff"), "other project");
        check("拒绝向原路径下被替换的其他工程写曲绘", Refuses(() => library.SaveCover(folder, edit)) &&
            !File.Exists(FileInSong("base.jpg")) && !File.Exists(FileInSong("base_256.jpg")));
    }
}
