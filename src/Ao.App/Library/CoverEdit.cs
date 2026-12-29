using static Ao.App.Library.LibraryPath;

namespace Ao.App.Library;

internal sealed record CoverEdit(byte[] Full, byte[] Thumbnail, byte[]? HighResolution = null);

internal sealed partial class ChartLibrary
{
    internal void SaveCover(string folder, CoverEdit edit, Action? saveMetadata = null)
    {
        folder = Full(folder);
        // SaveSlst 会另开事务，先释放校验工程身份用的连接。
        using (var db = new LibraryIndex(database)) CheckSource(db, folder, category: false);

        var stage = Child(folder, ".ao-cover-" + Guid.NewGuid().ToString("N"));
        var files = new List<(string Pending, string Target, string? Backup)>();
        void Prepare(string name, byte[] contents, bool existingOnly = false)
        {
            string target = Path.Combine(folder, name);
            string pending = Path.Combine(stage, name);
            string? backup = null;
            try
            {
                if ((File.GetAttributes(target) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                    throw new IOException(Loc.Format("Library.CannotReplaceAFolderOrLink", target));
                backup = pending + ".old";
            }
            catch (FileNotFoundException) { if (existingOnly) return; }
            if (contents.Length == 0) throw new InvalidDataException(Loc.Format("Library.EmptyCoverFile", name));
            File.WriteAllBytes(pending, contents);
            files.Add((pending, target, backup));
        }

        Directory.CreateDirectory(stage);
        int applied = 0;
        bool keepBackup = false;
        try
        {
            Prepare("base.jpg", edit.Full);
            Prepare("base_256.jpg", edit.Thumbnail);
            if (edit.HighResolution is { } hd)
            {
                Prepare("1080_base.jpg", hd, existingOnly: true);
                Prepare("1080_base_256.jpg", edit.Thumbnail, existingOnly: true);
            }

            foreach (var file in files)
            {
                if (file.Backup != null) File.Replace(file.Pending, file.Target, file.Backup);
                else File.Move(file.Pending, file.Target);
                applied++;
            }
            saveMetadata?.Invoke();
        }
        catch (Exception error)
        {
            var failures = new List<Exception>();
            for (int i = files.Count - 1; i >= 0; i--)
            {
                var file = files[i];
                // File.Replace 也可能在移走原文件后报错。
                if (i >= applied && !File.Exists(file.Backup)) continue;
                try
                {
                    if (file.Backup != null) File.Move(file.Backup, file.Target, overwrite: true);
                    else File.Delete(file.Target);
                }
                catch (Exception ex) { failures.Add(ex); }
            }
            if (failures.Count == 0) throw;
            keepBackup = true;
            failures.Add(error);
            throw new IOException(Loc.Format("Library.CouldNotFullyRestoreTheOriginal", stage), new AggregateException(failures));
        }
        finally
        {
            // 清理失败不能改变已完成的曲绘与配置提交结果。
            if (!keepBackup)
            {
                try { Directory.Delete(stage, recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    System.Diagnostics.Trace.TraceWarning(Loc.Format("Library.CouldNotCleanUpTheTemporary", stage, ex.Message));
                }
            }
        }
    }
}
