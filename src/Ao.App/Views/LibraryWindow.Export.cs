using Ao.App.Library;
using Ao.App.ViewModels;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace Ao.App.Views;

public partial class LibraryWindow
{
    private void OnEditSong(object? sender, RoutedEventArgs e)
    {
        if (Selected is { } row) EditSong(row.Song);
    }

    private void EditSong(Song song, bool preview = false) => _ = RunAsync(() => EditSongAsync(song, preview));

    private void EditCover(string? path)
    {
        if (Working || Songs.SelectedItems?.Count != 1 || Selected is not { Song: { Missing: false } song }) return;
        _ = RunAsync(async () =>
        {
            var cover = await CoverCropWindow.PickAsync(this, song.Folder, path, saveDirectly: true);
            if (cover == null) return;
            await Task.Run(() => _library.SaveCover(song.Folder, cover), Token);
            await ReloadAsync();
        });
    }

    internal Task ShowPreviewAsync(PreviewSource source) => RunAsync(async () =>
    {
        var song = await Task.Run(() => _library.ReadSong(source.Folder), Token);
        Token.ThrowIfCancellationRequested();
        if (!_host.MatchesPreview(source) || song.Missing)
            throw new IOException("A+ 已切换谱面，请重新选择试听片段。");
        await EditSongAsync(song, true, source);
        if (_browser.Root.Length == 0) await ReloadAsync(locate: source.Folder);
    });

    private async Task EditSongAsync(Song song, bool preview, PreviewSource? source = null)
    {
        async Task SaveAsync(SongEdit edit)
        {
            if (source != null)
            {
                if (!_host.MatchesPreview(source)) throw new IOException("A+ 已切换谱面，未写入旧选区。");
                await Task.Run(() => _library.Scan(imports: [song.Folder], ct: Token), Token);
            }
            await Task.Run(() =>
            {
                void SaveMetadata() => _library.SaveSlst(song.Folder, edit.Json, edit.Mapping);
                if (edit.Cover is { } cover)
                    _library.SaveCover(song.Folder, cover, edit.Json == null ? null : SaveMetadata);
                else SaveMetadata();
            }, Token);
        }
        if (await new SlstWindow(song, SaveAsync, preview, source).ShowDialog<bool>(this))
            await ReloadAsync(locate: source?.Folder);
    }

    private void OnExport(object? sender, RoutedEventArgs e)
    {
        var selected = Songs.SelectedItems?.OfType<LibraryRow>().Select(row => row.Song).ToArray() ?? [];
        bool available = selected.Length > 0 && selected.All(s => !s.Missing);
        var menu = new ContextMenu();
        menu.Items.Add(ActionItem("导出到壳子 songs…", () => ExportToShell(selected), available));
        menu.Items.Add(ActionItem("检查壳子…", () => ExportToShell([])));
        foreach (var shell in ExportPaths.Load().Profiles)
        {
            string path = shell.Folder;
            var entry = new MenuItem { Header = new TextBlock { Text = path, MaxWidth = 460,
                TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis } };
            ToolTip.SetTip(entry, path);
            entry.Items.Add(ActionItem("导出所选谱面…", () => ExportToShell(selected, path), available));
            entry.Items.Add(ActionItem("检查壳子…", () => ExportToShell([], path)));
            if (shell.Packs.Count + shell.Backgrounds.Count > 0)
                entry.Items.Add(ActionItem("清除替换关系…", () => ForgetShell(path, false)));
            entry.Items.Add(ActionItem("忘记此壳子…", () => ForgetShell(path, true)));
            menu.Items.Add(entry);
        }
        if (available && selected.Length == 1)
        {
            var song = selected[0];
            menu.Items.Add(new Separator());
            menu.Items.Add(ActionItem("单曲 ZIP…", () => ExportOne(song, ExportKind.Zip)));
            menu.Items.Add(ActionItem("单曲文件夹…", () => ExportOne(song, ExportKind.Folder)));
            menu.Items.Add(ActionItem("仅 SLST…", () => ExportOne(song, ExportKind.Slst)));
            if (LevelPicker.SelectedItem is Difficulty level)
            {
                menu.Items.Add(new Separator());
                menu.Items.Add(ActionItem($"仅 {level.Label} 及资源 (ZIP)…", () => ExportOne(song, ExportKind.Zip, level.Number)));
                menu.Items.Add(ActionItem($"仅 {level.Number}.aff…", () => ExportOne(song, ExportKind.Aff, level.Number)));
            }
        }
        menu.Open(ExportButton);
    }

    private void ForgetShell(string path, bool remove) => _ = RunAsync(async () =>
    {
        var prefs = ExportPaths.Load();
        var profile = prefs.Profile(path);
        var refs = profile.Packs.Concat(profile.Backgrounds).Select(p => $"{p.Key} → {p.Value}");
        if (await Ask(remove ? "忘记此壳子和替换关系？" : "清除此壳子的替换关系？",
            path + "\n" + string.Join("\n", refs) + "\n不会修改壳子文件。", "确认", safeDefault: true) == null) return;
        if (remove)
        {
            prefs.Profiles.Remove(profile);
            if (LibraryPath.Comparer.Equals(prefs.Shell, path)) prefs.Shell = prefs.Profiles.FirstOrDefault()?.Folder;
        }
        else { profile.Packs.Clear(); profile.Backgrounds.Clear(); }
        prefs.Save();
    });

    internal static async Task<string?> PickOutput(Window owner, bool shell)
    {
        var prefs = ExportPaths.Load();
        string? previous = shell ? prefs.Shell : prefs.Single;
        var start = previous != null && Directory.Exists(previous)
            ? await owner.StorageProvider.TryGetFolderFromPathAsync(new Uri(previous)) : null;
        var picked = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = shell ? "选择壳子的 songs 文件夹" : "选择单曲导出目录",
            AllowMultiple = false,
            SuggestedStartLocation = start
        });
        var result = picked.FirstOrDefault()?.TryGetLocalPath();
        if (result == null) return null;
        if (shell)
        {
            if (!File.Exists(Path.Combine(result, "songlist"))) throw new IOException("请选择包含 songlist 的壳子 songs 文件夹。");
            prefs.Shell = result;
            prefs.Profile(result);
        }
        else prefs.Single = result;
        prefs.Save();
        return result;
    }

    private void ExportOne(Song song, ExportKind kind, int? source = null) => _ = RunAsync(async () =>
    {
        if (await PickOutput(this, false) is not { } folder) return;
        string result = await Task.Run(() => SongPackage.ExportSingle(song, folder, kind, source, Token), Token);
        string dependencies = kind == ExportKind.Aff ? "" : $"　目标壳子需提供曲包 {song.Pack ?? "base"} 和背景 {song.Background ?? "base_light"}。";
        Message($"已导出磁盘上保存的版本　{result}" + dependencies);
    });

    private void ExportToShell(Song[] selected, string? path = null) => _ = RunAsync(async () =>
    {
        if ((path ?? await PickOutput(this, true)) is not { } folder) return;
        var prefs = ExportPaths.Load();
        prefs.Shell = folder;
        var profile = prefs.Profile(folder);
        var plan = await Task.Run(() => new ShellExport(folder, selected, profile), Token);
        bool changed = false;
        foreach (var (pack, id) in plan.Missing)
        {
            if ((pack ? plan.Catalog.Packs : plan.Catalog.Backgrounds).Length == 0) continue;
            var picker = new ShellChoiceWindow(plan.Catalog, pack, id, replacing: true);
            if (await picker.ShowDialog<string?>(this) is not { } replacement) return;
            profile.Overrides(pack)[id] = replacement;
            changed = true;
        }
        if (changed) plan = await Task.Run(() => new ShellExport(folder, selected, profile), Token);
        var lines = new List<string> { folder };
        if (plan.Errors.Count > 0) lines.AddRange(new[] { "", "需要处理" }.Concat(plan.Errors));
        if (plan.Changes.Count > 0) lines.AddRange(new[] { "", "本次变更" }.Concat(plan.Changes));
        if (plan.Issues.Count > 0) lines.AddRange(new[] { "", "壳子已有问题" }.Concat(plan.Issues));
        if (!plan.CanExport)
        {
            string title = selected.Length > 0 ? "请先修正导出问题" :
                plan.Issues.Count == 0 ? "未发现配置冲突" : $"发现 {plan.Issues.Count} 个已有问题";
            await Ask(title, string.Join(Environment.NewLine, lines), "知道了", null);
            return;
        }
        lines.Add("\n使用磁盘上已保存的版本。原总表和被替换的文件会在目标目录内备份。");
        if (await Ask(plan.Summary, string.Join(Environment.NewLine, lines), "开始导出", safeDefault: true) == null) return;
        await Task.Run(() => plan.ApplyAsync(_host.CheckLibraryOccupancyAsync, Token), Token);
        try { prefs.Save(); }
        catch (IOException ex) { Message($"已成功导出，壳子配置未保存。{ex.Message}"); return; }
        Message($"已导出 {selected.Length} 首，备份位于 {plan.Backup}");
    });
}
