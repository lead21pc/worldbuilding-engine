using Fth.Core;

namespace Fth.Desktop;

// Owns the open store and the single running turn. Every member must be used from the UI thread.
internal sealed class Workspace : IDisposable
{
    internal const string Provider = "claude-cli";

    // Both models have a 200,000-token window. Vietnamese lore measured about two bytes per token, so this is about 160,000 tokens.
    // The rest is for the replies and state updates of one turn.
    private const int ContextByteBudget = 320_000;

    internal static readonly string[] Models = ["claude-opus-5-6", "claude-haiku-5-5"];

    private readonly TaskStore store;
    private readonly TaskHost host;
    private readonly Func<string, IModelSession> openSession;
    private CancellationTokenSource? cancellation;
    private Task? run;

    internal event Action? Changed;

    internal event Action<Exception>? RunFailed;

    internal string CorpusPath { get; }

    internal IReadOnlyList<string> PrivateControls { get; }

    internal bool IsReadOnly => store.ReadOnly;

    internal IReadOnlyList<Fault> Diagnostics => store.Diagnostics;

    internal string? RunningTaskId { get; private set; }

    internal int CompletedSteps { get; private set; }

    internal Workspace(string corpusPath, AppSettings settings, Func<string, IModelSession>? openSession = null)
    {
        this.openSession = openSession ?? (model => new ClaudeCliSession(model, Path.Combine(AppSettings.DirectoryPath, "empty")));
        CorpusPath = SafePaths.ResolveRoot(corpusPath);
        var identity = SafePaths.ResolveIdentity(CorpusPath);
        if (!settings.OpenedCorpora.Contains(identity))
            TaskHost.RequireReadableCorpus(CorpusPath);
        var controls = ControlCatalog.Load(AppSettings.ControlsPath);
        PrivateControls = controls.PrivateIds;
        store = new(CorpusPath, Path.Combine(AppSettings.DirectoryPath, "stores"), !settings.OpenedCorpora.Contains(identity));
        try
        {
            host = new(store, CorpusPath, controls, ContextByteBudget);
            settings.CorpusPath = CorpusPath;
            if (!store.ReadOnly && !settings.OpenedCorpora.Contains(identity))
                settings.OpenedCorpora.Add(identity);
            settings.Save();
        }
        catch
        {
            store.Dispose();
            throw;
        }
    }

    internal IReadOnlyList<TaskState> Tasks => store.Tasks;

    internal TaskState GetState(string id) => host.GetState(id);

    internal string ReadTitle(TaskState state) => state.Messages.Count == 0 ? ""
        : store.ReadText(state.Messages[0].ContentHash).Split('\n')[0].Trim();

    internal IReadOnlyList<TranscriptEntry> ReadTranscript(TaskState state)
    {
        var entries = new List<TranscriptEntry>();
        foreach (var message in state.Messages)
        {
            entries.Add(new(store.ReadText(message.ContentHash), message, null, []));
            entries.AddRange(state.Answers.Where(answer => answer.AfterMessage == message.Id).Select(answer => new TranscriptEntry(
                store.ReadText(answer.ContentHash), null, answer, state.Evidence.Where(evidence => answer.Dependencies.Contains(evidence.Id))
                    .Select(evidence => evidence.Kind == SourceKind.Control ? evidence.SourceId : evidence.Path).Distinct().ToArray())));
        }

        return entries;
    }

    // Returns the task ID. The request is durable before the model is called.
    internal string Ask(string? id, string text, Operation operation, bool allowHistory, string model)
    {
        RequireIdle();
        if (id is null)
            id = host.CreateTask(text, operation);
        else
            host.RecordRequest(id, text);
        Start(id, allowHistory, model);
        return id;
    }

    internal void Continue(string id, bool allowHistory, string model)
    {
        RequireIdle();
        Start(id, allowHistory, model);
    }

    internal void Stop() => cancellation?.Cancel();

    internal Result AnswerGap(string id, string requirementId, string text) => Notify(host.AnswerGap(id, requirementId, text));

    internal Result ConfirmCanon(string id, string premiseId, string text) => Notify(host.ConfirmCanon(id, premiseId, text));

    internal Result AcceptProposal(string id, string premiseId) => Notify(host.SetPremise(id, premiseId, PremiseStatus.ACCEPTED));

    internal Result RejectPremise(string id, string premiseId) => Notify(host.SetPremise(id, premiseId, PremiseStatus.REJECTED));

    private void Start(string id, bool allowHistory, string model)
    {
        if (host.GetState(id).Execution != Execution.RUNNING)
            Check(host.Resume(id));
        if (allowHistory)
            Check(host.GrantTurn(id, Permission.ReadHistory));
        RunningTaskId = id;
        CompletedSteps = 0;
        cancellation = new();
        run = RunAsync(id, model, cancellation.Token);
    }

    private async Task RunAsync(string id, string model, CancellationToken token)
    {
        // Let the caller show the recorded request before the first model call.
        await Task.Yield();
        Changed?.Invoke();
        try
        {
            await new TurnRunner(host, () => openSession(model)).RunAsync(id, token, () =>
            {
                CompletedSteps++;
                Changed?.Invoke();
            });
        }
        catch (Exception exception)
        {
            RunFailed?.Invoke(exception);
        }
        finally
        {
            RunningTaskId = null;
            cancellation?.Dispose();
            cancellation = null;
            Changed?.Invoke();
        }
    }

    private void RequireIdle()
    {
        if (RunningTaskId is not null)
            throw new InvalidOperationException("A turn is already running.");
    }

    private Result Notify(Result result)
    {
        Changed?.Invoke();
        return result;
    }

    private static void Check(Result result)
    {
        if (!result.IsSuccess)
            throw new CoreException(result.Errors[0].Code, result.Errors[0].Parameter);
    }

    // Stops the running turn first, so the store is never closed under it.
    internal async Task CloseAsync()
    {
        cancellation?.Cancel();
        if (run is not null)
            await run;
        Dispose();
    }

    public void Dispose() => store.Dispose();
}
