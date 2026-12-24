using System.Diagnostics;
using Fth.Core;

namespace Fth.Core.Tests;

internal static class Workers
{
    internal static Process Start(params string[] args)
    {
        var info = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        info.ArgumentList.Add(typeof(Workers).Assembly.Location);
        info.ArgumentList.Add("--worker");
        foreach (var expected in args)
            info.ArgumentList.Add(expected);
        return Process.Start(info) ?? throw new Exception("Cannot start the test worker.");
    }

    internal static void WaitUntilReady(Process process)
    {
        var line = process.StandardOutput.ReadLineAsync();
        if (!line.Wait(TimeSpan.FromSeconds(12)) || line.Result != "READY")
        {
            if (!process.HasExited)
                process.Kill();
            throw new Exception("Test worker did not reach the checkpoint: " + process.StandardError.ReadToEnd());
        }
    }

    internal static void WaitForCompletion(Process process)
    {
        if (!process.WaitForExit(12000))
        {
            process.Kill();
            throw new Exception("Test worker exceeded its time limit.");
        }

        Assert.AreEqual(0, process.ExitCode);
    }

    internal static int Run(string[] args)
    {
        try
        {
            var mode = args[0];
            var home = args[1];
            var root = Path.Combine(home, "corpus");
            var stores = Path.Combine(home, "stores");
            if (mode == "model-hang")
            {
                using var store = new TaskStore(root, stores);
                var host = new TaskHost(store, root, Fixture.CreateCatalog());
                Assert.Succeed(host.Resume(args[2]));
                new TurnRunner(host, () => FakeClaude.CreateSession("hang", home)).RunAsync(args[2]).GetAwaiter().GetResult();
                return 1;
            }

            if (mode == "open")
            {
                using var store = new TaskStore(root, stores);
                if (store.ReadOnly)
                    throw new Exception("Store reopened read-only after a crash: " + string.Join(',',
                        store.Diagnostics.Select(element => element.Code)));
                var intendedPath = Path.Combine(home, "intended.json");
                var candidates = File.Exists(intendedPath) ? Codec.Deserialize<List<TaskState>>(File.ReadAllBytes(intendedPath)) : [];
                foreach (var candidate in store.Tasks.Concat(candidates).DistinctBy(currentState => currentState.Id))
                {
                    var actual = store.Tasks.FirstOrDefault(currentState => currentState.Id == candidate.Id);
                    var journal = store.ReadJournal(candidate.Id);
                    if (actual is null)
                        Assert.AreEqual(0, journal.Count);
                    else
                    {
                        Assert.AreEqual((int)actual.Revision, journal.Count);
                        Assert.AreEqual(actual.Revision, journal.Last().Revision);
                        Assert.AreEqual(Codec.ComputeHash(Codec.Serialize(actual)), Codec.ComputeHash(store.ReadBlob(journal.Last().Hash)));
                    }
                }

                File.WriteAllBytes(Path.Combine(home, "raw.json"), Codec.Serialize(store.Tasks));
                _ = new TaskHost(store, root, Fixture.CreateCatalog());
                File.WriteAllBytes(Path.Combine(home, "recovered.json"), Codec.Serialize(store.Tasks));
                return 0;
            }

            if (mode == "probe")
            {
                using var store = new TaskStore(root, stores);
                Assert.IsTrue(store.ReadOnly);
                var before = Codec.ComputeHash(Codec.Serialize(store.Tasks));
                var host = new TaskHost(store, root, Fixture.CreateCatalog());
                Assert.AreEqual(before, Codec.ComputeHash(Codec.Serialize(store.Tasks)));
                var id = store.Tasks[0].Id;
                Assert.AreEqual(ErrorCode.READ_ONLY, host.Pause(id, "x").Errors[0].Code);
                return 0;
            }

            Fixture.SeedCorpus(home);
            using var first = new TaskStore(root, stores, true);
            var initialHost = new TaskHost(first, root, Fixture.CreateCatalog());
            if (mode == "hold")
            {
                initialHost.CreateTask("Yêu cầu trước khi giữ khóa.");
                Console.WriteLine("READY");
                Console.Out.Flush();
                Thread.Sleep(Timeout.Infinite);
                return 0;
            }

            var kind = args[2];
            var phase = args[3];
            var taskId = "";
            if (kind != "request")
            {
                taskId = initialHost.CreateTask("Yêu cầu bền.", scope: "s", objective: "o", stopCondition: "d");
                Result Transition(params object[] operations)
                {
                    var state = initialHost.GetState(taskId);
                    return initialHost.Transition(taskId, System.Text.Json.JsonSerializer.Serialize(new
                    {
                        base_revision = state.Revision,
                        context_token = state.Token,
                        ops = operations
                    }));
                }

                Assert.Succeed(Transition(new { op = "need_control", id = "INSTITUTIONS", reason = "Cần." }, new
                {
                    op = "declare_gap",
                    question = "Chọn?",
                    alternatives = new[] { "A", "B" }
                }));
                var state = initialHost.GetState(taskId);
                Assert.Succeed(Transition(new
                {
                    op = "resolve",
                    requirement_id = state.Requirements[0].Id,
                    outcome = "UNKNOWN_PRESERVED",
                    reason = "Giữ mở."
                }, new { op = "propose_assumption", text = "P1", message_id = state.Messages[0].Id, scope = "s" }));
                Assert.Succeed(initialHost.GrantTurn(taskId, Permission.ReadHistory));
            }

            File.WriteAllBytes(Path.Combine(home, "baseline.json"), Codec.Serialize(first.Tasks));
            void Hook(string operation, string point, TaskState candidate)
            {
                if (operation != (kind == "request_update" ? "request" : kind) || point != phase)
                    return;
                File.WriteAllBytes(Path.Combine(home, "intended.json"), Codec.Serialize(new[] { candidate }));
                Console.WriteLine("READY");
                Console.Out.Flush();
                Thread.Sleep(Timeout.Infinite);
            }

            if (kind == "recovery")
            {
                first.Dispose();
                using var reopened = new TaskStore(root, stores);
                reopened.Checkpoint = Hook;
                _ = new TaskHost(reopened, root, Fixture.CreateCatalog());
            }
            else
            {
                first.Checkpoint = Hook;
                var currentState = taskId.Length > 0 ? initialHost.GetState(taskId) : null;
                var json = System.Text.Json.JsonSerializer.Serialize(new
                {
                    base_revision = currentState?.Revision,
                    context_token = currentState?.Token,
                    ops = new[] { kind == "delivery" ? (object)new { op = "need_source",
                        source_id = "AFM-001", question = "Đọc nguồn." } : new { op = "declare_gap", question = "Gap mới?",
                            alternatives = new[] { "X", "Y" } } }
                });
                switch (kind)
                {
                    case "request":
                        initialHost.CreateTask("Yêu cầu lưu trước mọi việc.");
                        break;
                    case "request_update":
                        initialHost.RecordRequest(taskId, "Yêu cầu bổ sung bền.");
                        break;
                    case "transition":
                    case "delivery":
                        Assert.Succeed(initialHost.Transition(taskId, json));
                        break;
                    case "submit":
                        Assert.Succeed(initialHost.Submit(taskId,
                            System.Text.Json.JsonSerializer.Serialize(new
                            {
                                revision = currentState!.Revision,
                                context_token = currentState.Token,
                                answer = "Kết quả đã lưu.",
                                open_requirements = currentState.Requirements.Select(requirement => requirement.Id).ToArray()
                            })));
                        break;
                }
            }

            throw new Exception("Test checkpoint was not invoked.");
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 1;
        }
    }
}
