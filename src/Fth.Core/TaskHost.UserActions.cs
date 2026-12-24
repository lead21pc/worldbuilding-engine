namespace Fth.Core;

public sealed partial class TaskHost
{
    private Result ApplyUserChange(string id, string kind, Action<TaskState> apply)
    {
        if (store.ReadOnly)
            return Result.Fail(ErrorCode.READ_ONLY);
        store.DiscardPending();
        try
        {
            var state = store.Get(id);
            apply(state);
            state.Revision++;
            store.Save(state, kind);
            return Result.Succeed();
        }
        catch (CoreException exception)
        {
            store.DiscardPending();
            return Result.Fail(exception.Code, exception.Parameter);
        }
    }

    public Result AnswerGap(string id, string requirementId, string userAnswer) => ApplyUserChange(id, "gap_answer", state =>
    {
        var requirement = state.Requirements.FirstOrDefault(requirement => requirement.Id == requirementId
            && requirement.Kind == RequirementKind.DECISION_GAP) ?? throw new CoreException(ErrorCode.ID_UNKNOWN, requirementId);
        var message = RecordUserMessage(state, userAnswer);
        requirement.Status = RequirementStatus.CLOSED;
        requirement.Outcome = "USER_ANSWERED";
        requirement.Reason = message.Id;
    });

    public Result DeclarePremise(string id, string text, bool canon) => ApplyUserChange(id, "user_premise", state =>
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new CoreException(ErrorCode.JSON_TYPE, "text");
        var message = new UserMessage(Identifiers.Create(), store.PutText(text));
        state.Messages.Add(message);
        state.Premises.Add(new()
        {
            Text = text,
            Decision = canon,
            Canon = canon,
            Scope = state.Scope,
            MessageId = message.Id,
            Status = PremiseStatus.ACCEPTED
        });
    });

    public Result SetPremise(string id, string premiseId, PremiseStatus status, string? replacement = null) => ApplyUserChange(id,
        "premise", state =>
    {
        if (status is not (PremiseStatus.ACCEPTED or PremiseStatus.REJECTED or PremiseStatus.SUPERSEDED))
            throw new CoreException(ErrorCode.JSON_TYPE, "status");
        var premise = state.Premises.FirstOrDefault(premise => premise.Id == premiseId) ?? throw new CoreException(ErrorCode.ID_UNKNOWN,
            premiseId);
        if (status == PremiseStatus.SUPERSEDED && string.IsNullOrWhiteSpace(replacement))
            throw new CoreException(ErrorCode.JSON_TYPE, "replacement");
        if (premise.Canon && status == PremiseStatus.ACCEPTED)
            throw new CoreException(ErrorCode.CANON_CONFIRMATION, premiseId);
        premise.Status = status;
        MarkDependentsStale(state, premise.Id);
        if (replacement is not null)
        {
            var message = new UserMessage(Identifiers.Create(), store.PutText(replacement));
            state.Messages.Add(message);
            var next = new Premise
            {
                Text = replacement,
                MessageId = message.Id,
                Scope = premise.Scope,
                Decision = premise.Decision,
                Canon = premise.Canon,
                Status = PremiseStatus.PROPOSAL
            };
            state.Premises.Add(next);
            premise.SupersededBy = next.Id;
        }
    });
    // Confirmation uses the exact card content that the user sees and selects.
    public Result ConfirmCanon(string id, string premiseId, string content) => ApplyUserChange(id, "canon", state =>
    {
        var premise = state.Premises.FirstOrDefault(premise => premise.Id == premiseId && premise.Canon)
            ?? throw new CoreException(ErrorCode.ID_UNKNOWN, premiseId);
        if (premise.Status != PremiseStatus.PROPOSAL)
            throw new CoreException(ErrorCode.CANON_CONFIRMATION, premiseId);
        if (string.IsNullOrWhiteSpace(content))
            throw new CoreException(ErrorCode.CANON_CONFIRMATION, "content");
        premise.Text = content;
        premise.Status = PremiseStatus.ACCEPTED;
        MarkDependentsStale(state, premise.Id);
    });

    public Result GrantTurn(string id, Permission permission) => ApplyUserChange(id, "grant", state =>
    {
        if (!Enum.IsDefined(permission))
            throw new CoreException(ErrorCode.ID_UNKNOWN, "permission");
        if (state.Execution != Execution.RUNNING)
            throw new CoreException(ErrorCode.NOT_RUNNING);
        if (!HasPermission(state, permission))
            state.Grants.Add(new(permission, state.Scope, state.Turn));
    });

    public Result RevokeTurn(string id, Permission permission) => ApplyUserChange(id, "revoke", state =>
    {
        state.Grants.RemoveAll(g => g.Permission == permission);
        if (permission == Permission.ReadHistory)
        {
            foreach (var evidence in state.Evidence.Where(evidence => evidence.Role == "HISTORICAL"))
                MarkDependentsStale(state, evidence.Id);
            BeginEpoch(state);
        }
    });

    public Result SetIntent(string id, Operation operation, string stage, string scope, string objective,
        string stopCondition) => ApplyUserChange(id, "intent", state =>
    {
        if (!Enum.IsDefined(operation) || string.IsNullOrWhiteSpace(stage))
            throw new CoreException(ErrorCode.JSON_TYPE, "intent");
        state.Operation = operation;
        state.Stage = stage;
        state.Scope = scope;
        state.Objective = objective;
        state.StopCondition = stopCondition;
        state.Unknown.RemoveAll(
            item => item is "OPERATION" or "CURRENT STAGE" or "ACTIVE SCOPE" or "CURRENT OBJECTIVE" or "STOP CONDITION");
        state.Grants.Clear();
        BeginEpoch(state);
        foreach (var claim in GetActiveClaims(state))
            claim.ReviewedEpoch = 0;
    });

    public Result Pause(string id, string reason) => ApplyUserChange(id, "pause", state => EndTurn(state, Execution.PAUSED, reason));

    public Result Resume(string id) => ApplyUserChange(id, "resume", state =>
    {
        if (state.Execution == Execution.RUNNING)
            throw new CoreException(ErrorCode.NOT_RUNNING);
        state.Execution = Execution.RUNNING;
        state.PauseReason = "";
        state.NoProgress = 0;
        state.Turn++;
        state.Grants.Clear();
        // Followups retain delivered context; expired historical sources require a new epoch.
        if (IsReadingHistory(state))
            BeginEpoch(state);
        else
            state.Token = Identifiers.Create();
    });

    public Result StartEpoch(string id, EpochReason reason) => ApplyUserChange(id, "epoch", state =>
    {
        if (!Enum.IsDefined(reason))
            throw new CoreException(ErrorCode.JSON_TYPE, "reason");
        if (reason == EpochReason.SourceRelease)
            throw new CoreException(ErrorCode.AUTHORITY_DENIED);
        if (reason == EpochReason.Compression)
        {
            var package = Codec.ComputeHash(Codec.Serialize(new
            {
                ActiveControls = state.ActiveControls,
                Sources = state.Evidence.Where(evidence => !evidence.Released
                    && !evidence.Superseded).Select(evidence => evidence.ContentHash).Order().ToArray()
            }));
            if (state.CompressionPackage == package)
            {
                EndTurn(state, Execution.PAUSED, "compression_repeated");
                BeginEpoch(state);
                return;
            }

            state.CompressionPackage = package;
        }

        state.Grants.Clear();
        BeginEpoch(state);
    });

    public Result PinControl(string id, string controlId, string reason, IReadOnlyDictionary<string,
        string>? conditions = null) => ApplyUserChange(id, "pin", state =>
    {
        var root = new ControlRoot(controlId, reason, conditions?.ToDictionary() ?? []);
        controls.ComputeClosure([root]);
        state.Pins.RemoveAll(control => control.Id == controlId);
        state.Pins.Add(root);
        RebuildControls(state, []);
    });

    public Result UnpinControl(string id, string controlId) => ApplyUserChange(id, "unpin", state =>
    {
        state.Pins.RemoveAll(control => control.Id == controlId);
        RebuildControls(state, []);
    });

    public Result RefreshEvidence(string id) => ApplyUserChange(id, "freshness", state =>
    {
        WarnChangedHeaders(state);
        foreach (var evidence in state.Evidence.Where(evidence => !evidence.Superseded && evidence.Kind != SourceKind.Control))
        {
            var unavailable = false;
            try
            {
                if (corpus.ComputeCurrentHash(evidence.Path) == evidence.SourceHash)
                    continue;
            }
            catch (CoreException)
            {
                unavailable = true;
            }

            evidence.Stale = true;
            MarkDependentsStale(state, evidence.Id);
            if (unavailable && IsMandatorySource(state, evidence))
                EndTurn(state, Execution.WAITING_USER, "mandatory_source_unavailable");
        }
    });
}
