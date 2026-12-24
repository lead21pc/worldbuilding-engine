using System.Text;

namespace Fth.Core;

public static class Handoff
{
    private static readonly string[] fields = ["TASK ID", "TARGET", "CURRENT STAGE", "CURRENT OBJECTIVE", "ACTIVE SCOPE", "OUT OF SCOPE",
        "SETTLED DECISIONS", "CURRENT STATE", "OBSERVED EVIDENCE", "SUPPORTED BUT NOT VERIFIED", "ACTIVE ASSUMPTIONS", "ACTIVE CONTROLS",
            "UNRESOLVED", "BLOCKERS", "STALE / SUPERSEDED", "IMPLEMENTATION STATUS", "VERIFICATION STATUS", "AUTHORITY",
                "NEXT AUTHORIZED ACTION", "STOP CONDITION", "IMPORTANT PRESERVATION"];

    public static string Export(TaskStore store, string id)
    {
        var state = store.Get(id);
        var values = new Dictionary<string, string>
        {
            ["TASK ID"] = state.Id,
            ["TARGET"] = "FTH",
            ["CURRENT STAGE"] = state.Stage,
            ["CURRENT OBJECTIVE"] = state.Objective,
            ["ACTIVE SCOPE"] = state.Scope,
            ["OUT OF SCOPE"] = state.OutOfScope,
            ["SETTLED DECISIONS"] = string.Join('\n',
                state.Premises.Where(premise => premise.Decision && premise.Status == PremiseStatus.ACCEPTED).Select(premise => premise.Id
                    + " " + premise.Text)),
            ["CURRENT STATE"] = state.Execution + "; revision=" + state.Revision + "; epoch=" + state.Epoch,
            ["OBSERVED EVIDENCE"] = string.Join('\n',
                state.Evidence.Select(evidence => evidence.Id + " " + evidence.SourceId + " " + evidence.SourceHash + " "
                    + evidence.ContentHash + " " + evidence.Role)),
            ["SUPPORTED BUT NOT VERIFIED"] = string.Join('\n',
                state.Claims.Where(claim => !claim.Retracted).Select(claim => claim.Id + " " + claim.Status + " " + claim.Text)),
            ["ACTIVE ASSUMPTIONS"] = string.Join('\n',
                state.Premises.Where(premise => !premise.Decision
                    && premise.Status is PremiseStatus.PROPOSAL or PremiseStatus.ACCEPTED).Select(premise => premise.Id + " "
                        + premise.Status + " " + premise.Text)),
            ["ACTIVE CONTROLS"] = string.Join('\n', state.ActiveControls),
            ["UNRESOLVED"] = string.Join('\n',
                state.Requirements.Where(requirement => requirement.Status != RequirementStatus.CLOSED)
                    .Select(requirement => requirement.Id + " " + requirement.Question + " " + requirement.Outcome)),
            ["STALE / SUPERSEDED"] = string.Join('\n',
                state.Claims.Where(claim => claim.Status == ClaimStatus.STALE).Select(claim => claim.Id)),
            ["IMPLEMENTATION STATUS"] = "attempted: UNKNOWN\ncompleted: UNKNOWN\nnot started: UNKNOWN",
            ["VERIFICATION STATUS"] = state.Answers.Count == 0 ? "mechanical: NOT_RUN\nsemantic: NOT_RUN\nlive: NOT_RUN\nnot run: UNKNOWN" : string.Join('\n', state.Answers.Select(answer => answer.Id + " mechanical: " + answer.Mechanical + "; semantic: " + answer.Semantic + "; live: " + answer.Live)),
            ["AUTHORITY"] = ("may inspect: UNKNOWN\nmay design: UNKNOWN\nmay edit: UNKNOWN\nmay implement: UNKNOWN\n"
                + "may stage: UNKNOWN\nmay commit: UNKNOWN\nmay push: UNKNOWN\nmay change canon: UNKNOWN\n"
                    + "Turn permission information: ") + string.Join(',', state.Grants.Select(g => g.Permission)),
            ["STOP CONDITION"] = state.StopCondition,
            ["IMPORTANT PRESERVATION"] = "Decisions are task-local; transferring state does not transfer authority."
        };
        var builder = new StringBuilder("FTH CONTINUATION HANDOFF\n\n");
        foreach (var field in fields)
            builder.Append(field).Append(":\n").Append(string.IsNullOrWhiteSpace(values
                .GetValueOrDefault(field)) ? "UNKNOWN" : values[field]).Append("\n\n");
        return builder.ToString();
    }

    public static RecoveryView Parse(string text)
    {
        if (!text.StartsWith("FTH CONTINUATION HANDOFF\n", StringComparison.Ordinal) && !text.StartsWith("FTH CONTINUATION HANDOFF\r\n",
            StringComparison.Ordinal))
            throw new CoreException(ErrorCode.HANDOFF_INVALID);
        var values = fields.ToDictionary(field => field, _ => "UNKNOWN");
        var seen = new HashSet<string>();
        string? key = null;
        var lines = new List<string>();
        void Flush()
        {
            if (key is not null)
                values[key] = string.IsNullOrWhiteSpace(string.Join('\n', lines)) ? "UNKNOWN" : string.Join('\n', lines).Trim();
            lines.Clear();
        }

        foreach (var line in text.Replace("\r\n", "\n").Split('\n').Skip(1))
        {
            var heading = fields.FirstOrDefault(field => line == field + ":");
            if (heading is not null)
            {
                Flush();
                if (!seen.Add(heading))
                    throw new CoreException(ErrorCode.HANDOFF_INVALID, heading);
                key = heading;
            }
            else if (key is not null)
                lines.Add(line);
        }

        Flush();
        return new(values, []);
    }

    public static RecoveryView Reconcile(RecoveryView imported, TaskState current)
    {
        var fields = imported.Fields.ToDictionary();
        var conflicts = new List<string>();
        foreach (var (key, actual) in new[]
        {
            ("TASK ID", current.Id),
            ("CURRENT STAGE", current.Stage),
            ("CURRENT OBJECTIVE", current.Objective),
            ("ACTIVE SCOPE", current.Scope),
            ("STOP CONDITION", current.StopCondition)
        })
        {
            if (fields[key] != "UNKNOWN" && fields[key] != actual)
                conflicts.Add(key);
            fields[key] = actual;
        }

        fields["CURRENT STATE"] = current.Execution + "; revision=" + current.Revision + "; epoch=" + current.Epoch;
        if (current.ActiveControls.Count > 0)
            fields["ACTIVE CONTROLS"] = string.Join('\n', current.ActiveControls);
        return new(fields, conflicts, ["TASK ID", "CURRENT STAGE", "CURRENT OBJECTIVE", "ACTIVE SCOPE", "STOP CONDITION", "CURRENT STATE"]);
    }

    public static string CreateRecoveryReport(RecoveryView view) => ("RECOVERED CURRENT STATE\n\nRECOVERY BASIS:\n"
        + "Handoff; reconciled with directly observed state when available.\n\n") + "CURRENT STAGE:\n" + view.Fields["CURRENT STAGE"]
            + "\n\nCURRENT OBJECTIVE:\n" + view.Fields["CURRENT OBJECTIVE"] + "\n\nOBSERVED:\n"
                + (view.ObservedFields is { Count: > 0 } ? string.Join('\n',
                    view.ObservedFields.Select(k => k + ": " + view.Fields[k])) : "UNKNOWN")
                        + ("\n\nINFERRED:\nUNKNOWN\n\nSETTLED / SUPPORTED DECISIONS:\n"
                            + "Information from the artifact; it does not activate itself:\n") + view.Fields["SETTLED DECISIONS"]
                                + "\n\nUNKNOWN:\n" + string.Join('\n',
                                    view.Fields.Where(premise => premise.Value == "UNKNOWN").Select(premise => premise.Key))
                                        + "\n\nAUTHORITY:\nUNKNOWN\n\nNEXT SAFE / AUTHORIZED ACTION:\nUNKNOWN\n\nSTALE HANDOFF CLAIMS:\n"
                                            + string.Join('\n', view.Conflicts) + "\n";
}
