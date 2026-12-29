using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ao.Core.Preferences;

/// <summary>
/// 小型 JSON 文件的读写：原子写入、损坏文件备份、失败不抛异常。
/// </summary>
/// <typeparam name="T">配置类型，必须有公共无参构造函数。</typeparam>
public static class JsonFile<T> where T : class, new()
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    /// <summary>读取文件；文件不存在或损坏时返回默认值。</summary>
    /// <param name="path">文件路径。</param>
    /// <param name="warning">需要显示给用户的警告；正常时为 <c>null</c>。</param>
    /// <returns>反序列化结果或新的默认实例。</returns>
    public static T Load(string path, out string? warning)
    {
        warning = null;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return new T();

        try
        {
            string json = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(json)) return new T();

            return JsonSerializer.Deserialize<T>(json, Options) ?? new T();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            string backup = path + $".bak.{DateTime.Now:yyyyMMddHHmmss}";
            string backupNote;
            try
            {
                File.Move(path, backup, overwrite: true);
                backupNote = Loc.Format("Settings.OriginalFileBackedUpAs", backup);
            }
            catch
            {
                backupNote = Loc.Get("Settings.CouldNotBackUpTheOriginal");
            }

            warning = Loc.Format("Settings.CouldNotReadSettingsUsingDefaults", ex.Message, backupNote);
            return new T();
        }
    }

    /// <summary>原子写入文件。</summary>
    /// <param name="path">文件路径。</param>
    /// <param name="value">要写入的值。</param>
    /// <returns>成功时为 <c>null</c>，失败时为错误说明。</returns>
    public static string? Save(string path, T value)
    {
        try
        {
            string? directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

            string json = JsonSerializer.Serialize(value, Options);
            string temp = path + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, path, overwrite: true);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return $"{ex.Message}（{path}）";
        }
    }
}
