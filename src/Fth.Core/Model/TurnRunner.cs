using System.Text.Json;

namespace Fth.Core;

// Drives one user turn. Host calls run on the caller's context between awaits, so a window can use the same host safely.
public sealed class TurnRunner(TaskHost host, Func<IModelSession> openSession)
{
    private const int MaxSteps = 24;

    private const int MaxConsecutiveRejections = 4;

    public async Task RunAsync(string id, CancellationToken cancellation = default, Action? stepCompleted = null)
    {
        try
        {
            var step = 0;
            var rejections = 0;
            while (step < MaxSteps)
            {
                // A new epoch invalidates what the old conversation holds, so it always gets a new session.
                var redelivery = host.RedeliverSources(id);
                if (!redelivery.IsSuccess)
                    throw new CoreException(redelivery.Errors[0].Code, redelivery.Errors[0].Parameter);
                await using var session = openSession();
                var sent = new HashSet<string>();
                var epoch = host.GetState(id).Epoch;
                Result? result = null;
                while (step++ < MaxSteps)
                {
                    var reply = await session.SendAsync(ComposeMessage(id, sent, result), cancellation);
                    cancellation.ThrowIfCancellationRequested();
                    result = ApplyReply(id, reply);
                    stepCompleted?.Invoke();
                    var state = host.GetState(id);
                    if (state.Execution != Execution.RUNNING)
                        return;
                    rejections = result.IsSuccess ? 0 : rejections + 1;
                    if (rejections >= MaxConsecutiveRejections)
                    {
                        host.Pause(id, "replies_rejected:" + result.Errors[0].Code);
                        return;
                    }

                    if (state.Epoch != epoch)
                        break;
                }
            }

            host.EndModelCall(id, true);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            PauseRunningTask(id, "cancelled");
        }
        catch (ModelException exception)
        {
            // Without the reported cause a stored failure cannot be explained later.
            var detail = string.Join(' ', exception.Detail.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            PauseRunningTask(id, "model:" + exception.Error + (detail.Length > 0 ? ":" + detail : ""));
            throw;
        }
        catch (CoreException exception)
        {
            PauseRunningTask(id, "host:" + exception.Code);
            throw;
        }
    }

    private string ComposeMessage(string id, HashSet<string> sent, Result? result)
    {
        var state = host.GetState(id);
        var open = state.Requirements.Where(requirement => requirement.Status != RequirementStatus.CLOSED).ToArray();
        var hostResult = JsonSerializer.Serialize(result is null ? null : new
        {
            Accepted = result.IsSuccess,
            result.Errors,
            Unchanged = result.IsSuccess && state.NoProgress > 0
                ? "The last transition changed nothing. What it asked for is already present. Take the next step; repeating it ends the turn." : null,
            RequirementsToResolve = open.Where(requirement => requirement.Status == RequirementStatus.DELIVERED)
                .Select(requirement => new { requirement.Id, requirement.Target, requirement.Question }),
            RequirementsToListInSubmit = open.Select(requirement => requirement.Id)
        }, Codec.Readable);
        // The context stays last because its token proves that the end of the message arrived.
        return "{\"HostResult\":" + hostResult + ",\"Context\":" + host.ProjectContext(id, sent) + "}";
    }

    private Result ApplyReply(string id, string reply)
    {
        try
        {
            using var document = StrictJson.Parse(reply);
            StrictJson.ValidateFields(document.RootElement, "transition submit stop", "");
            var parts = document.RootElement.EnumerateObject().ToArray();
            if (parts.Length != 1)
                return Result.Fail(ErrorCode.JSON_FIELD, "Reply with exactly one of transition, submit or stop.");
            return parts[0].Name switch
            {
                "transition" => host.Transition(id, parts[0].Value.GetRawText()),
                "submit" => host.Submit(id, parts[0].Value.GetRawText()),
                _ => host.EndModelCall(id)
            };
        }
        catch (CoreException exception)
        {
            return Result.Fail(exception.Code, exception.Parameter);
        }
    }

    private void PauseRunningTask(string id, string reason)
    {
        if (host.GetState(id).Execution == Execution.RUNNING)
            host.Pause(id, reason);
    }
}
