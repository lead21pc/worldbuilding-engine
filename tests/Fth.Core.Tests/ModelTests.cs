using System.Diagnostics;
using System.Text.Json;

namespace Fth.Core.Tests;

internal static class ModelTests
{
    private sealed class ScriptedSession(Func<JsonElement, object> reply, Action disposed) : IModelSession
    {
        public Task<string> SendAsync(string message, CancellationToken cancellation)
        {
            var context = JsonDocument.Parse(message).RootElement;
            return Task.FromResult(JsonSerializer.Serialize(reply(context)));
        }

        public ValueTask DisposeAsync()
        {
            disposed();
            return ValueTask.CompletedTask;
        }
    }

    // Replies receive the message index within the whole run and the parsed host message.
    private static (int Sessions, int Closed, List<JsonElement> Messages) Run(Fixture fixture, params Func<JsonElement, object>[] script)
    {
        var sessions = 0;
        var closed = 0;
        var messages = new List<JsonElement>();
        var runner = new TurnRunner(fixture.Host, () =>
        {
            sessions++;
            return new ScriptedSession(message =>
            {
                messages.Add(message);
                return script[Math.Min(messages.Count, script.Length) - 1](message);
            }, () => closed++);
        });
        runner.RunAsync(fixture.Id).GetAwaiter().GetResult();
        return (sessions, closed, messages);
    }

    private static JsonElement State(JsonElement message) => message.GetProperty("Context").GetProperty("State");

    private static string Token(JsonElement message) => message.GetProperty("Context").GetProperty("ContextToken").GetString()!;

    private static object Transition(JsonElement message, params object[] ops) => new
    {
        transition = new { base_revision = State(message).GetProperty("Revision").GetInt64(), context_token = Token(message), ops }
    };

    private static object Submit(JsonElement message, string answer = "Xong.") => new
    {
        submit = new
        {
            revision = State(message).GetProperty("Revision").GetInt64(),
            context_token = Token(message),
            answer,
            open_requirements = State(message).GetProperty("Requirements").EnumerateArray()
                .Where(requirement => requirement.GetProperty("Status").GetString() != "CLOSED")
                    .Select(requirement => requirement.GetProperty("Id").GetString()).ToArray()
        }
    };

    private static object ResolveAll(JsonElement message) => Transition(message, State(message).GetProperty("Requirements").EnumerateArray()
        .Where(requirement => requirement.GetProperty("Status").GetString() == "DELIVERED").Select(requirement => (object)new
        {
            op = "resolve",
            requirement_id = requirement.GetProperty("Id").GetString(),
            outcome = "SATISFIED",
            reason = "đủ"
        }).ToArray());

    private static readonly object needSource = new { op = "need_source", source_id = "AFM-001", question = "cần" };

    private static ModelError ThrowModelError(Action action)
    {
        try
        {
            action();
        }
        catch (ModelException exception)
        {
            return exception.Error;
        }

        throw new Exception("Missing model error");
    }

    private static JsonElement Ask(ClaudeCliSession session, string text = "Xin chào", CancellationToken cancellation = default) =>
        JsonDocument.Parse(session.SendAsync(text, cancellation).GetAwaiter().GetResult()).RootElement;

    internal static void Register(Action<string, string, Action> add)
    {
        void Add(string name, Action run) => add("model", name, run);
        Add("turn_delivers_each_source_once_and_stores_answer", () =>
        {
            using var fixture = new Fixture();
            var run = Run(fixture, message => Transition(message, needSource), ResolveAll, message => Submit(message, "Hai nguồn."));
            Assert.AreEqual(Execution.DONE, fixture.State.Execution);
            var answer = fixture.State.Answers.Single();
            Assert.AreEqual("Hai nguồn.", fixture.Store.ReadText(answer.ContentHash));
            Assert.AreEqual(fixture.State.Messages.Single().Id, answer.AfterMessage);
            Assert.AreEqual(1, run.Sessions);
            Assert.AreEqual(1, run.Closed);
            Assert.AreEqual(3, run.Messages.Count);
            var context = run.Messages[1].GetProperty("Context");
            Assert.IsTrue(context.GetProperty("Contents").GetRawText().Contains("Nguồn một."));
            context = run.Messages[2].GetProperty("Context");
            Assert.IsTrue(!context.GetRawText().Contains("Nguồn một."));
            Assert.IsTrue(context.GetProperty("ContentsAlreadyDelivered").GetArrayLength() >= 3);
            Assert.IsTrue(run.Messages[0].GetProperty("Context").GetProperty("ControlCatalog").GetArrayLength() == 3);
        });
        Add("next_turn_receives_previous_sources_in_new_session", () =>
        {
            using var fixture = new Fixture();
            Run(fixture, message => Transition(message, needSource), ResolveAll, message => Submit(message, "Trả lời cũ."));
            fixture.Host.RecordRequest(fixture.Id, "Hỏi tiếp");
            Assert.Succeed(fixture.Host.Resume(fixture.Id));
            var run = Run(fixture, message => Submit(message));
            var context = run.Messages.Single().GetProperty("Context").GetRawText();
            Assert.IsTrue(context.Contains("Nguồn một.") && context.Contains("Trả lời cũ.") && context.Contains("Hỏi tiếp"));
            Assert.AreEqual(2, fixture.State.Answers.Count);
        });
        Add("rejected_reply_returns_errors_and_can_be_corrected", () =>
        {
            using var fixture = new Fixture();
            var run = Run(fixture, _ => new { submit = new { revision = 99, context_token = "x", answer = "a", open_requirements = Array.Empty<string>() } },
                _ => new { }, message => Submit(message));
            Assert.IsTrue(run.Messages[1].GetProperty("HostResult").GetRawText().Contains("REVISION_MISMATCH"));
            Assert.IsTrue(run.Messages[2].GetProperty("HostResult").GetRawText().Contains("JSON_FIELD"));
            Assert.AreEqual(Execution.DONE, fixture.State.Execution);
        });
        Add("repeated_rejections_pause_without_answer", () =>
        {
            using var fixture = new Fixture();
            var run = Run(fixture, _ => new { nonsense = 1 });
            Assert.AreEqual(4, run.Messages.Count);
            Assert.AreEqual(Execution.PAUSED, fixture.State.Execution);
            Assert.AreEqual("replies_rejected:JSON_FIELD", fixture.State.PauseReason);
            Assert.AreEqual(0, fixture.State.Answers.Count);
        });
        Add("step_limit_pauses_with_budget_reason", () =>
        {
            using var fixture = new Fixture();
            var count = 0;
            var run = Run(fixture, message => Transition(message, new { op = "declare_gap", question = "Câu " + count++, alternatives = new[] { "A" } }));
            Assert.AreEqual(24, run.Messages.Count);
            Assert.AreEqual("budget", fixture.State.PauseReason);
        });
        Add("stop_with_open_gap_waits_for_user", () =>
        {
            using var fixture = new Fixture();
            Run(fixture, message => Transition(message, new { op = "declare_gap", question = "Nhánh nào?", alternatives = new[] { "A", "B" } }),
                _ => new { stop = new { reason = "chờ" } });
            Assert.AreEqual(Execution.WAITING_USER, fixture.State.Execution);
        });
        Add("released_source_starts_new_session_without_old_content", () =>
        {
            using var fixture = new Fixture();
            var run = Run(fixture, message => Transition(message, new { op = "need_source", source_id = "91", question = "đối chiếu" }), ResolveAll,
                message => Transition(message, new
                {
                    op = "release",
                    kind = "source",
                    id = fixture.State.Evidence.Single(evidence => evidence.SourceId == "91").Id,
                    reason = "không cần"
                }), message => Submit(message));
            Assert.AreEqual(2, run.Sessions);
            Assert.AreEqual(2, run.Closed);
            Assert.IsTrue(!run.Messages[^1].GetRawText().Contains("Đối chiếu hiện hành."));
        });
        Add("user_canon_confirmation_during_turn_forces_fresh_context", () =>
        {
            using var fixture = new Fixture();
            fixture.Host.RecordRequest(fixture.Id, "Có hai cổng.\nThông tin này là [canon]");
            var premise = fixture.State.Premises.Single();
            var run = Run(fixture, message =>
            {
                Assert.Succeed(fixture.Host.ConfirmCanon(fixture.Id, premise.Id, premise.Text));
                return Submit(message);
            }, message => Submit(message));
            Assert.IsTrue(run.Messages[1].GetProperty("HostResult").GetRawText().Contains("REVISION_MISMATCH"));
            Assert.AreEqual("ACCEPTED", State(run.Messages[1]).GetProperty("Premises")[0].GetProperty("Status").GetString());
        });
        Add("model_failure_pauses_task_and_keeps_request", () =>
        {
            using var fixture = new Fixture();
            var runner = new TurnRunner(fixture.Host, () => throw new ModelException(ModelError.USAGE_LIMIT));
            Assert.AreEqual(ModelError.USAGE_LIMIT, ThrowModelError(() => runner.RunAsync(fixture.Id).GetAwaiter().GetResult()));
            Assert.AreEqual("model:USAGE_LIMIT", fixture.State.PauseReason);
            Assert.AreEqual(1, fixture.State.Messages.Count);
            Assert.Succeed(fixture.Host.Resume(fixture.Id));
        });
        Add("cancelled_call_ends_process_and_pauses_task", () =>
        {
            using var fixture = new Fixture();
            using var cancellation = new CancellationTokenSource();
            var runner = new TurnRunner(fixture.Host, () => FakeClaude.CreateSession("hang", fixture.Home));
            var run = runner.RunAsync(fixture.Id, cancellation.Token);
            var pid = WaitForFakePid(fixture.Home);
            cancellation.Cancel();
            run.GetAwaiter().GetResult();
            Assert.AreEqual("cancelled", fixture.State.PauseReason);
            Assert.IsTrue(HasExited(pid), "The CLI process survived cancellation.");
        });
        Add("killed_application_reopens_interrupted_and_leaves_no_cli", () =>
        {
            using var fixture = new Fixture();
            var id = fixture.Id;
            fixture.Dispose();
            using var worker = Workers.Start("model-hang", fixture.Home, id);
            var pid = WaitForFakePid(fixture.Home);
            worker.Kill();
            worker.WaitForExit();
            Assert.IsTrue(HasExited(pid), "The CLI process survived its parent.");
            using var store = new TaskStore(fixture.Root, fixture.Stores);
            var host = new TaskHost(store, fixture.Root, Fixture.CreateCatalog());
            var state = host.GetState(id);
            Assert.AreEqual(Execution.INTERRUPTED, state.Execution);
            Assert.AreEqual(1, state.Messages.Count);
            Assert.AreEqual(0, state.Answers.Count);
        });
        Add("cli_receives_isolation_arguments_and_filtered_environment", () =>
        {
            using var fixture = new Fixture();
            Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", "synthetic");
            Environment.SetEnvironmentVariable("OPENAI_API_KEY", "synthetic");
            Environment.SetEnvironmentVariable("CLAUDE_CODE_TEST_PARENT", "synthetic");
            var session = FakeClaude.CreateSession("normal", fixture.Home);
            try
            {
                Assert.AreEqual("Lượt 1", Ask(session, "Tiếng Việt ổn").GetProperty("stop").GetProperty("reason").GetString());
                Assert.AreEqual("Lượt 2", Ask(session, "Tiếng Việt ổn").GetProperty("stop").GetProperty("reason").GetString());
            }
            finally
            {
                session.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }

            var record = JsonDocument.Parse(FakeClaude.ReadRecord(fixture.Home)).RootElement;
            Assert.AreEqual("Tiếng Việt ổn", record.GetProperty("text").GetString());
            Assert.AreEqual(0, record.GetProperty("files").GetInt32());
            var variables = record.GetProperty("variables").EnumerateArray().Select(value => value.GetString()!).ToArray();
            Assert.IsTrue(!variables.Any(name => name.Contains("API_KEY") || name == "CLAUDE_CODE_TEST_PARENT" || name == "FTH_TEST_TEMP"));
            Assert.IsTrue(variables.Contains("DISABLE_COMPACT"));
            var arguments = record.GetProperty("arguments").EnumerateArray().Select(value => value.GetString()!).ToList();
            foreach (var (name, value) in new[] { ("--tools", ""), ("--setting-sources", ""), ("--model", "model-a") })
                Assert.AreEqual(value, arguments[arguments.IndexOf(name) + 1]);
            foreach (var name in new[] { "--strict-mcp-config", "--no-session-persistence", "--disable-slash-commands" })
                Assert.IsTrue(arguments.Contains(name), name);
        });
        foreach (var (mode, error) in new[] { ("extra-tool", ModelError.NOT_ISOLATED), ("other-model", ModelError.FAILED),
            ("compacted", ModelError.CONTEXT_COMPACTED), ("too-long", ModelError.CONTEXT_FULL), ("limit", ModelError.USAGE_LIMIT), ("logged-out", ModelError.LOGIN_REQUIRED),
                ("hang", ModelError.TIMEOUT) })
            Add("cli_rejects_" + mode, () =>
            {
                using var fixture = new Fixture();
                var session = FakeClaude.CreateSession(mode, fixture.Home, mode == "hang" ? TimeSpan.FromSeconds(2) : null);
                try
                {
                    Assert.AreEqual(error, ThrowModelError(() => Ask(session)));
                }
                finally
                {
                    session.DisposeAsync().AsTask().GetAwaiter().GetResult();
                }
            });
        Add("prose_reply_is_rejected_by_turn_not_by_cli", () =>
        {
            using var fixture = new Fixture();
            new TurnRunner(fixture.Host, () => FakeClaude.CreateSession("prose", fixture.Home)).RunAsync(fixture.Id).GetAwaiter().GetResult();
            Assert.AreEqual("replies_rejected:JSON_INVALID", fixture.State.PauseReason);
            Assert.AreEqual(0, fixture.State.Answers.Count);
        });
        Add("missing_cli_is_reported", () =>
        {
            using var fixture = new Fixture();
            var session = new ClaudeCliSession("model-a", Path.Combine(fixture.Home, "empty"), "fth-no-such-program", [], TimeSpan.FromSeconds(5));
            Assert.AreEqual(ModelError.CLI_MISSING, ThrowModelError(() => Ask(session)));
        });
        Add("nonempty_working_directory_is_rejected", () =>
        {
            using var fixture = new Fixture();
            Assert.AreEqual(ModelError.NOT_ISOLATED, ThrowModelError(() => _ = new ClaudeCliSession("model-a", fixture.Root)));
        });
        Add("pause_keeps_the_reported_cause", () =>
        {
            using var fixture = new Fixture();
            var runner = new TurnRunner(fixture.Host, () => FakeClaude.CreateSession("odd-failure", fixture.Home));
            ThrowModelError(() => runner.RunAsync(fixture.Id).GetAwaiter().GetResult());
            Assert.AreEqual("model:FAILED:Odd failure", fixture.State.PauseReason);
        });
        Add("built_in_controls_load_with_triggers", () =>
        {
            var controls = ControlCatalog.LoadBuiltIn().Controls;
            Assert.AreEqual(8, controls.Count);
            Assert.IsTrue(controls.Values.All(control => control.IncludeTrigger.Length > 0 && control.ExcludeTrigger.Length > 0));
        });
        Add("live_case_sources_are_readable", () =>
        {
            using var fixture = new Fixture();
            LiveCases.CheckSourcesAreReadable(fixture.Home);
        });
        Add("published_sample_lore_is_readable", () =>
        {
            using var fixture = new Fixture();
            var sample = Path.Combine(ConventionsTests.FindApplicationRoot(), "examples", "sample-lore");
            using var store = new TaskStore(sample, Path.Combine(fixture.Home, "sample-stores"), true);
            var host = new TaskHost(store, sample, ControlCatalog.LoadBuiltIn());
            var id = host.CreateTask("x");
            var state = host.GetState(id);
            Assert.Succeed(host.Transition(id, JsonSerializer.Serialize(new
            {
                base_revision = state.Revision,
                context_token = state.Token,
                ops = new[] { "AFM-001", "AFM-002", "AFM-003", "91", "92" }.Select(source => new { op = "need_source", source_id = source, question = "x" })
            })));
        });
        Add("reply_schema_lists_every_supported_operation", () =>
        {
            using var schema = JsonDocument.Parse(ModelProtocol.ReplySchema);
            var names = schema.RootElement.GetProperty("properties").GetProperty("transition").GetProperty("properties").GetProperty("ops")
                .GetProperty("items").GetProperty("anyOf").EnumerateArray()
                    .Select(item => item.GetProperty("properties").GetProperty("op").GetProperty("const").GetString()!).ToArray();
            using var fixture = new Fixture();
            foreach (var name in names)
                Assert.IsTrue(fixture.Transition(new { op = name }).Errors.Single().Code == ErrorCode.JSON_FIELD, name);
            Assert.AreEqual(9, names.Length);
        });
    }

    private static int WaitForFakePid(string home)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(15))
        {
            try
            {
                return JsonDocument.Parse(FakeClaude.ReadRecord(home)).RootElement.GetProperty("pid").GetInt32();
            }
            catch (Exception exception) when (exception is IOException or JsonException)
            {
                Thread.Sleep(20);
            }
        }

        throw new Exception("The fake CLI did not start.");
    }

    private static bool HasExited(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.WaitForExit(5000);
        }
        catch (ArgumentException)
        {
            return true;
        }
    }
}
