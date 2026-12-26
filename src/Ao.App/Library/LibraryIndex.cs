using Microsoft.Data.Sqlite;

namespace Ao.App.Library;

internal sealed record LibraryRecord(string Folder, string Title, string Artist = "", bool Favorite = false,
    bool Excluded = false, string? FileId = null, string? Original = null, string? Slst = null, string Mapping = "01234");

/// <summary>每次操作短暂持有连接。目录、收藏、排除记录统一提交，不向作品目录写入 AO 私有文件。</summary>
internal sealed class LibraryIndex : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly SqliteTransaction _transaction;
    private readonly Dictionary<string, LibraryRecord> _original;
    public readonly Dictionary<string, LibraryRecord> Records;
    public string? Root { get; }

    static LibraryIndex() => SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_winsqlite3());

    public LibraryIndex(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        _connection = new(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false, DefaultTimeout = 4 }.ToString());
        try
        {
            _connection.Open();
            _transaction = _connection.BeginTransaction();
            using var cmd = _connection.CreateCommand();
            cmd.Transaction = _transaction;
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS settings (id INTEGER PRIMARY KEY, root TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS songs (
                    folder TEXT PRIMARY KEY, title TEXT NOT NULL, artist TEXT NOT NULL,
                    favorite INTEGER NOT NULL, excluded INTEGER NOT NULL, fileId TEXT,
                    original TEXT, slst TEXT, mapping TEXT NOT NULL);
                SELECT root FROM settings WHERE id=1;
                """;
            Root = cmd.ExecuteScalar() as string;
            cmd.CommandText = "SELECT folder, title, artist, favorite, excluded, fileId, original, slst, mapping FROM songs";
            using var reader = cmd.ExecuteReader();
            _original = new(LibraryPath.Comparer);
            while (reader.Read())
            {
                string path = reader.GetString(0);
                _original[path] = new(path, reader.GetString(1), reader.GetString(2), reader.GetBoolean(3),
                    reader.GetBoolean(4), reader.IsDBNull(5) ? null : reader.GetString(5),
                    reader.IsDBNull(6) ? null : reader.GetString(6), reader.IsDBNull(7) ? null : reader.GetString(7),
                    reader.GetString(8));
            }
            Records = new(_original, LibraryPath.Comparer);
        }
        catch
        {
            _connection.Dispose();
            throw;
        }
    }

    public void Commit(string root)
    {
        using var cmd = _connection.CreateCommand();
        cmd.Transaction = _transaction;
        if (Root != root)
        {
            cmd.CommandText = "INSERT OR REPLACE INTO settings (id,root) VALUES (1,$root)";
            cmd.Parameters.AddWithValue("$root", root);
            cmd.ExecuteNonQuery();
        }

        cmd.CommandText = "DELETE FROM songs WHERE folder=$old";
        foreach (var record in _original.Values)
        {
            if (Records.TryGetValue(record.Folder, out var current) && current.Folder == record.Folder) continue;
            cmd.Parameters.Clear();
            cmd.Parameters.AddWithValue("$old", record.Folder);
            cmd.ExecuteNonQuery();
        }

        cmd.CommandText = """
            INSERT OR REPLACE INTO songs (folder,title,artist,favorite,excluded,fileId,original,slst,mapping)
            VALUES ($path,$title,$artist,$favorite,$excluded,$fileId,$original,$slst,$mapping)
            """;
        foreach (var entry in Records.Values)
        {
            if (_original.GetValueOrDefault(entry.Folder) == entry) continue;
            cmd.Parameters.Clear();
            cmd.Parameters.AddWithValue("$path", entry.Folder);
            cmd.Parameters.AddWithValue("$title", entry.Title);
            cmd.Parameters.AddWithValue("$artist", entry.Artist);
            cmd.Parameters.AddWithValue("$favorite", entry.Favorite);
            cmd.Parameters.AddWithValue("$excluded", entry.Excluded);
            cmd.Parameters.AddWithValue("$fileId", (object?)entry.FileId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$original", (object?)entry.Original ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$slst", (object?)entry.Slst ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$mapping", entry.Mapping);
            cmd.ExecuteNonQuery();
        }
        _transaction.Commit();
    }

    public void Dispose()
    {
        _transaction.Dispose();
        _connection.Dispose();
    }
}
