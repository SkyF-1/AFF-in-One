using System.Diagnostics;
using Ao.App.Library;
using Ao.App.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using static Ao.App.Library.LibraryPath;

namespace Ao.App.Views;

public partial class LibraryWindow
{
    private void OnMore(object? sender, RoutedEventArgs e)
    {
        if (Selected != null) SongMenu(Selected).Open(MoreButton);
    }

    private void OnSongMenu(object? sender, ContextRequestedEventArgs e)
    {
        var item = (e.Source as Control)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
        if (item?.DataContext is not LibraryRow row || Working) return;
        Songs.SelectedItem = row;
        e.Handled = true;
        SongMenu(row).Open(item);
    }

    private static MenuItem ActionItem(string title, Action action, bool enabled = true)
    {
        var option = new MenuItem { Header = title, IsEnabled = enabled };
        option.Click += (_, _) => action();
        return option;
    }

    private ContextMenu SongMenu(LibraryRow row)
    {
        var menu = new ContextMenu();
        if (!row.Song.Missing)
        {
            menu.Items.Add(ActionItem(Loc.Get("Library.OpenInArcadeMenu"), () => OnOpen(null, new RoutedEventArgs()), _host.IsConnected));
            menu.Items.Add(ActionItem(Loc.Get("Library.Edit"), () => EditSong(row.Song)));
            menu.Items.Add(ActionItem(Loc.Get("Library.ExportSongZIP"), () => ExportOne(row.Song, ExportKind.Zip)));
            menu.Items.Add(ActionItem(Loc.Get("Library.OpenContainingFolder"), () => Explore(row.Folder)));
            if (!row.External) menu.Items.Add(ActionItem(Loc.Get("Library.RenameFolder"), () => Rename(row.Folder, false)));
            if (row.External)
                menu.Items.Add(ActionItem(Loc.Get("Library.MoveToLibrary"), () => _ = RunAsync(() => ConfirmMovesAsync([row.Folder], _browser.Root))));
            var destinations = new MenuItem { Header = Loc.Get("Library.MoveTo") };
            foreach (var section in _browser.Sections().Where(s => s.Kind == SectionKind.Managed &&
                         !Comparer.Equals(Path.GetDirectoryName(row.Folder), s.Path)))
            {
                string parent = section.Path!;
                destinations.Items.Add(ActionItem(section.IsRoot ? Loc.Get("Library.LibraryFolder") : Path.GetRelativePath(_browser.Root, parent),
                    () => _ = RunAsync(() => ConfirmMovesAsync([row.Folder], parent))));
            }
            if (destinations.Items.Count > 0) menu.Items.Add(destinations);
        }
        menu.Items.Add(ActionItem(Loc.Get("Library.RemoveFromLibrary"), () => _ = RunAsync(async () =>
        {
            if (await Ask(Loc.Format("Library.RemoveFromTheLibrary", row.DisplayTitle), Loc.Get("Library.TheOriginalFilesWillBeKept"),
                    Loc.Get("Common.Remove"), safeDefault: true) == null) return;
            await Task.Run(() => _library.Remove(row.Folder), Token);
            await ReloadAsync();
        })));
        if (!row.Song.Missing)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(ActionItem(Loc.Get("Library.DeleteChartFiles"), () => _ = RunAsync(async () =>
            {
                if (await Ask(Loc.Format("Library.MoveToTheRecycleBin", row.DisplayTitle),
                        Loc.Format("Library.TheEntireFolderWillBeMoved", row.Folder), Loc.Get("Library.MoveToRecycleBin"),
                        safeDefault: true) == null) return;
                await Task.Run(() => _library.DeleteAsync(row.Folder, _host.CheckLibraryOccupancyAsync, Token), Token);
                _host.LibraryFolderChanged(row.Folder, null);
                await ReloadAsync();
            })));
        }
        return menu;
    }

    private void OnLocationMenu(object? sender, ContextRequestedEventArgs e)
    {
        var item = (e.Source as Control)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
        if (item?.DataContext is not LibrarySection { Path: { } path } section || Working) return;
        e.Handled = true;
        Locations.SelectedItem = section;
        var menu = new ContextMenu();
        menu.Items.Add(ActionItem(Loc.Get("Library.OpenFolder"), () => Explore(path)));
        if (section.Kind == SectionKind.Managed) menu.Items.Add(ActionItem(Loc.Get("Library.NewFolderMenu"), () => CreateFolder(path)));
        if (section.IsCategory) menu.Items.Add(ActionItem(Loc.Get("Library.RenameFolder"), () => Rename(path, true)));
        menu.Open(item);
    }

    private void Explore(string folder)
    {
        try
        {
            if (!Directory.Exists(folder)) throw new IOException(Loc.Format("Library.FolderNotFound", folder));
            Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true, ArgumentList = { folder } })?.Dispose();
        }
        catch (Exception ex) { Message(ex.Message); }
    }

    private void OnNewFolder(object? sender, RoutedEventArgs e) =>
        CreateFolder(Scope is { Kind: SectionKind.Managed, Path: { } folder } ? folder : _browser.Root);

    private void CreateFolder(string parent) => _ = RunAsync(async () =>
    {
        var name = await Ask(Loc.Get("Library.NewFolder"), parent, Loc.Get("Library.Create"), name: "");
        if (name == null) return;
        string path = await Task.Run(() => _library.CreateFolder(parent, name), Token);
        await ReloadAsync(category: path);
    });

    private void Rename(string source, bool category) => _ = RunAsync(async () =>
    {
        var name = await Ask(Loc.Get("Library.ConfirmRename"), source, Loc.Get("Library.Rename"), name: Path.GetFileName(source));
        if (name == null || name == Path.GetFileName(source)) return;
        string path = await MoveAsync(source, Path.GetDirectoryName(source)!, name, category);
        await ReloadAsync(locate: category ? null : path, category: category ? path : null);
    });

    private static readonly DataFormat<string> InternalDrag = DataFormat.CreateStringApplicationFormat("ao-library-row");
    private (Point Start, string Path, bool Category)? _pending;
    private (string Path, bool Category)? _dragging;
    private ListBoxItem? _target;

    private void AttachDragging()
    {
        foreach (var list in new[] { Songs, Locations })
        {
            list.AddHandler(PointerPressedEvent, (_, e) =>
            {
                _pending = null;
                if (Working || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed ||
                    e.Source is not Control c || c.FindAncestorOfType<Button>(includeSelf: true) != null) return;
                var item = c.FindAncestorOfType<ListBoxItem>(includeSelf: true);
                if (item?.DataContext is LibraryRow { Song.Missing: false } row)
                    _pending = (e.GetPosition(this), row.Folder, false);
                else if (item?.DataContext is LibrarySection { IsCategory: true, Path: { } path })
                    _pending = (e.GetPosition(this), path, true);
            }, RoutingStrategies.Tunnel);
            list.AddHandler(PointerReleasedEvent, (_, _) => _pending = null, RoutingStrategies.Tunnel);
            list.AddHandler(PointerMovedEvent, StartDrag, RoutingStrategies.Tunnel);
        }

        DragDrop.SetAllowDrop(Locations, true);
        Locations.AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            if (_dragging == null || !e.DataTransfer.Contains(InternalDrag)) return;
            var item = (e.Source as Control)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
            SetTarget(CanDrop(item) ? item : null);
            e.DragEffects = _target == null ? DragDropEffects.None : DragDropEffects.Move;
            e.Handled = true;
        });
        Locations.AddHandler(DragDrop.DragLeaveEvent, (_, _) => SetTarget(null));
        Locations.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            if (_dragging is not { } drag || !e.DataTransfer.Contains(InternalDrag)) return;
            var item = (e.Source as Control)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
            if (!CanDrop(item) || item?.DataContext is not LibrarySection { Path: { } parent }) return;
            e.Handled = true;
            e.DragEffects = DragDropEffects.Move;
            // 等待系统拖放循环退出，避免在拖放回调内打开模态窗口。
            Dispatcher.UIThread.Post(() => _ = RunAsync(async () =>
            {
                if (!drag.Category) await ConfirmMovesAsync([drag.Path], parent);
                else
                {
                    if (await Ask(Loc.Get("Library.MoveEntireFolder"), Loc.Format("Library.MoveDestination", drag.Path, parent), Loc.Get("Library.ConfirmMove"), safeDefault: true) == null) return;
                    string path = await MoveAsync(drag.Path, parent, Path.GetFileName(drag.Path), true);
                    await ReloadAsync(category: path);
                }
            }));
        });
    }

    private bool CanDrop(ListBoxItem? item) => !Working && _dragging is { } drag &&
        item?.DataContext is LibrarySection { Kind: SectionKind.Managed, Path: { } parent } &&
        !Contains(drag.Path, parent) && !Comparer.Equals(Path.GetDirectoryName(drag.Path), parent);

    private void SetTarget(ListBoxItem? target)
    {
        if (target == _target) return;
        _hover.Stop();
        _target?.Classes.Remove("dropTarget");
        _target = target;
        _target?.Classes.Add("dropTarget");
        if (target?.DataContext is LibrarySection { Branch: true, Expanded: false }) _hover.Start();
    }

    private async void StartDrag(object? sender, PointerEventArgs e)
    {
        if (_pending is not { } pending || _dragging != null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var delta = e.GetPosition(this) - pending.Start;
        if (Math.Abs(delta.X) < 6 && Math.Abs(delta.Y) < 6) return;
        _pending = null;
        _dragging = (pending.Path, pending.Category);
        try
        {
            var transfer = new DataTransfer();
            transfer.Add(DataTransferItem.Create(InternalDrag, "row"));
            await DragDrop.DoDragDropAsync(e, transfer, DragDropEffects.Move);
        }
        catch (Exception ex) { Message(ex.Message); }
        finally { _dragging = null; SetTarget(null); }
    }
}
