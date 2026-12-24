using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using Fth.Core;
using Fth.Desktop;

namespace Fth.Desktop.Tests;

// Drives the real window without a screen. Only the model is replaced.
internal static class Program
{
    private sealed class ScriptedSession(Func<JsonElement, CancellationToken, Task<object>> reply) : IModelSession
    {
        public async Task<string> SendAsync(string message, CancellationToken cancellation) =>
            JsonSerializer.Serialize(await reply(JsonDocument.Parse(message).RootElement.GetProperty("Context"), cancellation));

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static string home = "";
    private static string corpus = "";

    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        var temporary = Environment.GetEnvironmentVariable("FTH_TEST_TEMP") ?? throw new InvalidOperationException("FTH_TEST_TEMP is not set");
        AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var failed = 0;
        foreach (var (name, run) in new (string, Action)[]
        {
            ("setup_requires_consent_before_opening", RequireConsent),
            ("question_shows_unverified_answer_with_sources", ShowAnswer),
            ("canon_card_keeps_edited_text_and_needs_confirmation", ConfirmCanon),
            ("gap_card_answers_and_waiting_task_continues", AnswerGap),
            ("proposal_can_be_accepted_without_becoming_canon", AcceptProposal),
            ("stop_pauses_and_continue_finishes", StopAndContinue),
            ("model_failure_is_explained_and_text_is_kept", ExplainFailure),
            ("full_context_and_unknown_failure_are_explained", ExplainModelFailures),
            ("closing_during_turn_reopens_with_unfinished_task", CloseAndReopen),
            ("second_window_is_read_only", OpenTwice),
            ("missing_store_is_reported_not_recreated", ReportMissingStore),
            ("private_controls_are_shown_and_faults_block_opening", ShowPrivateControls),
            ("live_question_on_sample_lore", AskRealModel)
        })
        {
            // The live case spends the usage of a real account, so it runs only when named.
            if (args.Length > 0 ? !name.Contains(args[0]) : name.StartsWith("live_"))
                continue;
            home = Path.Combine(temporary, "desktop-" + Guid.NewGuid().ToString("N"));
            corpus = Path.Combine(home, "corpus");
            Environment.SetEnvironmentVariable("FTH_HOME", Path.Combine(home, "app"));
            SeedCorpus();
            try
            {
                run();
                Console.WriteLine("PASS " + name);
            }
            catch (Exception exception)
            {
                failed++;
                Console.WriteLine($"FAIL {name}: {exception}");
            }
        }

        return failed == 0 ? 0 : 1;
    }

    private static void SeedCorpus()
    {
        Directory.CreateDirectory(corpus);
        void Write(string name, string text) => File.WriteAllText(Path.Combine(corpus, name), text, new UTF8Encoding(false));
        Write("00_AETHERFIRE_CONSOLIDATION_INDEX.md",
            "<!-- BEGIN GENERATED MODULE CATALOG -->\n| `AFM-001` | `one.md` |\n<!-- END GENERATED MODULE CATALOG -->\n");
        Write("one.md", "> Module ID: `AFM-001`\n> Runtime role: `CURRENT_SOURCE`\n> Domain / Scope: một\n## Nội dung\nNguồn một.\n");
        Write("92_OPEN_ISSUES_CURRENT.md", "<!-- FTH92 BEGIN document:92 -->\n<!-- FTH92 NOTE Ghi chú -->\n"
            + "<!-- FTH92 CONTRACT GROUP_CLOSURE_V1 -->\n<!-- FTH92 CONTEXT constraint:common -->\n<!-- FTH92 BEGIN constraint:common -->\n"
            + "Chung.\n<!-- FTH92 END constraint:common -->\n<!-- FTH92 END document:92 -->\n");
    }

    private static MainWindow Open(Func<JsonElement, CancellationToken, Task<object>>? reply = null)
    {
        var settings = AppSettings.Load();
        if (!settings.ApprovedProviders.Contains(Fth.Desktop.Workspace.Provider))
            settings.ApprovedProviders.Add(Fth.Desktop.Workspace.Provider);
        settings.Save();
        var window = new MainWindow(settings, _ => new ScriptedSession(reply ?? ((context, _) => Task.FromResult(Submit(context)))));
        window.Show();
        window.OpenWorkspace(corpus);
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static void RequireConsent()
    {
        var window = new MainWindow(AppSettings.Load());
        window.Show();
        Dispatcher.UIThread.RunJobs();
        IsTrue(Find<Control>(window, "SetupView") is { IsEffectivelyVisible: true }, "setup view");
        IsTrue(window.Workspace is null, "workspace opened without consent");
        IsTrue(AppSettings.Load().ApprovedProviders.Count == 0, "consent was recorded by default");
        window.Close();
    }

    private static void ShowAnswer()
    {
        var step = 0;
        var window = Open((context, _) => Task.FromResult(step++ switch
        {
            0 => Transition(context, new { op = "need_source", source_id = "AFM-001", question = "cần" }),
            1 => Transition(context, Requirements(context).Where(item => item.GetProperty("Status").GetString() == "DELIVERED")
                .Select(item => (object)new { op = "resolve", requirement_id = item.GetProperty("Id").GetString(), outcome = "SATISFIED", reason = "đủ" }).ToArray()),
            _ => Submit(context, "Trả lời từ nguồn một.")
        }));
        Send(window, "Nguồn một nói gì?");
        WaitFor(() => GetTask(window)?.Execution == Execution.DONE, "answer");
        var text = ReadText(Get<Control>(window, "Transcript"));
        foreach (var expected in new[] { "Nguồn một nói gì?", "Trả lời từ nguồn một.", "Chưa kiểm chứng" })
            IsTrue(text.Contains(expected), "transcript lacks: " + expected + "\n" + text);
        foreach (var expander in Get<Control>(window, "Transcript").GetVisualDescendants().OfType<Expander>())
            expander.IsExpanded = true;
        Dispatcher.UIThread.RunJobs();
        IsTrue(ReadText(Get<Control>(window, "Transcript")).Contains("one.md"), "sources are not listed");
        IsTrue(Get<TextEditor>(window, "Composer").Text.Length == 0, "composer kept sent text");
        Capture(window, "answer");
        window.Close();
        Dispatcher.UIThread.RunJobs();
    }

    private static void ConfirmCanon()
    {
        var window = Open();
        Send(window, "Thành phố có hai cổng.\nThông tin này là [canon]");
        WaitFor(() => GetTask(window)?.Execution == Execution.DONE, "answer");
        IsTrue(GetTask(window)!.Premises.Single().Status == PremiseStatus.PROPOSAL, "canon was accepted without a click");
        Get<TextEditor>(window, "CanonEditor").Text = "Thành phố có ba cổng.";
        Send(window, "Hỏi tiếp");
        WaitFor(() => GetTask(window)!.Answers.Count == 2, "second answer");
        IsTrue(Get<TextEditor>(window, "CanonEditor").Text == "Thành phố có ba cổng.", "edited canon text was lost on refresh");
        Capture(window, "canon");
        Click(window, "ConfirmCanonButton");
        var premise = GetTask(window)!.Premises.Single(item => item.Status == PremiseStatus.ACCEPTED);
        IsTrue(premise is { Canon: true, Text: "Thành phố có ba cổng." }, "confirmed text differs");
        IsTrue(Find<Control>(window, "ConfirmCanonButton") is null or { IsEffectivelyVisible: false }, "handled card is still shown");
        window.Close();
        Dispatcher.UIThread.RunJobs();
    }

    private static void AnswerGap()
    {
        var step = 0;
        var window = Open((context, _) => Task.FromResult(step++ switch
        {
            0 => Transition(context, new { op = "declare_gap", question = "Nhánh nào?", alternatives = new[] { "Nhánh A", "Nhánh B" } }),
            1 => new { stop = new { reason = "chờ" } },
            _ => Submit(context)
        }));
        Send(window, "Chọn giúp");
        WaitFor(() => GetTask(window)?.Execution == Execution.WAITING_USER, "waiting");
        IsTrue(ReadText(Get<Control>(window, "Cards")).Contains("Nhánh nào?"), "gap question is not shown");
        Capture(window, "gap");
        Get<TextEditor>(window, "GapEditor").Text = "Nhánh A";
        Click(window, "AnswerGapButton");
        IsTrue(GetTask(window)!.Requirements.Single().Status == RequirementStatus.CLOSED, "gap is still open");
        if (GetTask(window)!.Execution != Execution.DONE && window.Workspace!.RunningTaskId is null)
            Click(window, "ContinueButton");
        WaitFor(() => GetTask(window)!.Execution == Execution.DONE, "answer after gap");
        window.Close();
        Dispatcher.UIThread.RunJobs();
    }

    private static void AcceptProposal()
    {
        var step = 0;
        var window = Open((context, _) => Task.FromResult(step++ == 0 ? Transition(context, new
        {
            op = "propose_assumption",
            text = "Cổng làm bằng đá.",
            message_id = context.GetProperty("State").GetProperty("Messages")[0].GetProperty("Id").GetString(),
            scope = "cổng"
        }) : Submit(context)));
        Send(window, "Cổng làm bằng gì?");
        WaitFor(() => GetTask(window)?.Execution == Execution.DONE, "answer");
        Click(window, "AcceptProposalButton");
        IsTrue(GetTask(window)!.Premises.Single() is { Status: PremiseStatus.ACCEPTED, Canon: false }, "proposal state");
        window.Close();
        Dispatcher.UIThread.RunJobs();
    }

    private static void StopAndContinue()
    {
        var block = true;
        var window = Open(async (context, cancellation) =>
        {
            if (block)
                await Task.Delay(Timeout.Infinite, cancellation);
            return Submit(context);
        });
        Send(window, "Câu dài");
        WaitFor(() => Find<Button>(window, "StopButton") is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true }, "stop button");
        IsTrue(!Get<Button>(window, "SendButton").IsEffectivelyEnabled || !Get<Button>(window, "SendButton").IsEffectivelyVisible, "send while running");
        Click(window, "StopButton");
        WaitFor(() => window.Workspace!.RunningTaskId is null, "stopped");
        IsTrue(GetTask(window)!.PauseReason == "cancelled", GetTask(window)!.PauseReason);
        block = false;
        Click(window, "ContinueButton");
        WaitFor(() => GetTask(window)!.Execution == Execution.DONE, "continued");
        window.Close();
        Dispatcher.UIThread.RunJobs();
    }

    private static void ExplainFailure()
    {
        var window = Open((_, _) => throw new ModelException(ModelError.USAGE_LIMIT));
        Send(window, "Câu hỏi quan trọng");
        WaitFor(() => window.Workspace!.RunningTaskId is null && GetTask(window) is not null, "failure");
        var text = ReadText(window);
        IsTrue(text.Contains("Câu hỏi quan trọng"), "request is not shown");
        IsTrue(text.Contains("hạn mức") && !text.Contains("USAGE_LIMIT"), "limit is not explained plainly:\n" + text);
        IsTrue(Find<Button>(window, "ContinueButton") is { IsEffectivelyVisible: true }, "no continue button");
        Capture(window, "failure");
        window.Close();
        Dispatcher.UIThread.RunJobs();
    }

    private static void CloseAndReopen()
    {
        var window = Open(async (_, cancellation) =>
        {
            await Task.Delay(Timeout.Infinite, cancellation);
            return new { };
        });
        Send(window, "Việc dở dang");
        WaitFor(() => window.Workspace!.RunningTaskId is not null, "running");
        var closed = false;
        window.Closed += (_, _) => closed = true;
        window.Close();
        WaitFor(() => closed, "window did not close");
        window = Open();
        IsTrue(!window.Workspace!.IsReadOnly, "the store lease was not released");
        IsTrue(window.Workspace.Tasks.Single().Execution != Execution.DONE, "task state");
        Get<ListBox>(window, "TaskList").SelectedIndex = 0;
        Dispatcher.UIThread.RunJobs();
        IsTrue(ReadText(Get<Control>(window, "Transcript")).Contains("Việc dở dang"), "request is not shown after reopening");
        Click(window, "ContinueButton");
        WaitFor(() => GetTask(window)!.Execution == Execution.DONE, "finished after reopening");
        window.Close();
        Dispatcher.UIThread.RunJobs();
    }

    private static void OpenTwice()
    {
        var first = Open();
        var second = Open();
        IsTrue(second.Workspace is { IsReadOnly: true }, "second window can write");
        IsTrue(Find<Control>(second, "ReadOnlyBanner") is { IsEffectivelyVisible: true }, "no read-only banner");
        IsTrue(!Get<Button>(second, "SendButton").IsEffectivelyEnabled, "send is enabled");
        second.Close();
        first.Close();
        Dispatcher.UIThread.RunJobs();
    }

    private static void ReportMissingStore()
    {
        var window = Open();
        window.Close();
        Dispatcher.UIThread.RunJobs();
        foreach (var file in Directory.GetFiles(Path.Combine(home, "app", "stores")))
            File.Delete(file);
        window = Open();
        IsTrue(window.Workspace is { IsReadOnly: true }, "a missing store was silently recreated");
        IsTrue(Find<Control>(window, "ReadOnlyBanner") is { IsEffectivelyVisible: true }, "no banner");
        window.Close();
        Dispatcher.UIThread.RunJobs();
    }

    private static void ExplainModelFailures()
    {
        var failure = new ModelException(ModelError.CONTEXT_FULL, "Prompt is too long");
        var window = Open((_, _) => throw failure);
        Send(window, "Hỏi");
        WaitFor(() => GetTask(window)?.Execution == Execution.PAUSED, "pause");
        var text = ReadText(window);
        IsTrue(text.Contains("đã đầy") && text.Contains("cuộc mới"), "full context is not explained:\n" + text);
        failure = new ModelException(ModelError.FAILED, "Odd failure");
        Click(window, "ContinueButton");
        WaitFor(() => GetTask(window)?.Execution == Execution.PAUSED && window.Workspace!.RunningTaskId is null, "second pause");
        var refused = UserText.DescribeStatus(new() { Execution = Execution.PAUSED, PauseReason = "replies_rejected:BUDGET_EXCEEDED" });
        IsTrue(refused.Contains("cuộc mới"), "a refused source is not explained: " + refused);
        IsTrue(ReadText(window).Contains("Odd failure"), "the reported cause is not shown:\n" + ReadText(window));
        window.Close();
        Dispatcher.UIThread.RunJobs();
    }

    private static void ShowPrivateControls()
    {
        var folder = Path.Combine(home, "app", "controls");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "HARBOR.md"), "Private text.");
        var window = Open();
        IsTrue(window.Workspace is null, "lore was opened with a faulty private control");
        IsTrue(ReadText(window).Contains("catalog.json"), "the faulty part is not named");
        IsTrue(!Directory.Exists(Path.Combine(home, "app", "stores")), "a store was created before the controls were checked");
        File.WriteAllText(Path.Combine(folder, "catalog.json"),
            "{\"controls\":[{\"id\":\"HARBOR\",\"payload_reference\":\"HARBOR.md\",\"include_trigger\":\"x\",\"exclude_trigger\":\"y\"}]}");
        window.OpenWorkspace(corpus);
        IsTrue(Get<TextBlock>(window, "PrivateControls") is { IsEffectivelyVisible: true, Text: "Control riêng: HARBOR" }, "private control is not shown");
        Capture(window, "private");
        window.Close();
        Dispatcher.UIThread.RunJobs();
    }

    private static void AskRealModel()
    {
        var sample = new DirectoryInfo(AppContext.BaseDirectory);
        while (!Directory.Exists(Path.Combine(sample.FullName, "examples", "sample-lore")))
            sample = sample.Parent ?? throw new Exception("Cannot locate the sample lore.");
        var settings = AppSettings.Load();
        settings.ApprovedProviders.Add(Fth.Desktop.Workspace.Provider);
        settings.Model = Environment.GetEnvironmentVariable("FTH_TEST_MODEL") ?? settings.Model;
        var window = new MainWindow(settings);
        window.Show();
        window.OpenWorkspace(Path.Combine(sample.FullName, "examples", "sample-lore"));
        Send(window, "Hội đồng Muối có quyền đóng Cổng Triều không?");
        WaitFor(() => window.Workspace!.RunningTaskId is null, "real answer", 180);
        Capture(window, "live");
        Console.WriteLine(ReadText(Get<Control>(window, "Transcript")));
        IsTrue(GetTask(window)!.Execution == Execution.DONE, GetTask(window)!.PauseReason);
        IsTrue(GetTask(window)!.Evidence.Any(evidence => evidence.SourceId == "AFM-002"), "the council module was not requested");
        window.Close();
        Dispatcher.UIThread.RunJobs();
    }

    private static JsonElement[] Requirements(JsonElement context) =>
        context.GetProperty("State").GetProperty("Requirements").EnumerateArray().ToArray();

    private static object Transition(JsonElement context, params object[] ops) => new
    {
        transition = new
        {
            base_revision = context.GetProperty("State").GetProperty("Revision").GetInt64(),
            context_token = context.GetProperty("ContextToken").GetString(),
            ops
        }
    };

    private static object Submit(JsonElement context, string answer = "Xong.") => new
    {
        submit = new
        {
            revision = context.GetProperty("State").GetProperty("Revision").GetInt64(),
            context_token = context.GetProperty("ContextToken").GetString(),
            answer,
            open_requirements = Requirements(context).Where(item => item.GetProperty("Status").GetString() != "CLOSED")
                .Select(item => item.GetProperty("Id").GetString()).ToArray()
        }
    };

    private static TaskState? GetTask(MainWindow window) => window.Workspace!.Tasks.FirstOrDefault();

    private static void Send(MainWindow window, string text)
    {
        Get<TextEditor>(window, "Composer").Text = text;
        Click(window, "SendButton");
    }

    private static void Click(MainWindow window, string name)
    {
        var button = Get<Button>(window, name);
        IsTrue(button.IsEffectivelyVisible && button.IsEffectivelyEnabled, name + " cannot be clicked");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static TControl? Find<TControl>(Window window, string name) where TControl : Control
    {
        Dispatcher.UIThread.RunJobs();
        return window.GetVisualDescendants().OfType<TControl>().FirstOrDefault(control => control.Name == name);
    }

    private static TControl Get<TControl>(Window window, string name) where TControl : Control =>
        Find<TControl>(window, name) ?? throw new Exception("Missing control " + name);

    private static string ReadText(Visual root)
    {
        Dispatcher.UIThread.RunJobs();
        return string.Join('\n', root.GetVisualDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible).Select(control => control switch
        {
            TextBlock block => block.Text,
            TextEditor editor => editor.Text,
            TextBox box => box.Text,
            _ => null
        }).Where(text => !string.IsNullOrEmpty(text)));
    }

    private static void WaitFor(Func<bool> condition, string name, int seconds = 8)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.Elapsed > TimeSpan.FromSeconds(seconds))
                throw new Exception("Timed out: " + name);
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }

        Dispatcher.UIThread.RunJobs();
    }

    // Pictures are for a person to look at; no case depends on them.
    private static void Capture(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("FTH_TEST_PICTURES") is not { } directory)
            return;
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        window.CaptureRenderedFrame()?.Save(Path.Combine(directory, name + ".png"), new PngBitmapEncoderOptions());
    }

    private static void IsTrue(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }
}
