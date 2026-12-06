using System.Collections.ObjectModel;

namespace Ao.App.ViewModels;

/// <summary>“最近所用谱面”中的一个文件夹及其下的谱面。</summary>
public sealed class RecentFolderMenuItemViewModel
{
    /// <summary>创建文件夹菜单项。</summary>
    /// <param name="folderPath">文件夹完整路径。</param>
    /// <param name="openAff">打开 aff 文件的回调。</param>
    public RecentFolderMenuItemViewModel(string folderPath, Action<string> openAff)
    {
        FullPath = folderPath;
        Charts = new ObservableCollection<RecentChartMenuItemViewModel>();

        foreach (string affPath in EnumerateCharts(folderPath))
        {
            Charts.Add(new RecentChartMenuItemViewModel(affPath, openAff));
        }
    }

    /// <summary>文件夹完整路径。</summary>
    public string FullPath { get; }

    /// <summary>菜单中显示的文件夹名；根目录等没有名称时回退为完整路径。</summary>
    public string DisplayName
    {
        get
        {
            string name = new DirectoryInfo(FullPath).Name;
            return string.IsNullOrEmpty(name) ? FullPath : name;
        }
    }

    /// <summary>文件夹下的谱面文件。</summary>
    public ObservableCollection<RecentChartMenuItemViewModel> Charts { get; }

    /// <summary>是否有可打开的谱面。</summary>
    public bool HasCharts => Charts.Count > 0;

    /// <summary>
    /// 只列出 A+ 能打开的文件：<c>0.aff</c>–<c>4.aff</c>。
    /// A+ 按“文件夹 + 难度编号”定位文件，其他名字无法通过协议打开。
    /// </summary>
    private static IEnumerable<string> EnumerateCharts(string folderPath)
    {
        if (!Directory.Exists(folderPath)) yield break;

        var files = new List<(int Difficulty, string Path)>();
        IEnumerable<string> candidates;
        try
        {
            candidates = Directory.EnumerateFiles(folderPath, "*.aff", SearchOption.TopDirectoryOnly);
        }
        catch
        {
            yield break;
        }

        foreach (string file in candidates)
        {
            string name = Path.GetFileName(file);
            string stem = Path.GetFileNameWithoutExtension(name);
            if (!int.TryParse(stem, out int difficulty)) continue;
            if (difficulty < 0 || difficulty > 4) continue;
            if (!string.Equals(name, difficulty + ".aff", StringComparison.OrdinalIgnoreCase)) continue;
            files.Add((difficulty, file));
        }

        foreach ((int _, string path) in files.OrderBy(item => item.Difficulty))
        {
            yield return path;
        }
    }
}

/// <summary>“最近所用谱面”中的一个 aff 文件。</summary>
public sealed class RecentChartMenuItemViewModel
{
    /// <summary>创建菜单项。</summary>
    /// <param name="fullPath">aff 文件完整路径。</param>
    /// <param name="openAff">打开 aff 文件的回调。</param>
    public RecentChartMenuItemViewModel(string fullPath, Action<string> openAff)
    {
        FullPath = fullPath;
        OpenCommand = new RelayCommand(() => openAff(fullPath));
    }

    /// <summary>菜单中显示的文件名。</summary>
    public string FileName => Path.GetFileName(FullPath);

    /// <summary>aff 文件完整路径。</summary>
    public string FullPath { get; }

    /// <summary>打开该谱面。</summary>
    public RelayCommand OpenCommand { get; }
}
