using Microsoft.VisualBasic.FileIO;
using static Ao.App.Library.LibraryPath;

namespace Ao.App.Library;

internal sealed partial class ChartLibrary
{
    public static void CheckOccupancy(string source, string? activeProject)
    {
        if (string.IsNullOrWhiteSpace(activeProject)) return;
        string active = Full(activeProject);
        // 通过联接点、短文件名或不同盘符访问同一工程时，路径字符串可能并不相同。
        string? sourceId = Identity(source);
        for (string? path = active; path != null; path = Path.GetDirectoryName(path))
            if (Comparer.Equals(path, source) || sourceId != null && Identity(path) == sourceId)
                throw new IOException(Loc.Format("Library.CloseBeforeMove", Path.GetFileName(source)));
    }

    private void CheckSource(LibraryIndex db, string path, bool category)
    {
        CheckPlainDirectory(path);
        if (Path.GetDirectoryName(path) == null || Contains(path, database) || Contains(path, AppContext.BaseDirectory) ||
            db.Root == null || Contains(path, db.Root))
            throw new IOException(Loc.Get("Library.CannotMoveOrDeleteTheLibrary"));
        if (category)
        {
            if (!Contains(db.Root, path) || SongMetadata.HasChart(path)) throw new IOException(Loc.Get("Library.TheCategoryFolderHasChangedRefresh"));
        }
        else
        {
            if (!db.Records.TryGetValue(path, out var entry) || entry.Excluded || !SongMetadata.HasChart(path)
                || entry.FileId != null && entry.FileId != Identity(path))
                throw new IOException(Loc.Get("Library.TheChartFolderHasChangedRefresh"));
        }
    }

    // 在最终执行前再次询问 A+，跨盘复制期间切换工程也不能挪走正在编辑的文件夹。
    public async Task<string> MoveAsync(string source, string parent, string name, bool category,
        Func<Task<string?>> activeFolder, CancellationToken ct)
    {
        source = Full(source);
        parent = Full(parent);
        using var db = new LibraryIndex(database);
        CheckSource(db, source, category);
        CheckParent(db, parent);
        if (Contains(source, parent)) throw new IOException(Loc.Get("Library.CannotMoveAFolderIntoItself"));
        string target = Child(parent, name);
        var affected = db.Records.Values.Where(s => Contains(source, s.Folder)).ToArray();
        if (db.Records.Values.Any(s => Contains(target, s.Folder) && !s.Excluded))
            throw new IOException(Loc.Format("Library.AChartEntryAlreadyExistsHere", target));

        CheckOccupancy(source, await activeFolder());
        ct.ThrowIfCancellationRequested();
        bool sameVolume = Comparer.Equals(Path.GetPathRoot(source), Path.GetPathRoot(parent));
        string? stage = null;
        try
        {
            if (!sameVolume)
            {
                stage = Child(parent, ".ao-transfer-" + Guid.NewGuid().ToString("N"));
                var originals = Manifest(source);
                foreach (var file in originals)
                {
                    ct.ThrowIfCancellationRequested();
                    string destination = Path.Combine(stage, file.Key);
                    if (file.Value.Size < 0) Directory.CreateDirectory(destination);
                    else File.Copy(Path.Combine(source, file.Key), destination);
                }
                var now = Manifest(source);
                if (now.Count != originals.Count || originals.Any(pair => !now.TryGetValue(pair.Key, out var stamp) || stamp != pair.Value))
                    throw new IOException(Loc.Get("Library.MoveCanceledBecauseTheSourceFolder"));
                CheckSource(db, source, category);
                CheckOccupancy(source, await activeFolder());
                ct.ThrowIfCancellationRequested();
            }

            Directory.Move(stage ?? source, target); // 同名目标永不合并或覆盖。
            stage = null;
            try
            {
                foreach (var item in affected)
                {
                    string path = ReplaceParent(item.Folder, source, target);
                    db.Records.Remove(item.Folder);
                    db.Records[path] = item with { Folder = path, FileId = Identity(path) };
                }
                db.Commit(db.Root!);
            }
            catch
            {
                if (sameVolume) Directory.Move(target, source);
                throw;
            }
            if (!sameVolume)
            {
                try { Recycle(source); }
                catch (Exception ex)
                {
                    throw new IOException(Loc.Format("Library.CopiedToButTheOriginalCould", target, ex.Message), ex);
                }
            }
            return target;
        }
        finally
        {
            if (stage != null && Directory.Exists(stage) && Comparer.Equals(Path.GetDirectoryName(stage), parent) &&
                Path.GetFileName(stage).StartsWith(".ao-transfer-", StringComparison.Ordinal))
                Directory.Delete(stage, recursive: true);
        }
    }

    public async Task DeleteAsync(string folder, Func<Task<string?>> activeFolder, CancellationToken ct)
    {
        string path = Full(folder);
        using var db = new LibraryIndex(database);
        CheckSource(db, path, false);
        CheckOccupancy(path, await activeFolder());
        ct.ThrowIfCancellationRequested();
        Recycle(path);
        db.Records.Remove(path);
        db.Commit(db.Root!);
    }

    private static void Recycle(string folder) =>
        FileSystem.DeleteDirectory(folder, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);

    private static Dictionary<string, (long Size, DateTime Written)> Manifest(string source)
    {
        var result = new Dictionary<string, (long, DateTime)>(Comparer) { ["."] = (-1, default) };
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new(source));
        while (pending.TryPop(out var dir))
        {
            foreach (var entry in dir.EnumerateFileSystemInfos())
            {
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException(Loc.Format("Library.CannotMoveLinksAcrossDrives", entry.FullName));
                if (entry is DirectoryInfo child) pending.Push(child);
                result.Add(Path.GetRelativePath(source, entry.FullName), (entry is FileInfo file ? file.Length : -1, entry.LastWriteTimeUtc));
            }
        }
        return result;
    }
}
