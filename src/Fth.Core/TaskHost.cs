using System.Text.Json;

namespace Fth.Core;

public sealed partial class TaskHost
{
    private readonly TaskStore store;

    private readonly Corpus corpus;

    private readonly ControlCatalog controls;

    private readonly int budget;

    public TaskHost(TaskStore store, string corpusRoot, ControlCatalog controls, int contextByteBudget = 4_000_000)
    {
        this.store = store;
        corpus = new(SafePaths.ResolveRoot(corpusRoot));
        this.controls = controls;
        budget = contextByteBudget;
        if (!store.ReadOnly)
            Recover();
    }

    public string CreateTask(string userRequest, Operation operation = Operation.Discussion, string scope = "", string objective = "",
        string stopCondition = "")
    {
        if (!Enum.IsDefined(operation))
            throw new CoreException(ErrorCode.ID_UNKNOWN, "operation");
        var state = new TaskState
        {
            Revision = 1,
            Operation = operation,
            Scope = scope,
            Objective = objective,
            StopCondition = stopCondition
        };
        RecordUserMessage(state, userRequest);
        store.Save(state, "request");
        return state.Id;
    }

    public void RecordRequest(string id, string userRequest)
    {
        var state = store.Get(id);
        RecordUserMessage(state, userRequest);
        state.Revision++;
        store.Save(state, "request");
    }

    // All typed user messages pass here; only this path recognizes the canon cue.
    private UserMessage RecordUserMessage(TaskState state, string text)
    {
        var message = new UserMessage(Identifiers.Create(), store.PutText(text));
        state.Messages.Add(message);
        if (CanonCue.Read(text) is { } rest)
            state.Premises.Add(new() { Text = rest, MessageId = message.Id, Scope = state.Scope, Decision = true, Canon = true });
        return message;
    }

    public TaskState GetState(string id) => store.Get(id);

    private static void EndTurn(TaskState state, Execution execution, string reason = "")
    {
        state.Execution = execution;
        state.Grants.Clear();
        state.PauseReason = reason;
    }

    private static bool HasPermission(TaskState state,
        Permission permission) => state.Grants.Any(g => g.Permission == permission && g.Turn == state.Turn && g.Scope == state.Scope);

    private static void BeginEpoch(TaskState state)
    {
        state.Epoch++;
        state.Token = Identifiers.Create();
        state.NoProgress = 0;
    }

    private static IEnumerable<Claim> GetActiveClaims(TaskState state) => state.Claims.Where(claim => !claim.Retracted
        && claim.Status != ClaimStatus.DEFERRED);

    private static List<string> GetImplicitDependencies(TaskState state) => state.Evidence.Where(evidence => !evidence.Superseded
        && !evidence.Released).Select(evidence => evidence.Id).ToList();

    private static void MarkDependentsStale(TaskState state, string dependency)
    {
        foreach (var claim in GetActiveClaims(state).Where(claim => claim.Dependencies.Contains(dependency)))
            claim.Status = ClaimStatus.STALE;
        for (var index = 0; index < state.Answers.Count; index++)
            if (state.Answers[index].Dependencies.Contains(dependency))
                state.Answers[index] = state.Answers[index] with
                {
                    InputsChanged = true,
                    Mechanical = Verification.STALE
                };
    }

    private static void RecordContextAddition(TaskState state)
    {
        state.LastAddition = state.Revision + 1;
        foreach (var claim in GetActiveClaims(state))
            claim.ReviewedRevision = Math.Min(claim.ReviewedRevision, state.Revision);
    }

    private void Recover()
    {
        foreach (var previous in store.Tasks)
        {
            var state = Codec.Clone(previous);
            if (state.Execution == Execution.RUNNING)
                EndTurn(state, Execution.INTERRUPTED, "restart");
            state.Grants.Clear();
            BeginEpoch(state);
            foreach (var evidence in state.Evidence.Where(evidence => !evidence.Superseded && evidence.Kind != SourceKind.Control))
            {
                try
                {
                    if (corpus.ComputeCurrentHash(evidence.Path) != evidence.SourceHash)
                    {
                        evidence.Stale = true;
                        MarkDependentsStale(state, evidence.Id);
                    }
                }
                catch (CoreException)
                {
                    evidence.Stale = true;
                    MarkDependentsStale(state, evidence.Id);
                }
            }

            for (var index = 0; index < state.Answers.Count; index++)
                if (state.Answers[index].Semantic == Verification.RUNNING)
                    state.Answers[index] = state.Answers[index] with
                    {
                        Semantic = Verification.INTERRUPTED
                    };
            state.Revision++;
            store.Save(state, "recovery");
        }
    }

    // Lets the application refuse a wrong folder before it creates a store for it.
    public static void RequireReadableCorpus(string root) => new Corpus(SafePaths.ResolveRoot(root)).ReadCatalog();

    // A continuing model session passes the evidence IDs it already received; their contents are not repeated.
    // Newly included IDs are added to that set.
    public string ProjectContext(string id, HashSet<string>? sent = null)
    {
        var continuing = sent is { Count: > 0 };
        var state = store.Get(id);
        var hidden = state.Evidence.Where(evidence => evidence.Role == "HISTORICAL" && !HasPermission(state,
            Permission.ReadHistory)).Select(evidence => evidence.Id).ToHashSet();
        state.Claims.RemoveAll(claim => claim.Dependencies.Any(hidden.Contains));
        state.Answers.RemoveAll(answer => answer.Dependencies.Any(hidden.Contains));
        if (hidden.Count > 0)
            MaskHistory(state);
        // Previous answers enter context only when all their sources are in this epoch and subject to freshness checks.
        var live = state.Evidence.Where(evidence => !evidence.Released && !evidence.Superseded && !evidence.Stale
            && evidence.Epoch == state.Epoch).Select(evidence => evidence.Id).ToHashSet();
        var evidenceIds = state.Evidence.Select(evidence => evidence.Id).ToHashSet();
        var usable = state.Answers.Where(answer => !answer.InputsChanged
            && answer.Dependencies.All(dependencyId => !evidenceIds.Contains(dependencyId) || live.Contains(dependencyId))).ToArray();
        var contents = new Dictionary<string, string>();
        var alreadyDelivered = new List<string>();
        foreach (var evidence in state.Evidence.Where(evidence => !hidden.Contains(evidence.Id) && !evidence.Superseded
            && !evidence.Released && evidence.Epoch == state.Epoch))
            if (sent?.Contains(evidence.Id) == true)
                alreadyDelivered.Add(evidence.Id);
            else
                contents[evidence.Id] = store.ReadText(evidence.ContentHash);
        var inherited = state.Claims.Where(claim => claim.ReviewedEpoch != state.Epoch
            || claim.ReviewedRevision < state.LastAddition).Select(claim => claim.Id).ToArray();
        var requiredBy = state.ActiveControls.ToDictionary(control => control,
            control => state.ControlRoots.Concat(state.Pins).Where(root => controls.ComputeClosure([root]).Contains(control))
                .Select(root => root.Id).Distinct().ToArray());
        // Only previous prose may be omitted for budget; the projection must disclose the omission.
        var bytes = CreateProjection(!continuing);
        if (bytes.Length > budget)
            bytes = CreateProjection(false);
        if (bytes.Length > budget)
            throw new CoreException(ErrorCode.BUDGET_EXCEEDED, bytes.Length.ToString());
        sent?.UnionWith(contents.Keys);
        return Codec.Utf8.GetString(bytes);
        byte[] CreateProjection(bool prose) => JsonSerializer.SerializeToUtf8Bytes(new
        {
            State = state,
            Contents = contents,
            ContentsAlreadyDelivered = alreadyDelivered,
            InheritedUnreviewed = inherited,
            ControlRequiredBy = requiredBy,
            ProvisionalConclusions = state.Execution == Execution.PAUSED ? state.Claims.Where(claim => !claim.Retracted
                && claim.Status != ClaimStatus.STALE).Select(claim => new
                {
                    Id = claim.Id,
                    Text = claim.Text,
                    Label = "not a final answer"
                }).ToArray() : [],
            UserMessages = state.Messages.Select(message => new
            {
                Id = message.Id,
                Provenance = Premise.UserProvided,
                Text = store.ReadText(message.ContentHash)
            }),
            PreviousAnswers = prose ? usable.Select(answer => new
            {
                Id = answer.Id,
                Text = store.ReadText(answer.ContentHash)
            }).ToArray() : [],
            PreviousAnswersOmitted = state.Answers.Count > (prose ? usable.Length : 0),
            ControlCatalog = continuing ? null : controls.Controls.Values,
            Conditions = continuing ? null : controls.Conditions,
            ContextToken = state.Token
        }, Codec.Readable);
    }

    // Permission allows inherited history text in the projection before source redelivery in this epoch.
    private static bool IsReadingHistory(TaskState state) => state.Evidence.Any(evidence => evidence.Role == "HISTORICAL"
        && (HasPermission(state, Permission.ReadHistory) || !evidence.Released && !evidence.Superseded && evidence.Epoch == state.Epoch));
    // Preserve IDs so the model can declare and resolve open requirements; durable records remain unchanged.
    private static void MaskHistory(TaskState state, string mask = "[hidden: written with historical sources; permission expired]")
    {
        foreach (var premise in state.Premises.Where(premise => premise.FromHistory))
        {
            premise.Text = mask;
            premise.Scope = mask;
        }

        foreach (var claim in state.Claims.Where(claim => claim.FromHistory))
        {
            claim.Text = mask;
            claim.RetractionReason = mask;
        }

        foreach (var requirement in state.Requirements)
        {
            if (requirement.FromHistory)
            {
                requirement.Question = mask;
                requirement.Alternatives = [];
            }

            if (requirement.Outcome != "USER_ANSWERED" && requirement.Reason.Length > 0)
                requirement.Reason = mask;
        }

        state.ControlRoots = state.ControlRoots.Select(control => control with { Reason = mask }).ToList();
        state.Releases = state.Releases.Select(requirement => requirement with { Reason = mask }).ToList();
        foreach (var evidence in state.Evidence)
        {
            if (evidence.ReleaseReason.Length > 0)
                evidence.ReleaseReason = mask;
            if (evidence.AuthorityAssessment != "UNKNOWN")
                evidence.AuthorityAssessment = mask;
            if (evidence.Reconciliation != "UNKNOWN")
                evidence.Reconciliation = mask;
        }
    }

    public Result Transition(string id, string json)
    {
        if (store.ReadOnly)
            return Result.Fail(ErrorCode.READ_ONLY);
        store.DiscardPending();
        try
        {
            using var document = StrictJson.Parse(json);
            var element = document.RootElement;
            StrictJson.ValidateFields(element, "base_revision context_token ops", "base_revision context_token ops");
            var state = store.Get(id);
            var check = CheckContext(state, StrictJson.ReadLong(element, "base_revision"), StrictJson.ReadString(element, "context_token"));
            if (check is not null)
                return new([check], []);
            if (element.GetProperty("ops").ValueKind != JsonValueKind.Array)
                return Result.Fail(ErrorCode.JSON_TYPE, "ops");
            var errors = new List<Fault>();
            var deliveries = new List<Delivery>();
            var index = 0;
            var before = Codec.ComputeHash(Codec.Serialize(state));
            foreach (var operation in element.GetProperty("ops").EnumerateArray())
            {
                var candidate = Codec.Clone(state);
                var operationDeliveries = new List<Delivery>();
                try
                {
                    Apply(candidate, operation, operationDeliveries);
                    state = candidate;
                    deliveries.AddRange(operationDeliveries);
                }
                catch (CoreException exception)
                {
                    errors.Add(new(exception.Code, exception.Parameter, index));
                }

                index++;
            }

            if (errors.Count > 0)
            {
                store.DiscardPending();
                return new(errors, []);
            }

            if (Codec.ComputeHash(Codec.Serialize(state)) == before)
            {
                state.NoProgress++;
                if (state.NoProgress >= 2)
                    EndTurn(state, Execution.PAUSED, "no_progress");
            }
            else
                state.NoProgress = 0;
            state.Revision++;
            store.Save(state, deliveries.Count > 0 ? "delivery" : "transition");
            return Result.Succeed(deliveries);
        }
        catch (CoreException exception)
        {
            store.DiscardPending();
            return Result.Fail(exception.Code, exception.Parameter);
        }
    }

    private static Fault? CheckContext(TaskState state, long revision, string token)
    {
        if (state.Revision != revision)
            return new(ErrorCode.REVISION_MISMATCH);
        if (state.Token != token)
            return new(ErrorCode.TOKEN_STALE);
        if (state.Execution != Execution.RUNNING)
            return new(ErrorCode.NOT_RUNNING);
        if (state.Operation == Operation.CanonMutation)
            return new(ErrorCode.AUTHORITY_DENIED);
        if (state.Unknown.Contains("OPERATION"))
            return new(ErrorCode.AUTHORITY_DENIED, "operation_unknown");
        return null;
    }

    private static Requirement Require(TaskState state, RequirementKind kind, string question, string? target = null)
    {
        var requirement = state.Requirements.FirstOrDefault(requirement => requirement.Kind == kind && requirement.Question == question
            && requirement.Target == target);
        if (requirement is not null)
            return requirement;
        requirement = new()
        {
            Kind = kind,
            Question = question,
            Target = target,
            FromHistory = IsReadingHistory(state)
        };
        state.Requirements.Add(requirement);
        return requirement;
    }

    private void Apply(TaskState state, JsonElement element, List<Delivery> deliveries)
    {
        var name = StrictJson.ReadString(element, "op");
        switch (name)
        {
            case "need_source":
                {
                    StrictJson.ValidateFields(element, "op source_id question kind scope", "op question");
                    var id = StrictJson.ReadString(element, "source_id", true);
                    var question = StrictJson.ReadString(element, "question");
                    var kindName = StrictJson.ReadString(element, "kind", true);
                    var scope = StrictJson.ReadString(element, "scope", true);
                    var kind = kindName switch
                    {
                        "" or "full" => SourceKind.FullFile,
                        "catalog" => SourceKind.IssueCatalog,
                        "closure" => SourceKind.IssueClosure,
                        _ => throw new CoreException(ErrorCode.JSON_TYPE, "kind")
                    };
                    if (id != "92" && kind != SourceKind.FullFile)
                        throw new CoreException(ErrorCode.JSON_TYPE, "kind");
                    // A scope selects part of source 92. The full file is the same text whatever scope the model names.
                    if (kind == SourceKind.FullFile)
                        scope = "";
                    if (Operations.RequiresFullFile(state.Operation) && id == "92" && kind != SourceKind.FullFile)
                        throw new CoreException(ErrorCode.FULL_FILE_REQUIRED, "92");
                    if (id is "90" or "93" && !HasPermission(state, Permission.ReadHistory))
                        throw new CoreException(ErrorCode.HISTORY_PERMISSION, id);
                    var requirement = Require(state, RequirementKind.SOURCE_NEED, question, id);
                    try
                    {
                        var requested = corpus.Read(id.Length == 0 ? "00" : id, kind, scope);
                        if (requested.Any(item => item.Role == "CURRENT_SOURCE") && id.Length > 0 && id != "00")
                        {
                            requested.InsertRange(0, corpus.Read("00"));
                            if (id != "92")
                                requested.InsertRange(1, corpus.Read("92"));
                        }

                        foreach (var source in requested)
                            Deliver(state, source, deliveries);
                        if (requirement.Status is RequirementStatus.OPEN or RequirementStatus.UNAVAILABLE)
                        {
                            requirement.Status = RequirementStatus.DELIVERED;
                            requirement.Outcome = "";
                            requirement.Reason = "";
                        }
                    }
                    catch (CoreException exception) when (exception.Code == ErrorCode.SOURCE_UNAVAILABLE)
                    {
                        if (requirement.Status != RequirementStatus.UNAVAILABLE)
                        {
                            requirement.Status = RequirementStatus.UNAVAILABLE;
                            requirement.Outcome = "";
                            requirement.Reason = exception.Parameter;
                        }
                    }

                    break;
                }

            case "need_control":
                {
                    StrictJson.ValidateFields(element, "op id reason conditions", "op id reason");
                    var id = StrictJson.ReadString(element, "id");
                    var reason = StrictJson.ReadString(element, "reason");
                    var conditions = ReadConditions(element);
                    var root = new ControlRoot(id, reason, conditions);
                    controls.ComputeClosure([root]);
                    var existing = state.ControlRoots.FindIndex(control => control.Id == id);
                    if (existing < 0)
                        state.ControlRoots.Add(root);
                    else if (Codec.ComputeHash(Codec.Serialize(state.ControlRoots[existing])) != Codec.ComputeHash(Codec.Serialize(root)))
                        state.ControlRoots[existing] = root;
                    RebuildControls(state, deliveries);
                    break;
                }

            case "declare_gap":
                {
                    StrictJson.ValidateFields(element, "op question alternatives", "op question alternatives");
                    var gap = Require(state, RequirementKind.DECISION_GAP, StrictJson.ReadString(element, "question"));
                    gap.Alternatives = StrictJson.ReadStrings(element, "alternatives");
                    gap.FromHistory |= IsReadingHistory(state);
                    break;
                }

            case "resolve":
                {
                    StrictJson.ValidateFields(element, "op requirement_id outcome reason", "op requirement_id outcome reason");
                    var requirement = state.Requirements.FirstOrDefault(requirement => requirement.Id == StrictJson.ReadString(element,
                        "requirement_id")) ?? throw new CoreException(ErrorCode.ID_UNKNOWN, "requirement_id");
                    var outcome = StrictJson.ReadString(element, "outcome");
                    if (requirement.Status == RequirementStatus.CLOSED)
                    {
                        if (requirement.Outcome == outcome && requirement.Reason == StrictJson.ReadString(element, "reason"))
                            break;
                        throw new CoreException(ErrorCode.AUTHORITY_DENIED);
                    }

                    if (requirement.Kind == RequirementKind.DECISION_GAP && outcome != "UNKNOWN_PRESERVED")
                        throw new CoreException(ErrorCode.AUTHORITY_DENIED);
                    if (requirement.Status == RequirementStatus.UNAVAILABLE && outcome != "UNAVAILABLE_ACKNOWLEDGED")
                        throw new CoreException(ErrorCode.AUTHORITY_DENIED);
                    if (requirement.Kind != RequirementKind.DECISION_GAP && requirement.Status == RequirementStatus.DELIVERED
                        && outcome != "SATISFIED")
                        throw new CoreException(ErrorCode.JSON_TYPE, "outcome");
                    if (requirement.Kind != RequirementKind.DECISION_GAP
                        && requirement.Status is RequirementStatus.OPEN or RequirementStatus.CLOSED)
                        throw new CoreException(ErrorCode.AUTHORITY_DENIED);
                    requirement.Outcome = outcome;
                    requirement.Reason = StrictJson.ReadString(element, "reason");
                    if (outcome == "SATISFIED")
                        requirement.Status = RequirementStatus.CLOSED;
                    break;
                }

            case "release":
                {
                    StrictJson.ValidateFields(element, "op kind id reason", "op kind id reason");
                    var kind = StrictJson.ReadString(element, "kind");
                    var id = StrictJson.ReadString(element, "id");
                    var reason = StrictJson.ReadString(element, "reason");
                    if (kind == "control")
                    {
                        if (state.Pins.Any(control => control.Id == id))
                            throw new CoreException(ErrorCode.PINNED_CONTROL, id);
                        if (!controls.Controls.ContainsKey(id))
                            throw new CoreException(ErrorCode.CONTROL_INVALID, id);
                        if (state.ControlRoots.RemoveAll(control => control.Id == id) == 0)
                            break;
                        state.Releases.Add(new(kind, id, reason));
                        RebuildControls(state, deliveries);
                    }
                    else if (kind == "source")
                    {
                        var evidence = state.Evidence.FirstOrDefault(evidence => evidence.Id == id && !evidence.Superseded)
                            ?? throw new CoreException(ErrorCode.ID_UNKNOWN, id);
                        if (evidence.Kind == SourceKind.Control)
                            throw new CoreException(ErrorCode.AUTHORITY_DENIED, id);
                        if (IsMandatorySource(state, evidence))
                            throw new CoreException(ErrorCode.SOURCE_REQUIRED, id);
                        if (evidence.Released)
                            break;
                        evidence.Released = true;
                        evidence.ReleaseReason = reason;
                        MarkDependentsStale(state, evidence.Id);
                        BeginEpoch(state);
                        state.Releases.Add(new(kind, id, reason));
                    }
                    else
                        throw new CoreException(ErrorCode.JSON_TYPE, "kind");
                    break;
                }

            case "upsert_claim":
                {
                    StrictJson.ValidateFields(element, "op id text status dependencies authority_assessment reconciliation", "op text status");
                    var id = StrictJson.ReadString(element, "id", true);
                    var text = StrictJson.ReadString(element, "text");
                    var statusText = StrictJson.ReadString(element, "status");
                    if (!Enum.TryParse<ClaimStatus>(statusText, false,
                        out var status) || !Enum.IsDefined(status) || status.ToString() != statusText)
                        throw new CoreException(ErrorCode.JSON_TYPE, "status");
                    if (status is ClaimStatus.ACCEPTED or ClaimStatus.DECIDED or ClaimStatus.STALE or ClaimStatus.OBSERVED or ClaimStatus.IMPLEMENTED or ClaimStatus.VERIFIED)
                        throw new CoreException(ErrorCode.AUTHORITY_DENIED, "status");
                    var dependencies = element.TryGetProperty("dependencies", out _) ? StrictJson.ReadStrings(element,
                        "dependencies") : GetImplicitDependencies(state);
                    foreach (var dependency in dependencies)
                        if (!state.Evidence.Any(evidence => evidence.Id == dependency)
                            && !state.Premises.Any(candidatePremise => candidatePremise.Id == dependency && (status == ClaimStatus.DEFERRED
                                || candidatePremise.Status is PremiseStatus.ACCEPTED or PremiseStatus.PROPOSAL)))
                            throw new CoreException(ErrorCode.DEPENDENCY_INVALID, dependency);
                    if (status != ClaimStatus.DEFERRED && !HasPermission(state,
                        Permission.ReadHistory) && state.Premises.FirstOrDefault(candidatePremise => candidatePremise.FromHistory
                            && dependencies.Contains(candidatePremise.Id)) is { } old)
                        throw new CoreException(ErrorCode.HISTORY_PERMISSION, old.Id);
                    if (status != ClaimStatus.DEFERRED)
                        foreach (var dependencyEvidence in state.Evidence.Where(evidence => dependencies.Contains(evidence.Id)))
                        {
                            if (dependencyEvidence.Released || dependencyEvidence.Superseded)
                                throw new CoreException(ErrorCode.DEPENDENCY_INVALID, dependencyEvidence.Id);
                            if (dependencyEvidence.Role == "HISTORICAL" && !HasPermission(state, Permission.ReadHistory))
                                throw new CoreException(ErrorCode.HISTORY_PERMISSION);
                            if (dependencyEvidence.Epoch != state.Epoch)
                                throw new CoreException(ErrorCode.CLAIM_INHERITED, dependencyEvidence.Id);
                        }

                    var claim = id.Length == 0 ? new Claim() : state.Claims.FirstOrDefault(candidateClaim => candidateClaim.Id == id)
                        ?? throw new CoreException(ErrorCode.ID_UNKNOWN, id);
                    var authority = StrictJson.ReadString(element, "authority_assessment", true);
                    var reconciliation = StrictJson.ReadString(element, "reconciliation", true);
                    var assessmentsUnchanged = state.Evidence.Where(evidence => dependencies.Contains(evidence.Id))
                        .All(evidence => (authority.Length == 0 || authority == evidence.AuthorityAssessment) && (reconciliation.Length == 0
                            || reconciliation == evidence.Reconciliation));
                    if (id.Length > 0 && claim.Text == text && claim.Status == status && claim.Dependencies.SequenceEqual(dependencies)
                        && !claim.Retracted && claim.ReviewedEpoch == state.Epoch && claim.ReviewedRevision >= state.LastAddition
                            && assessmentsUnchanged)
                        break;
                    claim.Text = text;
                    claim.FromHistory = IsReadingHistory(state);
                    claim.Status = status;
                    claim.Dependencies = dependencies;
                    claim.Retracted = false;
                    claim.RetractionReason = "";
                    claim.ReviewedRevision = state.Revision + 1;
                    claim.ReviewedEpoch = state.Epoch;
                    if (id.Length == 0)
                        state.Claims.Add(claim);
                    foreach (var assessedEvidence in state.Evidence.Where(evidence => dependencies.Contains(evidence.Id)))
                    {
                        if (authority.Length > 0)
                            assessedEvidence.AuthorityAssessment = authority;
                        if (reconciliation.Length > 0)
                            assessedEvidence.Reconciliation = reconciliation;
                    }

                    break;
                }

            case "retract":
                {
                    StrictJson.ValidateFields(element, "op id reason", "op id reason");
                    var id = StrictJson.ReadString(element, "id");
                    StrictJson.ReadString(element, "reason");
                    var claim = state.Claims.FirstOrDefault(candidateClaim => candidateClaim.Id == id)
                        ?? throw new CoreException(ErrorCode.ID_UNKNOWN, id);
                    claim.Retracted = true;
                    claim.FromHistory |= IsReadingHistory(state);
                    claim.RetractionReason = StrictJson.ReadString(element, "reason");
                    break;
                }

            case "propose_assumption":
            case "propose_decision":
                {
                    StrictJson.ValidateFields(element, "op text message_id scope", "op text message_id scope");
                    var message = StrictJson.ReadString(element, "message_id");
                    if (!state.Messages.Any(candidateMessage => candidateMessage.Id == message))
                        throw new CoreException(ErrorCode.ID_UNKNOWN, message);
                    var premise = new Premise
                    {
                        Text = StrictJson.ReadString(element, "text"),
                        MessageId = message,
                        Scope = StrictJson.ReadString(element, "scope"),
                        Decision = name == "propose_decision",
                        Provenance = Premise.ModelProposal,
                        FromHistory = IsReadingHistory(state),
                        Turn = state.Turn
                    };
                    if (!state.Premises.Any(candidatePremise => candidatePremise.Text == premise.Text && candidatePremise.MessageId == message
                        && candidatePremise.Scope == premise.Scope && candidatePremise.Decision == premise.Decision))
                        state.Premises.Add(premise);
                    break;
                }

            default:
                throw new CoreException(ErrorCode.OP_UNKNOWN, name);
        }
    }

    // The host rereads and redelivers retained sources after an epoch change without individual model requests.
    // The model must still review inherited claims.
    public Result RedeliverSources(string id)
    {
        if (store.ReadOnly)
            return Result.Fail(ErrorCode.READ_ONLY);
        store.DiscardPending();
        try
        {
            var state = store.Get(id);
            var deliveries = new List<Delivery>();
            var before = Codec.ComputeHash(Codec.Serialize(state));
            if (state.Execution != Execution.RUNNING)
                return Result.Fail(ErrorCode.NOT_RUNNING);
            MergeDuplicateFiles(state);
            RebuildControls(state, deliveries);
            foreach (var evidence in state.Evidence.Where(evidence => evidence.Kind != SourceKind.Control && !evidence.Released
                && !evidence.Superseded && evidence.Epoch != state.Epoch).ToArray())
            {
                if (evidence.Role == "HISTORICAL" && !HasPermission(state, Permission.ReadHistory))
                    continue;
                try
                {
                    foreach (var source in corpus.Read(evidence.SourceId, evidence.Kind, evidence.Scope))
                        Deliver(state, source, deliveries);
                }
                catch (CoreException exception) when (exception.Code != ErrorCode.BUDGET_EXCEEDED)
                {
                    evidence.Stale = true;
                    MarkDependentsStale(state, evidence.Id);
                    var warning = "redelivery_failed:" + evidence.SourceId + ":" + exception.Code;
                    if (!state.Warnings.Contains(warning))
                        state.Warnings.Add(warning);
                }
            }

            if (Codec.ComputeHash(Codec.Serialize(state)) == before)
                return Result.Succeed();
            state.Revision++;
            store.Save(state, "delivery");
            return Result.Succeed(deliveries);
        }
        catch (CoreException exception)
        {
            store.DiscardPending();
            return Result.Fail(exception.Code, exception.Parameter);
        }
    }

    // Tasks stored by earlier versions can hold the same full file twice. The text is identical, so conclusions stay reviewed.
    private static void MergeDuplicateFiles(TaskState state)
    {
        foreach (var group in state.Evidence.Where(evidence => evidence.Kind == SourceKind.FullFile && evidence.SourceId == "92"
            && !evidence.Released && !evidence.Superseded).GroupBy(evidence => evidence.ContentHash).ToArray())
        {
            var kept = group.First();
            kept.Scope = "";
            foreach (var duplicate in group.Skip(1))
            {
                duplicate.Superseded = true;
                kept.Epoch = Math.Max(kept.Epoch, duplicate.Epoch);
                foreach (var dependencies in state.Claims.Select(claim => claim.Dependencies).Concat(state.Answers.Select(answer => answer.Dependencies)))
                    if (dependencies.Remove(duplicate.Id) && !dependencies.Contains(kept.Id))
                        dependencies.Add(kept.Id);
            }
        }
    }

    private static Dictionary<string, string> ReadConditions(JsonElement element)
    {
        var conditions = new Dictionary<string, string>();
        if (element.TryGetProperty("conditions", out var operation))
        {
            if (operation.ValueKind != JsonValueKind.Object)
                throw new CoreException(ErrorCode.JSON_TYPE, "conditions");
            foreach (var property in operation.EnumerateObject())
            {
                if (property.Value.ValueKind != JsonValueKind.String)
                    throw new CoreException(ErrorCode.JSON_TYPE, property.Name);
                conditions.Add(property.Name, property.Value.GetString()!);
            }
        }

        return conditions;
    }

    private void RebuildControls(TaskState state, List<Delivery> deliveries)
    {
        var old = state.ActiveControls;
        state.ActiveControls = controls.ComputeClosure(state.ControlRoots.Concat(state.Pins));
        foreach (var removed in old.Except(state.ActiveControls))
            foreach (var evidence in state.Evidence.Where(evidence => evidence.Kind == SourceKind.Control && evidence.SourceId == removed
                && !evidence.Superseded))
            {
                evidence.Released = true;
                MarkDependentsStale(state, evidence.Id);
            }

        foreach (var id in state.ActiveControls)
        {
            var bytes = controls.ReadPayload(id);
            Deliver(state, new(id, "", SourceKind.Control, "control", "CONTROL_V1", "CONTROL", bytes, Codec.Utf8.GetString(bytes)),
                deliveries);
        }
    }

    private void Deliver(TaskState state, SourceRead source, List<Delivery> deliveries)
    {
        if (source.Id == "00")
        {
            var modules = corpus.ReadCatalog().Modules;
            foreach (var module in modules.Values)
                if (!state.ModuleHeaders.ContainsKey(module.Id))
                    state.ModuleHeaders[module.Id] = module.HeaderHash;
        }

        foreach (var requirement in state.Requirements.Where(requirement => requirement.Status == RequirementStatus.UNAVAILABLE
            && requirement.Target == source.Id))
        {
            requirement.Status = RequirementStatus.DELIVERED;
            requirement.Outcome = "";
            requirement.Reason = "";
        }

        var sourceHash = Codec.ComputeHash(source.Bytes);
        var contentBytes = source.Kind == SourceKind.FullFile ? source.Bytes : Codec.Utf8.GetBytes(source.Text);
        var contentHash = Codec.ComputeHash(contentBytes);
        foreach (var older in state.Evidence.Where(evidence => evidence.SourceId == source.Id && evidence.Path == source.Path
            && !evidence.Superseded && evidence.SourceHash != sourceHash))
        {
            older.Superseded = true;
            MarkDependentsStale(state, older.Id);
        }

        var same = state.Evidence.LastOrDefault(evidence => evidence.SourceId == source.Id && evidence.Kind == source.Kind
            && evidence.Scope == source.Scope && evidence.Contract == source.Contract && !evidence.Superseded);
        if (same is not null && !same.Released && same.SourceHash == sourceHash && same.ContentHash == contentHash)
        {
            if (same.Epoch == state.Epoch)
                return;
            same.Epoch = state.Epoch;
            same.Stale = false;
            state.Token = Identifiers.Create();
            deliveries.Add(new(same.Id, source.Kind == SourceKind.FullFile ? Codec.Utf8.GetString(source.Bytes) : source.Text, contentHash,
                state.Token));
        }
        else
        {
            if (same is not null)
            {
                same.Superseded = true;
                MarkDependentsStale(state, same.Id);
            }

            var evidence = new Evidence
            {
                SourceId = source.Id,
                Path = source.Path,
                Kind = source.Kind,
                Scope = source.Scope,
                Contract = source.Contract,
                SourceHash = sourceHash,
                ContentHash = store.Put(contentBytes),
                Role = source.Role,
                Epoch = state.Epoch
            };
            state.Evidence.Add(evidence);
            state.Token = Identifiers.Create();
            RecordContextAddition(state);
            deliveries.Add(new(evidence.Id, source.Kind == SourceKind.FullFile ? Codec.Utf8.GetString(source.Bytes) : source.Text,
                evidence.ContentHash, state.Token));
        }

        if (state.Evidence.Where(evidence => !evidence.Released && !evidence.Superseded
            && evidence.Epoch == state.Epoch).Sum(evidence => store.ReadBlob(evidence.ContentHash).Length)
                + state.Messages.Sum(message => store.ReadBlob(message.ContentHash).Length) + Codec.Serialize(state).Length
                    + Codec.Serialize(controls.Controls).Length > budget)
            throw new CoreException(ErrorCode.BUDGET_EXCEEDED);
    }

    private static bool IsMandatorySource(TaskState state, Evidence evidence)
    {
        if (evidence.SourceId is not ("00" or "92"))
            return false;
        return Operations.RequiresCurrent(state.Operation) || state.Evidence.Any(evidence => !evidence.Released && !evidence.Superseded
            && evidence.Role == "CURRENT_SOURCE" && evidence.SourceId is not ("00" or "92"));
    }

    private void WarnChangedHeaders(TaskState state)
    {
        if (state.ModuleHeaders.Count == 0)
            return;
        try
        {
            foreach (var module in corpus.ReadCatalog().Modules.Values)
                if (state.ModuleHeaders.TryGetValue(module.Id,
                    out var hash) && hash != module.HeaderHash && !state.Evidence.Any(evidence => evidence.SourceId == module.Id
                        && !evidence.Superseded))
                {
                    var warning = "module_header_changed:" + module.Id;
                    if (!state.Warnings.Contains(warning))
                        state.Warnings.Add(warning);
                }
        }
        catch (CoreException exception)
        {
            state.Warnings.Add("module_catalog_unavailable:" + exception.Code);
        }
    }
}
