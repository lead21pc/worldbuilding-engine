using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Fth.Core;

namespace Fth.Core.Tests;

internal static class DurabilityTests
{
    internal static void Register(Action<string, string, Action> add)
    {
        foreach (var kind in new[]{ "request", "request_update", "transition", "delivery", "submit", "recovery" })
            foreach (var phase in new[]{ "before", "during", "after" })
                add("crash", "recovery_preserves_committed_state_" + kind + "_" + phase, () => VerifyCrashRecovery(kind, phase));
        add("store", "second_process_observes_read_only_store", () =>
        {
            var home = Path.Combine(Fixture.TemporaryDirectory, "lock-" + Guid.NewGuid().ToString("N"));
            using var holder = Workers.Start("hold", home);
            try
            {
                Workers.WaitUntilReady(holder);
                using var probe = Workers.Start("probe", home);
                Workers.WaitForCompletion(probe);
            }
            finally
            {
                if (!holder.HasExited)
                {
                    holder.Kill();
                    holder.WaitForExit();
                }
            }

            using var reopened = Workers.Start("open", home);
            Workers.WaitForCompletion(reopened);
            var states = Codec.Deserialize<List<TaskState>>(File.ReadAllBytes(Path.Combine(home, "recovered.json")));
            Assert.AreEqual(Execution.INTERRUPTED, states[0].Execution);
        });
        add("store", "snapshot_journal_and_blobs_commit_atomically", () =>
        {
            using var fixture = new Fixture();
            fixture.RequestControl("INSTITUTIONS");
            fixture.DeclareGap();
            var journal = fixture.Store.ReadJournal(fixture.Id);
            Assert.AreEqual((int)fixture.State.Revision, journal.Count);
            foreach (var row in journal)
                Assert.AreEqual(row.Revision, Codec.Deserialize<TaskState>(fixture.Store.ReadBlob(row.Hash)).Revision);
            using var connection = new SqliteConnection("Data Source=" + fixture.Store.DatabasePath + ";Pooling=False");
            connection.Open();
            foreach (var sql in new[]{ "DELETE FROM journal", "UPDATE journal SET kind='x'" })
            {
                using var command = connection.CreateCommand();
                command.CommandText = sql;
                try
                {
                    command.ExecuteNonQuery();
                    throw new Exception("Journal must be append-only.");
                }
                catch (SqliteException exception)
                {
                    Assert.AreEqual(19, exception.SqliteErrorCode);
                }
            }

            Assert.AreEqual(journal.Count, fixture.Store.ReadJournal(fixture.Id).Count);
        });
        foreach (var kind in new[]{ "truncated", "blob", "schema", "lostwal", "sidecars", "snapshot", "journal" })
            add("store", "corrupt_store_is_read_only_" + kind, () => VerifyCorruptStore(kind));
        add("store", "missing_store_requires_explicit_creation", () =>
        {
            var home = Path.Combine(Fixture.TemporaryDirectory, "missing-" + Guid.NewGuid().ToString("N"));
            Fixture.SeedCorpus(home);
            using (var missing = new TaskStore(Path.Combine(home, "corpus"), Path.Combine(home, "stores")))
            {
                Assert.IsTrue(missing.ReadOnly);
                Assert.IsTrue(missing.Diagnostics.Any(delivery => delivery.Code == ErrorCode.STORE_MISSING));
                Assert.IsTrue(!File.Exists(missing.DatabasePath));
            }

            using var created = new TaskStore(Path.Combine(home, "corpus"), Path.Combine(home, "stores"), true);
            Assert.IsTrue(!created.ReadOnly);
        });
        add("store", "store_cannot_be_created_inside_corpus", () =>
        {
            using var fixture = new Fixture();
            Assert.ThrowCoreError(() => new TaskStore(fixture.Root, fixture.Root, true), ErrorCode.PATH_INVALID);
            var child = Path.Combine(fixture.Root, "store");
            Assert.ThrowCoreError(() => new TaskStore(fixture.Root, child, true), ErrorCode.PATH_INVALID);
            Assert.IsTrue(!Directory.Exists(child));
            Assert.IsTrue(!fixture.Store.ReadOnly);
        });
        add("store", "blob_read_verifies_hash", () =>
        {
            using var fixture = new Fixture();
            var hash = fixture.State.Messages[0].ContentHash;
            Assert.IsTrue(fixture.Store.ReadText(hash).StartsWith("Không"));
            ExecuteSql(fixture.Store.DatabasePath, "UPDATE blobs SET bytes=X'00' WHERE hash='" + hash + "'");
            Assert.ThrowCoreError(() => fixture.Store.ReadText(hash), ErrorCode.BLOB_CORRUPT);
        });
        add("core", "core_has_no_windows_ui_reference", () =>
        {
            var assembly = typeof(TaskHost).Assembly;
            Assert.IsTrue(assembly.GetReferencedAssemblies().All(expected => !expected.Name!.Contains("Avalonia")
                && !expected.Name.Contains("Windows") && !expected.Name.Contains("PresentationFramework")));
            var framework = assembly.GetCustomAttributes(typeof(System.Runtime.Versioning.TargetFrameworkAttribute),
                false).Cast<System.Runtime.Versioning.TargetFrameworkAttribute>().Single();
            Assert.AreEqual(".NETCoreApp,Version=v10.0", framework.FrameworkName);
        });
        add("paths", "invalid_paths_are_rejected_and_valid_paths_resolve", () =>
        {
            using var fixture = new Fixture();
            foreach (var path in new[]
            {
                "../x.md",
                "a/../x.md",
                "a//x.md",
                "/x.md",
                "C:/x.md",
                "a:x.md",
                "a/./x.md",
                "a/x.md.",
                "a/x.md ",
                "a/.GIT/x.md",
                "SOURCE_ARCHIVE/x.md",
                "a\0b.md",
                "x.exe",
                @"\\server\x.md"
            })
                Assert.ThrowCoreError(() => SafePaths.ResolveSourcePath(fixture.Root, path), ErrorCode.PATH_INVALID);
            Assert.AreEqual(Path.Combine(fixture.Root, "one.md"), SafePaths.ResolveSourcePath(fixture.Root, "one.md"));
            Assert.AreEqual(Path.Combine(fixture.Root, "a", "x.md"), SafePaths.ResolveSourcePath(fixture.Root, "a/x.md"));
        });
        add("paths", "symbolic_link_is_rejected", () =>
        {
            using var fixture = new Fixture();
            var target = Path.Combine(fixture.Home, "outside.md");
            File.WriteAllText(target, "Ngoài corpus.");
            try
            {
                File.CreateSymbolicLink(Path.Combine(fixture.Root, "link.md"), target);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                throw new Skip("Cannot create symbolic link: " + exception.Message);
            }

            Assert.ThrowCoreError(() => SafePaths.ResolveSourcePath(fixture.Root, "link.md"), ErrorCode.PATH_LINK);
            fixture.WriteSource(Corpus.Index, File.ReadAllText(Path.Combine(fixture.Root, Corpus.Index)).Replace("`one.md`", "`link.md`"));
            Assert.RejectWithoutMutation(fixture, () => fixture.Transition(new
            {
                op = "need_source",
                source_id = "AFM-001",
                question = "cần"
            }), ErrorCode.PATH_LINK);
            Assert.IsTrue(File.Exists(SafePaths.ResolveSourcePath(fixture.Root, "one.md")));
        });
        add("paths", "junction_is_rejected", () =>
        {
            if (!OperatingSystem.IsWindows())
                throw new Skip("Junctions require Windows; Linux has a symbolic-link test.");
            using var fixture = new Fixture();
            var target = Path.Combine(fixture.Home, "outside");
            Directory.CreateDirectory(target);
            File.WriteAllText(Path.Combine(target, "x.md"), "Ngoài.");
            var info = new ProcessStartInfo("cmd.exe")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            info.ArgumentList.Add("/c");
            info.ArgumentList.Add("mklink");
            info.ArgumentList.Add("/J");
            info.ArgumentList.Add(Path.Combine(fixture.Root, "junction"));
            info.ArgumentList.Add(target);
            using var process = Process.Start(info)!;
            if (!process.WaitForExit(5000) || process.ExitCode != 0)
                throw new Skip("Cannot create junction: " + process.StandardError.ReadToEnd());
            Assert.ThrowCoreError(() => SafePaths.ResolveSourcePath(fixture.Root, "junction/x.md"), ErrorCode.PATH_LINK);
            fixture.WriteSource(Corpus.Index, File.ReadAllText(Path.Combine(fixture.Root, Corpus.Index)).Replace("`one.md`",
                "`junction/x.md`"));
            Assert.RejectWithoutMutation(fixture, () => fixture.Transition(new
            {
                op = "need_source",
                source_id = "AFM-001",
                question = "cần"
            }), ErrorCode.PATH_LINK);
            Assert.IsTrue(File.Exists(SafePaths.ResolveSourcePath(fixture.Root, "one.md")));
        });
        add("linux", "case_distinct_paths_have_independent_locks", () =>
        {
            if (!OperatingSystem.IsLinux())
                throw new Skip("The current machine runs Windows; Linux/WSL is not verified.");
            var home = Path.Combine(Fixture.TemporaryDirectory, "linux-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(home);
            var expected = Path.Combine(home, "Case");
            var block = Path.Combine(home, "case");
            Directory.CreateDirectory(expected);
            Directory.CreateDirectory(block);
            Assert.IsTrue(SafePaths.ResolveIdentity(expected) != SafePaths.ResolveIdentity(block));
            using var one = new TaskStore(expected, Path.Combine(home, "stores"), true);
            using var two = new TaskStore(block, Path.Combine(home, "stores"), true);
            Assert.IsTrue(!one.ReadOnly && !two.ReadOnly && one.DatabasePath != two.DatabasePath);
        });
        add("paths", "equivalent_paths_share_identity", () =>
        {
            using var fixture = new Fixture();
            Assert.AreEqual(SafePaths.ResolveIdentity(fixture.Root), SafePaths.ResolveIdentity(Path.Combine(fixture.Root, ".")));
            if (OperatingSystem.IsWindows())
            {
                using var second = new TaskStore(fixture.Root.ToUpperInvariant(), fixture.Stores);
                Assert.IsTrue(second.ReadOnly);
                Assert.AreEqual(fixture.Store.DatabasePath, second.DatabasePath);
            }
        });
    }

    private static void VerifyCrashRecovery(string kind, string phase)
    {
        var home = Path.Combine(Fixture.TemporaryDirectory, "crash-" + kind + "-" + phase + "-" + Guid.NewGuid().ToString("N"));
        using (var child = Workers.Start("crash", home, kind, phase))
        {
            try
            {
                Workers.WaitUntilReady(child);
            }
            finally
            {
                if (!child.HasExited)
                {
                    child.Kill();
                    child.WaitForExit();
                }
            }
        }

        using (var reader = Workers.Start("open", home))
            Workers.WaitForCompletion(reader);
        var expected = Codec.Deserialize<List<TaskState>>(File.ReadAllBytes(Path.Combine(home,
            phase == "after" ? "intended.json" : "baseline.json")));
        var raw = Codec.Deserialize<List<TaskState>>(File.ReadAllBytes(Path.Combine(home, "raw.json")));
        Assert.AreEqual(Codec.ComputeHash(Codec.Serialize(expected)), Codec.ComputeHash(Codec.Serialize(raw)));
        var recovered = Codec.Deserialize<List<TaskState>>(File.ReadAllBytes(Path.Combine(home, "recovered.json")));
        Assert.AreEqual(expected.Count, recovered.Count);
        for (var index = 0; index < expected.Count; index++)
        {
            var oldToken = expected[index].Token;
            Assert.IsTrue(oldToken != recovered[index].Token);
            expected[index].Revision++;
            expected[index].Epoch++;
            expected[index].Token = recovered[index].Token;
            expected[index].NoProgress = 0;
            expected[index].Grants.Clear();
            if (expected[index].Execution == Execution.RUNNING)
            {
                expected[index].Execution = Execution.INTERRUPTED;
                expected[index].PauseReason = "restart";
            }

            Assert.AreEqual(Codec.ComputeHash(Codec.Serialize(expected[index])), Codec.ComputeHash(Codec.Serialize(recovered[index])));
        }
    }

    private static void ExecuteSql(string db, string sql)
    {
        using var connection = new SqliteConnection("Data Source=" + db + ";Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static Dictionary<string, string> ReadFileHashes(string db) => new[]{ db, db + "-wal", db + "-shm", db + "-journal" }.Where(File.Exists).ToDictionary(item => item, item => Codec.ComputeHash(File.ReadAllBytes(item)));

    private static void VerifyCorruptStore(string kind)
    {
        var fixture = new Fixture();
        fixture.DeclareGap();
        var path = fixture.Store.DatabasePath;
        var id = fixture.Id;
        fixture.Dispose();
        switch (kind)
        {
            case "truncated":
                var bytes = File.ReadAllBytes(path);
                File.WriteAllBytes(path, bytes[..(bytes.Length / 2)]);
                break;
            case "blob":
                ExecuteSql(path,
                    ("UPDATE blobs SET bytes=X'00' WHERE hash=(SELECT hash FROM blobs WHERE hash NOT IN "
                        + "(SELECT snapshot FROM tasks) LIMIT 1)"));
                break;
            case "snapshot":
                ExecuteSql(path, "UPDATE blobs SET bytes=X'FF' WHERE hash=(SELECT snapshot FROM tasks LIMIT 1)");
                break;
            case "schema":
                ExecuteSql(path, "PRAGMA user_version=99");
                break;
            case "sidecars":
                File.WriteAllBytes(path + "-wal", [1, 2, 3]);
                File.WriteAllBytes(path + "-shm", [9, 8, 7]);
                break;
            case "journal":
                File.WriteAllBytes(path + "-journal", [1, 2, 3]);
                break;
            case "lostwal":
                using (var connection = new SqliteConnection("Data Source=" + path + ";Pooling=False"))
                {
                    connection.Open();
                    using var command = connection.CreateCommand();
                    command.CommandText = ("PRAGMA journal_mode=WAL; PRAGMA wal_checkpoint(TRUNCATE); CREATE TABLE extra(x); "
                        + "INSERT INTO extra VALUES(1);");
                    command.ExecuteNonQuery();
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var memory = new MemoryStream();
                    stream.CopyTo(memory);
                    var mainOnly = memory.ToArray();
                    stream.Dispose();
                    connection.Close();
                    File.WriteAllBytes(path, mainOnly);
                }

                break;
        }

        var before = ReadFileHashes(path);
        using (var damaged = new TaskStore(fixture.Root, fixture.Stores))
        {
            Assert.IsTrue(damaged.ReadOnly);
            Assert.IsTrue(damaged.Diagnostics.Count > 0);
            if (kind == "schema")
                Assert.IsTrue(damaged.Diagnostics.Any(delivery => delivery.Code == ErrorCode.SCHEMA_UNKNOWN));
            var host = new TaskHost(damaged, fixture.Root, Fixture.CreateCatalog());
            Assert.AreEqual(ErrorCode.READ_ONLY, host.Pause(id, "x").Errors[0].Code);
            if (kind == "schema")
                Assert.AreEqual(1, damaged.Get(id).Requirements.Count);
        }

        var after = ReadFileHashes(path);
        Assert.AreEqual(before.Count, after.Count);
        foreach (var (premise, hash) in before)
            Assert.AreEqual(hash, after[premise]);
        using var good = new Fixture();
        Assert.IsTrue(!good.Store.ReadOnly);
        good.DeclareGap();
        Assert.AreEqual(1, good.State.Requirements.Count);
    }
}
