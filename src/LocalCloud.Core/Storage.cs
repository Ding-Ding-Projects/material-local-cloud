using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;

namespace LocalCloud.Core;

/// <summary>
/// One SQLite file per account, region and service. Every mutation runs inside a write transaction,
/// so a stopped process never leaves half a change behind.
/// </summary>
public sealed class ServiceStore : IDisposable
{
    public static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    private readonly string _connection;
    private readonly object _write = new();
    private readonly ThreadLocal<SqliteTransaction?> _current = new();

    public ServiceStore(string file, string schema = "")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        _connection = new SqliteConnectionStringBuilder { DataSource = file, Pooling = true, DefaultTimeout = 30 }.ToString();
        Write(db =>
        {
            db.Run("CREATE TABLE IF NOT EXISTS documents(kind TEXT NOT NULL, id TEXT NOT NULL, body TEXT NOT NULL, PRIMARY KEY(kind,id)) WITHOUT ROWID");
            if (schema.Length > 0) db.Run(schema);
        });
    }

    public sealed class Session(SqliteConnection connection, SqliteTransaction? transaction)
    {
        public SqliteCommand Command(string sql, params (string Name, object? Value)[] values)
        {
            var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            foreach (var (name, value) in values) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            return command;
        }

        public int Run(string sql, params (string Name, object? Value)[] values)
        {
            using var command = Command(sql, values);
            return command.ExecuteNonQuery();
        }

        public T? Scalar<T>(string sql, params (string Name, object? Value)[] values)
        {
            using var command = Command(sql, values);
            var value = command.ExecuteScalar();
            return value is null or DBNull ? default : (T)Convert.ChangeType(value, Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T), System.Globalization.CultureInfo.InvariantCulture);
        }

        public List<T> Query<T>(string sql, Func<SqliteDataReader, T> map, params (string Name, object? Value)[] values)
        {
            using var command = Command(sql, values);
            using var reader = command.ExecuteReader();
            var list = new List<T>();
            while (reader.Read()) list.Add(map(reader));
            return list;
        }

        public T? Get<T>(string kind, string id) where T : class =>
            Scalar<string>("SELECT body FROM documents WHERE kind=$k AND id=$i", ("$k", kind), ("$i", id)) is { } body ? JsonSerializer.Deserialize<T>(body, Json) : null;

        public void Put<T>(string kind, string id, T value) =>
            Run("INSERT INTO documents VALUES($k,$i,$b) ON CONFLICT(kind,id) DO UPDATE SET body=excluded.body", ("$k", kind), ("$i", id), ("$b", JsonSerializer.Serialize(value, Json)));

        public bool Delete(string kind, string id) => Run("DELETE FROM documents WHERE kind=$k AND id=$i", ("$k", kind), ("$i", id)) > 0;

        public List<T> List<T>(string kind, string prefix = "") =>
            Query("SELECT body FROM documents WHERE kind=$k AND id>=$p AND substr(id,1,length($p))=$p ORDER BY id", r => JsonSerializer.Deserialize<T>(r.GetString(0), Json)!, ("$k", kind), ("$p", prefix));
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connection);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=FULL; PRAGMA foreign_keys=ON;";
        command.ExecuteNonQuery();
        return connection;
    }

    public T Read<T>(Func<Session, T> work)
    {
        using var connection = Open();
        return work(new Session(connection, null));
    }

    public T Write<T>(Func<Session, T> work)
    {
        lock (_write)
        {
            if (_current.Value is not null) throw new InvalidOperationException("A write is already running on this thread.");
            using var connection = Open();
            using var transaction = connection.BeginTransaction();
            _current.Value = transaction;
            try
            {
                var result = work(new Session(connection, transaction));
                transaction.Commit();
                return result;
            }
            finally { _current.Value = null; }
        }
    }

    public void Write(Action<Session> work) => Write(s => { work(s); return 0; });

    public void Dispose()
    {
        _current.Dispose();
        using var connection = new SqliteConnection(_connection);
        SqliteConnection.ClearPool(connection);
    }
}

public sealed class StoreProvider(string root) : IDisposable
{
    private readonly ConcurrentDictionary<string, Lazy<ServiceStore>> _stores = new();
    public string Root { get; } = Path.GetFullPath(root);

    public ServiceStore Get(string account, string region, string service, string schema = "")
    {
        static string Safe(string part) => part.Length is > 0 and < 64 && part.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ? part : throw new AwsException("InvalidRequest", "Unsupported account, region or service name.");
        var file = Path.Combine(Root, "state", Safe(account), Safe(region), Safe(service) + ".db");
        return _stores.GetOrAdd(file, f => new Lazy<ServiceStore>(() => new ServiceStore(f, schema))).Value;
    }

    /// <summary>Every account and region that already holds state for a service.</summary>
    public IReadOnlyList<(string Account, string Region)> Locations(string service)
    {
        var state = Path.Combine(Root, "state");
        if (!Directory.Exists(state)) return [];
        return Directory.EnumerateFiles(state, service + ".db", SearchOption.AllDirectories)
            .Select(f => (Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(f)!)!), Path.GetFileName(Path.GetDirectoryName(f)!))).ToList();
    }

    public void Dispose()
    {
        foreach (var s in _stores.Values) if (s.IsValueCreated) s.Value.Dispose();
    }
}

/// <summary>Content-addressed blobs on disk. A blob appears only after it was written and flushed completely.</summary>
public sealed class BlobStore
{
    private readonly string _root;

    /// <summary>
    /// Held while a finished blob is published or re-touched and while the sweeper removes one, so a blob that is being
    /// reused can never be deleted between the check that it exists and the moment it counts as young again.
    /// </summary>
    private readonly object _publish = new();

    public BlobStore(string root)
    {
        _root = Path.Combine(Path.GetFullPath(root), "blobs");
        Directory.CreateDirectory(Path.Combine(_root, "incoming"));
    }

    public sealed record Blob(string Id, long Length, string Md5, byte[] Sha256);

    public async Task<Blob> AddAsync(Stream content, long? limit = null, Action<ReadOnlyMemory<byte>>? observe = null, CancellationToken cancel = default)
    {
        var temp = Path.Combine(_root, "incoming", Guid.NewGuid().ToString("N"));
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        long length = 0;
        try
        {
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, FileOptions.Asynchronous))
            {
                var buffer = new byte[128 * 1024];
                int count;
                while ((count = await content.ReadAsync(buffer, cancel)) > 0)
                {
                    length += count;
                    if (length > limit) throw new AwsException("EntityTooLarge", "The upload exceeds the maximum allowed size.");
                    sha.AppendData(buffer, 0, count);
                    md5.AppendData(buffer, 0, count);
                    observe?.Invoke(buffer.AsMemory(0, count));
                    await file.WriteAsync(buffer.AsMemory(0, count), cancel);
                }
                await file.FlushAsync(cancel);
                file.Flush(true);
            }
            var digest = sha.GetHashAndReset();
            var id = SigV4.Hex(digest);
            var path = PathOf(id);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            lock (_publish)
            {
                if (!File.Exists(path))
                {
                    try { File.Move(temp, path); }
                    catch (IOException) when (File.Exists(path)) { }
                }
                else
                {
                    // A reused blob must not look old to the sweeper.
                    File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
                }
            }
            return new Blob(id, length, SigV4.Hex(md5.GetHashAndReset()), digest);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public FileStream Open(string id) => new(PathOf(id), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 128 * 1024, FileOptions.Asynchronous);

    /// <summary>Removes blobs nothing refers to. The caller supplies every live id.</summary>
    public int Sweep(IReadOnlySet<string> live, DateTime olderThanUtc)
    {
        var removed = 0;
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
        {
            if (Path.GetFileName(Path.GetDirectoryName(file)) == "incoming" || live.Contains(Path.GetFileName(file))) continue;
            lock (_publish)
            {
                // Checked again under the lock: a writer may have reused this blob a moment ago.
                if (!File.Exists(file) || File.GetLastWriteTimeUtc(file) > olderThanUtc) continue;
                File.Delete(file);
                removed++;
            }
        }
        return removed;
    }

    private string PathOf(string id)
    {
        if (id.Length != 64 || !id.All(char.IsAsciiHexDigit)) throw new ArgumentException("Invalid blob id.", nameof(id));
        return Path.Combine(_root, id[..2], id);
    }
}
