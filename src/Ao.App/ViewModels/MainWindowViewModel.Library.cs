using Ao.App.Library;
using Ao.App.Settings;
using Ao.Core;
using Ao.Core.Preferences;

namespace Ao.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal string? LibraryActiveFolder => _session.IsConnected ? _session.Project.Folder : null;
    internal int LibraryActiveDifficulty => _session.Project.Difficulty;
    internal bool MatchesPreview(PreviewSource source) => _session.CurrentChart?.ChartId == source.ChartId &&
        LibraryPath.Comparer.Equals(LibraryActiveFolder, source.Folder) && _session.Project.Difficulty == source.Difficulty;

    private async Task<float?> LibraryBpmAsync(string folder)
    {
        try { return await Task.Run(() => Song.ValidBpm(ChartLibrary.Create().ReadSong(folder).SlstBpm), _stopping); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Append(Loc.Format("Library.InvalidSlst", ex.Message));
            return null;
        }
    }

    // 拖入只建引用，不依赖桥接。移动、重命名及回收前必须确认宿主没有占用。
    internal async Task<string?> CheckLibraryOccupancyAsync()
    {
        _stopping.ThrowIfCancellationRequested();
        if (_session.IsConnected)
        {
            var info = await _session.RefreshProjectAsync(_stopping);
            if (info == null || info.Loading || _session.IsLoading || _session.IsSynchronizing || !_session.IsConnected ||
                (info.ChartLoaded && string.IsNullOrEmpty(_session.Project.Folder)))
                throw new IOException(Loc.Get("Library.AIsSwitchingProjectsCannotCheck"));
            return _session.Project.Folder;
        }

        if (_session.Connection != ConnectionState.Disconnected ||
            IsProcessRunning(GetArcadeProcessName(_preferences.Connection.ArcadePlusPath)) ||
            IsProcessRunning("Arcade-plus"))
            throw new IOException(Loc.Get("Library.ActiveFolderUnknown"));
        return null;
    }

    internal void LibraryFolderChanged(string source, string? target)
    {
        var affected = _recentCharts.Entries.Where(e => LibraryPath.Contains(source, e.AffPath)).ToArray();
        if (affected.Length == 0) return;
        foreach (var entry in affected)
        {
            if (target == null) _recentCharts.Entries.Remove(entry);
            else entry.AffPath = LibraryPath.ReplaceParent(entry.AffPath, source, target);
        }
        _lastRecordedAffPath = null;
        if (RecentChartsStore.Save(SettingsPaths.RecentChartsFile, _recentCharts) is { } error)
            Log.Append(Loc.Format("Actions.CouldNotSaveRecentCharts", error));
        RefreshRecentMenus();
    }
}
