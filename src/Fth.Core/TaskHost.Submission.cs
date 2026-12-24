namespace Fth.Core;

public sealed partial class TaskHost
{
    public Result Submit(string id, string json)
    {
        if (store.ReadOnly)
            return Result.Fail(ErrorCode.READ_ONLY);
        store.DiscardPending();
        try
        {
            using var document = StrictJson.Parse(json);
            var element = document.RootElement;
            StrictJson.ValidateFields(element, "revision context_token answer open_requirements no_control_reason",
                "revision context_token answer open_requirements");
            var state = store.Get(id);
            var context = CheckContext(state, StrictJson.ReadLong(element, "revision"), StrictJson.ReadString(element, "context_token"));
            if (context is not null)
                return new([context], []);
            var answer = StrictJson.ReadString(element, "answer");
            var declared = StrictJson.ReadStrings(element, "open_requirements");
            WarnChangedHeaders(state);
            var reason = StrictJson.ReadString(element, "no_control_reason", true).Trim();
            var open = state.Requirements.Where(requirement => requirement.Status != RequirementStatus.CLOSED).ToList();
            if (!declared.ToHashSet().SetEquals(open.Select(requirement => requirement.Id)))
                return Result.Fail(ErrorCode.OPEN_REQUIREMENTS_MISMATCH);
            if (open.Any(requirement => requirement.Outcome is not ("UNKNOWN_PRESERVED" or "UNAVAILABLE_ACKNOWLEDGED")) || open.Count > 0
                && state.Operation == Operation.ControlledAuthoringApply)
                return Result.Fail(ErrorCode.REQUIREMENTS_OPEN);
            var needed = state.Evidence.Where(evidence => !evidence.Superseded && (evidence.Epoch == state.Epoch
                || GetActiveClaims(state).Any(claim => claim.Dependencies.Contains(evidence.Id)))).ToArray();
            foreach (var evidence in needed)
            {
                if (evidence.Released && !GetActiveClaims(state).Any(claim => claim.Dependencies.Contains(evidence.Id)))
                    continue;
                if (evidence.Kind == SourceKind.Control)
                    continue;
                try
                {
                    if (corpus.ComputeCurrentHash(evidence.Path) != evidence.SourceHash)
                        return Result.Fail(ErrorCode.FRESHNESS, evidence.SourceId);
                }
                catch (CoreException)
                {
                    return Result.Fail(ErrorCode.FRESHNESS, evidence.SourceId);
                }
            }

            var active = state.Evidence.Where(evidence => !evidence.Superseded && !evidence.Released
                && evidence.Epoch == state.Epoch).ToList();
            if (Operations.RequiresCurrent(state.Operation))
            {
                foreach (var source in new[]{ "00", "92" })
                    if (!active.Any(evidence => evidence.SourceId == source && evidence.Kind == SourceKind.FullFile))
                        return Result.Fail(ErrorCode.SOURCE_REQUIRED, source);
                if (!active.Any(evidence => evidence.Role == "CURRENT_SOURCE" && evidence.SourceId is not ("00" or "92")))
                    return Result.Fail(ErrorCode.SOURCE_REQUIRED, "current");
            }

            if (Operations.RequiresFullFile(state.Operation)
                && active.Any(evidence => evidence.Kind is SourceKind.IssueCatalog or SourceKind.IssueClosure)
                    && !active.Any(evidence => evidence.SourceId == "92" && evidence.Kind == SourceKind.FullFile))
                return Result.Fail(ErrorCode.FULL_FILE_REQUIRED, "92");
            foreach (var claim in GetActiveClaims(state))
            {
                if (claim.Status == ClaimStatus.STALE || claim.ReviewedRevision < state.LastAddition)
                    return Result.Fail(ErrorCode.CLAIM_STALE, claim.Id);
                if (claim.ReviewedEpoch != state.Epoch
                    || claim.Dependencies.Any(dependency => state.Evidence.Any(evidence => evidence.Id == dependency
                        && (evidence.Epoch != state.Epoch || evidence.Released || evidence.Superseded))))
                    return Result.Fail(ErrorCode.CLAIM_INHERITED, claim.Id);
                if (claim.Dependencies.Any(dependency => state.Evidence.Any(evidence => evidence.Id == dependency
                    && evidence.Role == "HISTORICAL")) && !HasPermission(state, Permission.ReadHistory))
                    return Result.Fail(ErrorCode.HISTORY_PERMISSION, claim.Id);
            }

            // Authoring is blocked by every pending proposal, regardless of declared dependencies.
            // Discussion labels declared premises and proposals introduced by the model in this turn.
            var pending = state.Premises.Where(premise => premise.Status == PremiseStatus.PROPOSAL
                && (state.Operation == Operation.ControlledAuthoringApply || premise.Provenance == Premise.ModelProposal
                    && premise.Turn == state.Turn
                        || GetActiveClaims(state).Any(claim => claim.Dependencies.Contains(premise.Id)))).ToArray();
            if (pending.Length > 0 && state.Operation == Operation.ControlledAuthoringApply)
                return Result.Fail(ErrorCode.PREMISE_PENDING, pending[0].Id);
            if (Operations.RequiresControlReason(state) && state.ActiveControls.Count == 0 && reason.Length == 0)
                return Result.Fail(ErrorCode.CONTROL_REASON_REQUIRED);
            foreach (var control in state.ActiveControls)
                if (!active.Any(evidence => evidence.Kind == SourceKind.Control && evidence.SourceId == control))
                    return Result.Fail(ErrorCode.CLAIM_INHERITED, control);
            // The host must not copy history-derived text into answers after permission expires.
            var shown = Codec.Clone(state);
            if (!HasPermission(state, Permission.ReadHistory) && state.Evidence.Any(evidence => evidence.Role == "HISTORICAL"))
                MaskHistory(shown, UserText.HistoryMask);
            // The host appends open requirements instead of relying on model-generated warnings.
            if (open.Count > 0)
                answer += UserText.OpenRequirementsHeading + string.Join('\n',
                    shown.Requirements.Where(requirement => requirement.Status != RequirementStatus.CLOSED)
                        .Select(requirement => $"- {requirement.Question} ({UserText.DescribeOutcome(requirement)}) {requirement.Reason}".TrimEnd()));
            if (pending.Length > 0)
                answer += UserText.PendingPremisesHeading + string.Join('\n',
                    shown.Premises.Where(premise => pending.Any(pendingPremise => pendingPremise.Id == premise.Id))
                        .Select(premise => $"- [{premise.Provenance}] {premise.Text}"));
            var dependencies = active.Select(evidence => evidence.Id).Concat(GetActiveClaims(state).SelectMany(claim => claim.Dependencies))
                .Concat(IsReadingHistory(state) ? state.Evidence.Where(evidence => evidence.Role == "HISTORICAL")
                    .Select(evidence => evidence.Id) : []).Distinct().ToList();
            state.Answers.Add(new(Identifiers.Create(), store.PutText(answer), open.Select(requirement => requirement.Id).ToList(),
                dependencies, Verification.NOT_RUN, Verification.NOT_RUN, Verification.NOT_RUN,
                    Operations.GetStopCondition(state.Operation), AfterMessage: state.Messages[^1].Id));
            EndTurn(state, Execution.DONE);
            state.Revision++;
            store.Save(state, "submit");
            return Result.Succeed();
        }
        catch (CoreException exception)
        {
            store.DiscardPending();
            return Result.Fail(exception.Code, exception.Parameter);
        }
    }

    public Result EndModelCall(string id, bool budgetExhausted = false)
    {
        return ApplyUserChange(id, "call_end", state =>
        {
            if (state.Execution != Execution.RUNNING)
                throw new CoreException(ErrorCode.NOT_RUNNING);
            var open = state.Requirements.Where(requirement => requirement.Status != RequirementStatus.CLOSED).ToArray();
            if (budgetExhausted)
                EndTurn(state, Execution.PAUSED, "budget");
            else if (open.Length > 0 && open.All(requirement => requirement.Kind == RequirementKind.DECISION_GAP))
                EndTurn(state, Execution.WAITING_USER);
            else
            {
                state.NoProgress++;
                if (state.NoProgress >= 2)
                    EndTurn(state, Execution.PAUSED, "no_progress");
            }
        });
    }
}
