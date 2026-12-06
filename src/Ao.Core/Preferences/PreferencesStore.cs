namespace Ao.Core.Preferences;

/// <summary>首选项文件的读写。</summary>
public sealed class PreferencesStore
{
    /// <summary>创建存取器。</summary>
    /// <param name="path">首选项文件路径。</param>
    public PreferencesStore(string path)
    {
        Path = path;
    }

    /// <summary>首选项文件路径。</summary>
    public string Path { get; }

    /// <summary>读取并规范化首选项。</summary>
    /// <param name="warning">需要显示给用户的警告；正常时为 <c>null</c>。</param>
    /// <returns>首选项。</returns>
    public AoPreferences Load(out string? warning)
    {
        AoPreferences preferences = JsonFile<AoPreferences>.Load(Path, out warning);
        preferences.Normalize();
        return preferences;
    }

    /// <summary>规范化并保存首选项。</summary>
    /// <param name="preferences">要保存的首选项。</param>
    /// <returns>成功时为 <c>null</c>，失败时为错误说明。</returns>
    public string? Save(AoPreferences preferences)
    {
        preferences.Normalize();
        return JsonFile<AoPreferences>.Save(Path, preferences);
    }
}
