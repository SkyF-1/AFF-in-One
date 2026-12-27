using System.IO.Compression;
using Ao.Core.Preferences;
using Ao.Core.Skins;

internal static class SkinChecks
{
    private const string Manifest = """
        {
          "schemaVersion": 1, "id": "jade", "name": "青玉", "version": "1.0.0", "author": "AO",
          "light": { "PanelBackground": "#FFFFFF" }, "dark": { "PanelBackground": "#221F2F" },
          "artwork": { "title": { "width": 80, "height": 30, "layers": [
            { "path": "M0 0L10 12Z", "fill": "RibbonAccent", "opacity": 0.3 }
          ] } }
        }
        """;

    public static void Run(Action<string, bool> check)
    {
        var temp = Directory.CreateTempSubdirectory("ao-skins-");
        try
        {
            var store = new PreferencesStore(Path.Combine(temp.FullName, "preferences.json"));
            File.WriteAllText(store.Path, """{"appearance":{"theme":"dark"}}""");
            var settings = store.Load(out var warning);
            check("旧配置保留明暗主题并使用默认皮肤", warning == null &&
                settings.Appearance is { Theme: ThemePreference.Dark, Skin: "" });
            settings.Appearance.Skin = "jade";
            var copy = settings.Clone();
            settings.Appearance.Skin = "../outside";
            settings.Normalize();
            check("界面皮肤独立复制，非法标识回退默认", copy.Appearance.Skin == "jade" && settings.Appearance.Skin == "");
            check("保存并重载所选皮肤", store.Save(copy) == null &&
                store.Load(out warning).Appearance is { Theme: ThemePreference.Dark, Skin: "jade" } && warning == null);

            string app = temp.CreateSubdirectory("app").FullName;
            string user = temp.CreateSubdirectory("user").FullName;
            var catalog = new SkinCatalog(user, app);
            check("无皮肤包时目录可用", catalog.Discover().Count == 0 &&
                Rejects<FileNotFoundException>(() => catalog.Load("jade")));

            string original = Path.Combine(app, "jade.aoskin");
            WritePackage(original, Manifest);
            File.WriteAllText(Path.Combine(user, "broken.aoskin"), "not a ZIP");
            var bundled = catalog.Discover().Single();
            check("发现程序目录皮肤，跳过损坏包且禁止移除外部包", bundled.Id == "jade" &&
                !bundled.CanRemove && Rejects<IOException>(() => catalog.Remove(bundled)) && File.Exists(original));

            string source = Path.Combine(temp.FullName, "download.aoskin");
            WritePackage(source, Manifest.Replace("1.0.0", "2.0.0"));
            check("导入同名皮肤前必须确认", Rejects<IOException>(() => catalog.Import(source)));
            var installed = catalog.Import(source, overwrite: true);
            var loaded = catalog.Load("jade");
            check("用户目录皮肤优先，程序目录原包不变", installed.CanRemove &&
                catalog.Discover().Single().Version == "2.0.0" && loaded.Version == "2.0.0" &&
                SkinCatalog.Read(original).Version == "1.0.0");
            check("读取两套配色和声明式矢量装饰", loaded.Light["PanelBackground"] == "#FFFFFF" &&
                loaded.Dark["PanelBackground"] == "#221F2F" &&
                loaded.Artwork["title"].Layers.Single() is { Fill: "RibbonAccent", Opacity: 0.3 });

            WritePackage(source, Manifest.Replace("1.0.0", "3.0.0"));
            check("同 ID 更新不会静默覆盖已安装皮肤", Rejects<IOException>(() => catalog.Import(source)) &&
                catalog.Load("jade").Version == "2.0.0");
            installed = catalog.Import(source, overwrite: true);
            check("确认更新后只保留一个同 ID 选项", catalog.Load("jade").Version == "3.0.0" &&
                catalog.Discover().Count == 1);

            void Invalid(string name, string manifest, string? extraEntry = null)
            {
                WritePackage(source, manifest, extraEntry);
                check(name, Rejects<InvalidDataException>(() => catalog.Import(source, overwrite: true)));
            }
            Invalid("拒绝损坏的皮肤清单", "{");
            Invalid("拒绝路径形式的皮肤标识", Manifest.Replace("jade", "../jade"));
            Invalid("拒绝非法色值", Manifest.Replace("#FFFFFF", "transparent"));
            Invalid("拒绝非法矢量指令", Manifest.Replace("M0 0L10 12Z", "M0 0L10"));
            Invalid("拒绝越界 ZIP 条目", Manifest, "../outside.txt");
            Invalid("拒绝重复清单", Manifest, "skin.json");
            Invalid("按解压后大小限制清单", Manifest + new string(' ', 1024 * 1024));
            check("无效更新不会破坏已安装的皮肤", catalog.Load("jade").Version == "3.0.0");

            catalog.Remove(installed);
            check("移除用户副本后重新发现程序目录皮肤", !File.Exists(installed.FilePath) &&
                File.Exists(source) && catalog.Load("jade").Version == "1.0.0");
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    private static void WritePackage(string path, string manifest, string? extraEntry = null)
    {
        using var stream = File.Create(path);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        using (var writer = new StreamWriter(zip.CreateEntry("skin.json").Open())) writer.Write(manifest);
        if (extraEntry != null) zip.CreateEntry(extraEntry);
    }

    private static bool Rejects<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return true; }
        return false;
    }
}
