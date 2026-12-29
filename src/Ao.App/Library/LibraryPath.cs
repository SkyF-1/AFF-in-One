using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Ao.App.Library;

internal static class LibraryPath
{
    public static readonly StringComparer Comparer = StringComparer.OrdinalIgnoreCase;
    public static string Full(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    public static bool Contains(string parent, string path) =>
        Comparer.Equals(parent, path) || path.StartsWith(Path.EndsInDirectorySeparator(parent)
            ? parent : parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    public static string ReplaceParent(string path, string source, string target) =>
        Comparer.Equals(path, source) ? target : Path.Combine(target, Path.GetRelativePath(source, path));

    // 对目录使用卷编号、文件编号及创建时间。仅在原路径消失时据此识别资源管理器中的改名。
    public static string? Identity(string folder)
    {
        if (!OperatingSystem.IsWindows()) return null;
        using var handle = CreateFileW(folder, 0, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero,
            FileMode.Open, 0x02000000 /* FILE_FLAG_BACKUP_SEMANTICS */, IntPtr.Zero);
        if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info) ||
            (info.IndexLow == 0 && info.IndexHigh == 0)) return null;
        return $"{info.Volume:X8}:{info.IndexHigh:X8}{info.IndexLow:X8}:{info.CreatedHigh:X8}{info.CreatedLow:X8}";
    }

    public static void CheckPlainDirectory(string folder)
    {
        for (DirectoryInfo? dir = new(folder); dir != null; dir = dir.Parent)
        {
            if (!dir.Exists) throw new DirectoryNotFoundException(Loc.Format("Library.FolderUnavailable", dir.FullName));
            if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException(Loc.Format("Library.CannotMoveFoldersThroughLinks", dir.FullName));
        }
    }

    public static void ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name != name.Trim() || name.EndsWith('.') ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            System.Text.RegularExpressions.Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            throw new IOException(Loc.Get("Library.EnterAValidFolderName"));
    }

    public static string Child(string parent, string name, bool allowExisting = false)
    {
        parent = Full(parent);
        ValidateName(name);
        string path = Full(Path.Combine(parent, name));
        if (!Comparer.Equals(Path.GetDirectoryName(path), parent)) throw new IOException(Loc.Get("Library.InvalidFolderName"));
        if (!allowExisting && (Directory.Exists(path) || File.Exists(path))) throw new IOException(Loc.Format("Library.DestinationExistsNothingWasOverwritten", path));
        return path;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DirectoryInfoNative
    {
        public uint Flags, CreatedLow, CreatedHigh, AccessedLow, AccessedHigh, ModifiedLow, ModifiedHigh;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string name, int access, FileShare share,
        IntPtr security, FileMode mode, int flags, IntPtr template);

    [DllImport("kernel32.dll")]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out DirectoryInfoNative info);
}
