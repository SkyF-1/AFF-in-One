using System.IO.Compression;
using System.Text.Json.Nodes;
using Ao.App.Library;
using Ao.App.ViewModels;
using SkiaSharp;

internal static class LibraryExportSmoke
{
    public static void Run(string temp, Action<string, bool> check)
    {
        var root = Path.Combine(temp, "export");
        string shell = Directory.CreateDirectory(Path.Combine(root, "shell", "songs")).FullName;
        string source = Directory.CreateDirectory(Path.Combine(root, "projects", "test")).FullName;
        string singles = Directory.CreateDirectory(Path.Combine(root, "singles")).FullName;
        string list = Path.Combine(shell, "songlist");
        const string empty = """{"unrelated":7,"songs":[]}""";
        File.WriteAllText(list, empty);
        File.WriteAllText(Path.Combine(shell, "packlist"), """{"packs":[{"id":"base"}]}""");
        string sourceList = """
            {"songs":[{"id":"test","title_localized":{"en":"Demo","ja":"デモ"},"artist":"Test","set":"base",
              "bg":"base_light","side":0,"bpm":"120","bpm_base":120,"audioPreview":500,"audioPreviewEnd":5000,
              "difficulties":[{"ratingClass":2,"rating":9,"ratingPlus":true,"chartDesigner":"D"}]}]}
            """;
        File.WriteAllText(Path.Combine(source, "songlist.txt"), sourceList);
        File.WriteAllText(Path.Combine(source, "2.aff"), "fixture");
        File.WriteAllText(Path.Combine(source, "base.ogg"), "binary-copy-test");
        File.WriteAllText(Path.Combine(source, "private.txt"), "not exported");
        using (var image = new SKBitmap(4, 4))
        using (var jpeg = image.Encode(SKEncodedImageFormat.Jpeg, 80))
        using (var stream = File.Create(Path.Combine(source, "base.jpg"))) jpeg.SaveTo(stream);
        var lib = new ChartLibrary(Path.Combine(root, "db"), Path.GetDirectoryName(source)!);
        var snapshot = lib.Scan();
        var song = snapshot.Songs.Single();
        var browser = new LibraryBrowser();
        browser.Load(snapshot, null, "ja");
        var japanese = browser.Rows.Single();
        string package = SongPackage.Prepare(japanese.Song).SingleList();
        browser.Load(snapshot, null, "ko");
        check("切换曲名显示语言只影响展示，搜索和打包保留全部曲名",
            japanese.DisplayTitle == "デモ" && japanese.Song.EnglishTitle == "Demo" &&
            browser.Rows.Single().DisplayTitle == "Demo" && browser.Filter(null, "デモ").Length == 1 &&
            SongPackage.Prepare(browser.Rows.Single().Song).SingleList() == package &&
            JsonNode.DeepEquals(Slst.ParseOne(package)["title_localized"], Slst.ParseOne(sourceList)["title_localized"]));
        check("导出检测曲目 ID 重复", !new ShellExport(shell, [song, song]).CanExport);
        var plan = new ShellExport(shell, [song]);
        if (!plan.CanExport) throw new InvalidDataException(string.Join(Environment.NewLine, plan.Errors));
        check("预览壳子导出无文件写入", plan.CanExport && !Directory.Exists(Path.Combine(shell, "test")) && File.ReadAllText(list) == empty);
        static Task<string?> NoProject() => Task.FromResult<string?>(null);
        void Apply(ShellExport export) => export.ApplyAsync(NoProject, default).GetAwaiter().GetResult();
        bool Refuses(Action action)
        {
            try { action(); return false; }
            catch (Exception e) when (e is InvalidDataException or IOException) { return true; }
        }

        Apply(plan);
        string dir = Path.Combine(shell, "test");
        check("壳子合并保留未知字段并备份总表，补全缩略图，排除工程私有文件",
            JsonNode.Parse(File.ReadAllText(list))?["unrelated"]?.ToString() == "7" &&
            File.ReadAllText(Path.Combine(plan.Backup!, "songlist")) == empty &&
            File.Exists(Path.Combine(dir, "base_256.jpg")) && !File.Exists(Path.Combine(dir, "private.txt")));
        var existing = JsonNode.Parse(File.ReadAllText(list))!;
        existing["songs"]![0]!["idx"] = 6;
        File.WriteAllText(list, existing.ToJsonString());
        File.WriteAllText(Path.Combine(source, "2.aff"), "updated");
        var updated = new ShellExport(shell, [song]);
        check("拒绝写入被 A+ 占用的壳子目标", Refuses(() => updated.ApplyAsync(() => Task.FromResult<string?>(dir), default).GetAwaiter().GetResult()));
        Apply(updated);
        check("同 ID 更新只改一条，保留目标 idx 并备份旧资源",
            JsonNode.Parse(File.ReadAllText(list))?["songs"] is JsonArray { Count: 1 } array && array[0]!["idx"]!.ToString() == "6" &&
            File.ReadAllText(Path.Combine(updated.Backup!, "test", "2.aff")) == "fixture" &&
            File.ReadAllText(Path.Combine(dir, "2.aff")) == "updated");
        var stale = new ShellExport(shell, [song]);
        File.AppendAllText(list, " ");
        check("预览后总表变化阻止提交", Refuses(() => Apply(stale)));
        string before = File.ReadAllText(list);
        File.WriteAllText(Path.Combine(source, "2.aff"), "must revert");
        File.WriteAllText(Path.Combine(source, "preview.ogg"), "fixture");
        Directory.CreateDirectory(Path.Combine(dir, "preview.ogg"));
        var fail = new ShellExport(shell, [song]);
        check("中途遇到同名目录回滚先前替换", Refuses(() => Apply(fail)) &&
            File.ReadAllText(Path.Combine(dir, "2.aff")) == "updated" && File.ReadAllText(list) == before);
        var config = Slst.For(song);
        config["id"] = "remapped";
        config["difficulties"]![0]!["ratingClass"] = 3;
        lib.SaveSlst(source, config.ToJsonString(), "xx3xx");
        var changed = lib.Scan().Songs.Single();
        string zipFile = SongPackage.ExportSingle(changed, singles, ExportKind.Zip, 2, default);
        using var zip = ZipFile.OpenRead(zipFile);
        check("单曲 ZIP 只打包指定难度，导出时改名，不影响原始文件", zip.GetEntry("remapped/3.aff") != null &&
            zip.GetEntry("remapped/2.aff") == null && zip.GetEntry("remapped/songlist.txt") != null &&
            File.Exists(Path.Combine(source, "2.aff")) && File.ReadAllText(Path.Combine(source, "songlist.txt")) == sourceList);
        string standalone = SongPackage.ExportSingle(changed, singles, ExportKind.Folder, null, default);
        string slst = SongPackage.ExportSingle(changed, singles, ExportKind.Slst, null, default);
        string aff = SongPackage.ExportSingle(changed, singles, ExportKind.Aff, 2, default);
        check("文件夹、仅 SLST 和仅 AFF 可独立导出，拒绝重复覆盖",
            File.Exists(Path.Combine(standalone, "3.aff")) && File.Exists(aff) &&
            Slst.ParseOne(File.ReadAllText(slst))["title_localized"]?["ja"]?.ToString() == "デモ" &&
            Refuses(() => SongPackage.ExportSingle(changed, singles, ExportKind.Folder, null, default)));
        config["id"] = "..";
        check("非法曲目 ID 无法逃出目标目录", Refuses(() => SongPackage.Prepare(changed with { Slst = config.ToJsonString() })));
        var batch = new ShellExport(shell, [changed, changed with { Slst = changed.Slst!.Replace("remapped", "second") }]);
        Apply(batch);
        check("批量添加多个配置", Directory.Exists(Path.Combine(shell, "second")) &&
            JsonNode.Parse(File.ReadAllText(list))?["songs"]?.AsArray().Count == 3);
        var bgFolder = Directory.CreateDirectory(Path.Combine(root, "shell", "img", "bg")).FullName;
        File.Copy(Path.Combine(source, "base.jpg"), Path.Combine(bgFolder, "base_light.jpg"));
        var own = Slst.For(song);
        own["set"] = "custom"; own["bg"] = "sunset"; own["id"] = "extra";
        var mapped = song with { Slst = own.ToJsonString() };
        var profile = new ShellProfile { Folder = shell, Packs = { ["custom"] = "base" }, Backgrounds = { ["sunset"] = "base_light" } };
        var missing = new ShellExport(shell, [mapped]);
        check("一次收集缺失的曲包和背景并阻止提交", !missing.CanExport && missing.Missing.Count == 2);
        var resolved = new ShellExport(shell, [mapped], profile);
        Apply(resolved);
        var result = JsonNode.Parse(File.ReadAllText(list))!["songs"]!.AsArray().Last()!;
        check("只在指定壳子替换引用，单曲导出仍保留原值", result["set"]!.ToString() == "base" && result["bg"]!.ToString() == "base_light" &&
            SongPackage.Prepare(mapped).Metadata["bg"]!.ToString() == "sunset" && !new ShellExport(shell, [mapped]).CanExport);
        var staleResources = new ShellExport(shell, [mapped], profile);
        File.Delete(Path.Combine(bgFolder, "base_light.jpg"));
        check("预览后背景被移除时阻止提交", Refuses(() => Apply(staleResources)));
    }
}
