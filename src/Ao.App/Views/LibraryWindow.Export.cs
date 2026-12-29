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
            throw new IOException(Loc.Get("Library.TheActiveAChartChangedSelect"));
        await EditSongAsync(song, true, source);
        if (_browser.Root.Length == 0) await ReloadAsync(locate: source.Folder);
    });

    private async Task EditSongAsync(Song song, bool preview, PreviewSource? source = null)
    {
        async Task SaveAsync(SongEdit edit)
        {
            if (source != null)
            {
                if (!_host.MatchesPreview(source)) throw new IOException(Loc.Get("Library.ASwitchedChartsThePreviousRange"));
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
        menu.Items.Add(ActionItem(Loc.Get("Export.ExportToShellSongs"), () => ExportToShell(selected), available));
        menu.Items.Add(ActionItem(Loc.Get("Export.CheckShell"), () => ExportToShell([])));
        foreach (var shell in ExportPaths.Load().Profiles)
        {
            string path = shell.Folder;
            var entry = new MenuItem { Header = new TextBlock { Text = path, MaxWidth = 460,
                TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis } };
            ToolTip.SetTip(entry, path);
            entry.Items.Add(ActionItem(Loc.Get("Export.ExportSelectedCharts"), () => ExportToShell(selected, path), available));
            entry.Items.Add(ActionItem(Loc.Get("Export.CheckShell"), () => ExportToShell([], path)));
            if (shell.Packs.Count + shell.Backgrounds.Count > 0)
                entry.Items.Add(ActionItem(Loc.Get("Export.ClearReplacements"), () => ForgetShell(path, false)));
            entry.Items.Add(ActionItem(Loc.Get("Export.ForgetShell"), () => ForgetShell(path, true)));
            menu.Items.Add(entry);
        }
        if (available && selected.Length == 1)
        {
            var song = selected[0];
            menu.Items.Add(new Separator());
            menu.Items.Add(ActionItem(Loc.Get("Export.SongZIP"), () => ExportOne(song, ExportKind.Zip)));
            menu.Items.Add(ActionItem(Loc.Get("Export.SongFolder"), () => ExportOne(song, ExportKind.Folder)));
            menu.Items.Add(ActionItem(Loc.Get("Export.SLSTOnly"), () => ExportOne(song, ExportKind.Slst)));
            if (LevelPicker.SelectedItem is Difficulty level)
            {
                menu.Items.Add(new Separator());
                menu.Items.Add(ActionItem(Loc.Format("Export.WithAssetsZIP", level.Label), () => ExportOne(song, ExportKind.Zip, level.Number)));
                menu.Items.Add(ActionItem(Loc.Format("Export.AffOnly", level.Number), () => ExportOne(song, ExportKind.Aff, level.Number)));
            }
        }
        menu.Open(ExportButton);
    }

    private void ForgetShell(string path, bool remove) => _ = RunAsync(async () =>
    {
        var prefs = ExportPaths.Load();
        var profile = prefs.Profile(path);
        var refs = profile.Packs.Concat(profile.Backgrounds).Select(p => $"{p.Key} → {p.Value}");
        if (await Ask(remove ? Loc.Get("Export.ForgetThisShellAndItsReplacements") : Loc.Get("Export.ClearThisShellsReplacements"),
            path + "\n" + string.Join("\n", refs) + Loc.Get("Export.ShellFilesWillNotChange"), Loc.Get("Export.Confirm"), safeDefault: true) == null) return;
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
            Title = shell ? Loc.Get("Export.SelectTheShellsSongsFolder") : Loc.Get("Export.SelectSongExportFolder"),
            AllowMultiple = false,
            SuggestedStartLocation = start
        });
        var result = picked.FirstOrDefault()?.TryGetLocalPath();
        if (result == null) return null;
        if (shell)
        {
            if (!File.Exists(Path.Combine(result, "songlist"))) throw new IOException(Loc.Get("Export.SelectTheShellsSongsFolderContaining"));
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
        string dependencies = kind == ExportKind.Aff ? "" : Loc.Format("Export.RequiredShellResources", song.Pack ?? "base", song.Background ?? "base_light");
        Message(Loc.Format("Export.ExportedTheVersionSavedOnDisk", result) + dependencies);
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
        if (plan.Errors.Count > 0) lines.AddRange(new[] { "", Loc.Get("Export.NeedsAttention") }.Concat(plan.Errors));
        if (plan.Changes.Count > 0) lines.AddRange(new[] { "", Loc.Get("Export.Changes") }.Concat(plan.Changes));
        if (plan.Issues.Count > 0) lines.AddRange(new[] { "", Loc.Get("Export.ExistingShellIssues") }.Concat(plan.Issues));
        if (!plan.CanExport)
        {
            string title = selected.Length > 0 ? Loc.Get("Export.FixExportIssuesFirst") :
                plan.Issues.Count == 0 ? Loc.Get("Export.NoConfigurationConflicts") : Loc.Format("Export.ExistingIssues", plan.Issues.Count);
            await Ask(title, string.Join(Environment.NewLine, lines), Loc.Get("Library.GotIt"), showCancel: false);
            return;
        }
        lines.Add(Loc.Get("Export.DiskFilesHint"));
        if (await Ask(plan.Summary, string.Join(Environment.NewLine, lines), Loc.Get("Export.StartExport"), safeDefault: true) == null) return;
        await Task.Run(() => plan.ApplyAsync(_host.CheckLibraryOccupancyAsync, Token), Token);
        try { prefs.Save(); }
        catch (IOException ex) { Message(Loc.Format("Export.ExportedButShellSettingsCouldNot", ex.Message)); return; }
        Message(Loc.Format("Export.SongsExportedBackup", selected.Length, plan.Backup));
    });
}
