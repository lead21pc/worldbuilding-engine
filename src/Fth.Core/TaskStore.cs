using Microsoft.Data.Sqlite;

namespace Fth.Core;

public sealed class TaskStore : IDisposable
{
    private readonly FileStream? lease;

    private readonly SqliteConnection? connection;

    private readonly Dictionary<string, TaskState> observed = [];

    private readonly Dictionary<string, byte[]> pending = [];

    private string? probeDirectory;

    internal Action<string, string, TaskState>? Checkpoint { get; set; }

    public string DatabasePath { get; }

    public bool ReadOnly { get; private set; }

    public List<Fault> Diagnostics { get; } = [];

    public IReadOnlyList<TaskState> Tasks => observed.Values.Select(Codec.Clone).ToArray();

    public TaskStore(string workspace, string storeDirectory, bool initialize = false)
    {
        var identity = SafePaths.ResolveIdentity(workspace);
        var storeRoot = Path.GetFullPath(storeDirectory);
        var relative = Path.GetRelativePath(SafePaths.ResolveRoot(workspace), storeRoot);
        if (relative == "." || !Path.IsPathRooted(relative) && relative.Split(Path.DirectorySeparatorChar)[0] != "..")
            throw new CoreException(ErrorCode.PATH_INVALID, "store_inside_workspace");
        SafePaths.RejectLinks(storeRoot);
        Directory.CreateDirectory(storeRoot);
        SafePaths.RejectLinks(storeRoot);
        DatabasePath = Path.Combine(Path.GetFullPath(storeDirectory), Codec.ComputeHash(Codec.Utf8.GetBytes(identity)) + ".db");
        foreach (var suffix in new[]{ "", ".lock", "-wal", "-shm", "-journal" })
            SafePaths.RejectLinks(DatabasePath + suffix);
        try
        {
            lease = new FileStream(DatabasePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            ReadOnly = true;
            Diagnostics.Add(new(ErrorCode.READ_ONLY));
        }

        var exists = File.Exists(DatabasePath);
        if (!exists && (!initialize || ReadOnly))
        {
            ReadOnly = true;
            Diagnostics.Add(new(ErrorCode.STORE_MISSING));
            return;
        }

        // Inspect immutably before opening for writes so SQLite cannot recover or modify a corrupt store.
        if (exists)
        {
            try
            {
                if (!ReadOnly && File.Exists(DatabasePath + "-journal"))
                {
                    var journal = File.ReadAllBytes(DatabasePath + "-journal");
                    var magic = new byte[]
                    {
                        0xD9,
                        0xD5,
                        0x05,
                        0xF9,
                        0x20,
                        0xA1,
                        0x63,
                        0xD7
                    };
                    var headerValid = journal.Length >= 512 && (journal.AsSpan(0, 8).SequenceEqual(magic) || journal.AsSpan(0,
                        8).SequenceEqual(new byte[8]));
                    if (!headerValid)
                    {
                        connection = OpenImmutable(DatabasePath);
                        throw new CoreException(ErrorCode.STORE_CORRUPT, "rollback_journal");
                    }

                    // Probe rollback on a copy; touch the original only after the copy passes integrity,
                    // schema version, and hash checks for every observed content blob.
                    probeDirectory = Path.Combine(Path.GetFullPath(storeDirectory), "probe-" + Identifiers.Create());
                    Directory.CreateDirectory(probeDirectory);
                    var copy = Path.Combine(probeDirectory, "store.db");
                    File.Copy(DatabasePath, copy);
                    File.Copy(DatabasePath + "-journal", copy + "-journal");
                    connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = copy, Pooling = false }.ToString());
                    connection.Open();
                }
                else
                    connection = OpenImmutable(DatabasePath);
                var version = ReadScalar("PRAGMA user_version");
                if (version != "1")
                {
                    ReadOnly = true;
                    Diagnostics.Add(new(ErrorCode.SCHEMA_UNKNOWN, version));
                }

                if (ReadScalar("PRAGMA integrity_check") != "ok")
                    throw new CoreException(ErrorCode.STORE_CORRUPT);
                if (File.Exists(DatabasePath + "-wal") || File.Exists(DatabasePath + "-shm") || IsWalFormat(DatabasePath))
                    throw new CoreException(ErrorCode.STORE_CORRUPT, "sidecars");
                LoadObserved();
            }
            catch (Exception exception) when (exception is SqliteException or CoreException or IOException or System.Text.Json.JsonException)
            {
                ReadOnly = true;
                Diagnostics.Add(new(ErrorCode.STORE_CORRUPT));
                TryObserve();
            }

            if (ReadOnly)
                return;
            connection?.Dispose();
            CleanupProbe();
        }

        connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = DatabasePath, Pooling = false }.ToString());
        connection.Open();
        Execute("PRAGMA journal_mode=DELETE; PRAGMA synchronous=FULL; PRAGMA foreign_keys=ON;");
        if (!exists)
            Execute("CREATE TABLE blobs(hash TEXT PRIMARY KEY, bytes BLOB NOT NULL); "
                + ("CREATE TABLE tasks(id TEXT PRIMARY KEY, revision INTEGER NOT NULL, snapshot TEXT NOT "
                    + "NULL REFERENCES blobs(hash)); ")
                        + ("CREATE TABLE journal(seq INTEGER PRIMARY KEY, task TEXT NOT NULL, revision INTEGER "
                            + "NOT NULL, kind TEXT NOT NULL, snapshot TEXT NOT NULL REFERENCES blobs(hash), " + "UNIQUE(task,revision)); ")
                                + ("CREATE TRIGGER journal_no_update BEFORE UPDATE ON journal BEGIN SELECT "
                                    + "RAISE(ABORT,'append_only'); END; ")
                                        + ("CREATE TRIGGER journal_no_delete BEFORE DELETE ON journal BEGIN SELECT "
                                            + "RAISE(ABORT,'append_only'); END; PRAGMA user_version=1;"));
    }

    private static bool IsWalFormat(string path)
    {
        using var stream = File.OpenRead(path);
        stream.Position = 18;
        return stream.ReadByte() == 2;
    }

    private static SqliteConnection OpenImmutable(string path)
    {
        var uri = new Uri(path).AbsoluteUri + "?immutable=1";
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = uri,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString());
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private void TryObserve()
    {
        if (connection is null)
            return;
        try
        {
            LoadObserved();
        }
        catch (Exception exception) when (exception is SqliteException or CoreException or System.Text.Json.JsonException)
        {
        }
    }

    private void LoadObserved()
    {
        using var command = connection!.CreateCommand();
        command.CommandText = "SELECT id,snapshot FROM tasks ORDER BY rowid";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var id = reader.GetString(0);
            try
            {
                var state = Codec.Deserialize<TaskState>(ReadBlob(reader.GetString(1)));
                if (state.Id != id)
                    throw new CoreException(ErrorCode.STORE_CORRUPT);
                observed[id] = state;
                foreach (var contentHash in GetContentHashes(state))
                    ReadBlob(contentHash);
            }
            catch (Exception exception) when (exception is CoreException or System.Text.Json.JsonException)
            {
                ReadOnly = true;
                Diagnostics.Add(new(ErrorCode.BLOB_CORRUPT, id));
                if (observed.TryGetValue(id, out var observedState))
                    observedState.Unknown.Add("content");
                else
                    observed[id] = new TaskState
                    {
                        Id = id,
                        Execution = Execution.INTERRUPTED,
                        Unknown = ["snapshot"]
                    };
            }
        }

        using var all = connection.CreateCommand();
        all.CommandText = "SELECT hash FROM blobs";
        using var hashes = all.ExecuteReader();
        while (hashes.Read())
        {
            var hash = hashes.GetString(0);
            try
            {
                ReadBlob(hash);
            }
            catch (CoreException)
            {
                ReadOnly = true;
                Diagnostics.Add(new(ErrorCode.BLOB_CORRUPT, hash));
            }
        }
    }

    private static IEnumerable<string> GetContentHashes(TaskState state) => state.Messages.Select(message => message.ContentHash)
        .Concat(state.Evidence.Select(evidence => evidence.ContentHash)).Concat(state.Answers.Select(item => item.ContentHash));

    public TaskState Get(string id) => observed.TryGetValue(id,
        out var state) ? Codec.Clone(state) : throw new CoreException(ErrorCode.TASK_UNKNOWN, id);

    public string ReadText(string hash) => Codec.Utf8.GetString(ReadBlob(hash));

    internal string PutText(string text) => Put(Codec.Utf8.GetBytes(text));

    internal string Put(byte[] bytes)
    {
        var hash = Codec.ComputeHash(bytes);
        pending[hash] = bytes.ToArray();
        return hash;
    }

    internal void DiscardPending() => pending.Clear();

    public byte[] ReadBlob(string hash)
    {
        if (pending.TryGetValue(hash, out var staged))
            return staged.ToArray();
        using var command = connection?.CreateCommand() ?? throw new CoreException(ErrorCode.STORE_MISSING);
        command.CommandText = "SELECT bytes FROM blobs WHERE hash=$h";
        command.Parameters.AddWithValue("$h", hash);
        var bytes = command.ExecuteScalar() as byte[];
        if (bytes is null || Codec.ComputeHash(bytes) != hash)
            throw new CoreException(ErrorCode.BLOB_CORRUPT, hash);
        return bytes;
    }

    internal void Save(TaskState state, string kind)
    {
        if (ReadOnly)
            throw new CoreException(ErrorCode.READ_ONLY);
        if (observed.TryGetValue(state.Id, out var old) && state.Revision != old.Revision + 1)
            throw new CoreException(ErrorCode.REVISION_MISMATCH);
        Checkpoint?.Invoke(kind, "before", Codec.Clone(state));
        using var transaction = connection!.BeginTransaction();
        var snapshot = Put(Codec.Serialize(state));
        foreach (var (hash, bytes) in pending)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "INSERT OR IGNORE INTO blobs VALUES($h,$b)";
            command.Parameters.AddWithValue("$h", hash);
            command.Parameters.AddWithValue("$b", bytes);
            command.ExecuteNonQuery();
        }

        using (var snapshotCommand = connection.CreateCommand())
        {
            snapshotCommand.Transaction = transaction;
            snapshotCommand.CommandText = ("INSERT INTO tasks VALUES($id,$r,$s) ON CONFLICT(id) DO UPDATE SET "
                + "revision=$r,snapshot=$s; INSERT INTO journal(task,revision,kind,snapshot) " + "VALUES($id,$r,$k,$s)");
            snapshotCommand.Parameters.AddWithValue("$id", state.Id);
            snapshotCommand.Parameters.AddWithValue("$r", state.Revision);
            snapshotCommand.Parameters.AddWithValue("$s", snapshot);
            snapshotCommand.Parameters.AddWithValue("$k", kind);
            snapshotCommand.ExecuteNonQuery();
        }

        Checkpoint?.Invoke(kind, "during", Codec.Clone(state));
        transaction.Commit();
        Checkpoint?.Invoke(kind, "after", Codec.Clone(state));
        pending.Clear();
        observed[state.Id] = Codec.Clone(state);
    }

    public IReadOnlyList<(long Revision, string Kind, string Hash)> ReadJournal(string taskId)
    {
        using var command = connection!.CreateCommand();
        command.CommandText = "SELECT revision,kind,snapshot FROM journal WHERE task=$t ORDER BY revision";
        command.Parameters.AddWithValue("$t", taskId);
        using var reader = command.ExecuteReader();
        var result = new List<(long, string, string)>();
        while (reader.Read())
            result.Add((reader.GetInt64(0), reader.GetString(1), reader.GetString(2)));
        return result;
    }

    private string ReadScalar(string sql)
    {
        using var command = connection!.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar()?.ToString() ?? "";
    }

    private void Execute(string sql)
    {
        using var command = connection!.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private void CleanupProbe()
    {
        if (probeDirectory is null)
            return;
        Directory.Delete(probeDirectory, true);
        probeDirectory = null;
    }

    public void Dispose()
    {
        connection?.Dispose();
        lease?.Dispose();
        CleanupProbe();
    }
}
