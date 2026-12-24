namespace Fth.Core;

public sealed partial class TaskHost
{
    public (string TaskId, Result Result) CreateFromHandoff(string userRequest, string text)
    {
        // Commit the user request before parsing the imported artifact.
        var id = CreateTask(userRequest);
        var result = ApplyUserChange(id, "handoff", state =>
        {
            var parsed = Handoff.Parse(text);
            state.ImportedInformation = parsed.Fields.ToDictionary();
            string ReadValue(string key) => parsed.Fields[key];
            state.Stage = ReadValue("CURRENT STAGE");
            state.Scope = ReadValue("ACTIVE SCOPE");
            state.Objective = ReadValue("CURRENT OBJECTIVE");
            state.OutOfScope = ReadValue("OUT OF SCOPE");
            state.StopCondition = ReadValue("STOP CONDITION");
            state.Unknown = parsed.Fields.Where(premise => premise.Value == "UNKNOWN").Select(premise => premise.Key).ToList();
            state.Unknown.Add("OPERATION");
            var message = new UserMessage(Identifiers.Create(), store.PutText(text));
            state.Messages.Add(message);
            foreach (var (key, decision) in new[]{ ("SETTLED DECISIONS", true), ("ACTIVE ASSUMPTIONS", false) })
                if (ReadValue(key) != "UNKNOWN")
                    foreach (var line in ReadValue(key).Split('\n', StringSplitOptions.RemoveEmptyEntries))
                        state.Premises.Add(new() { Text = line, Decision = decision, Scope = state.Scope, MessageId = message.Id });
            if (ReadValue("UNRESOLVED") != "UNKNOWN")
                foreach (var line in ReadValue("UNRESOLVED").Split('\n', StringSplitOptions.RemoveEmptyEntries))
                    Require(state, RequirementKind.DECISION_GAP, line);
            if (ReadValue("ACTIVE CONTROLS") != "UNKNOWN")
                foreach (var line in ReadValue("ACTIVE CONTROLS").Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    var control = line.Trim().TrimStart('-', ' ');
                    if (controls.Controls.ContainsKey(control))
                        state.ControlRoots.Add(new(control, "Inherited from handoff; the host verifies the current payload.", []));
                    else
                        state.Warnings.Add("handoff_control_unknown:" + control);
                }

            RebuildControls(state, []);
            state.Grants.Clear();
        });
        return (id, result);
    }

    public Result ImportHandoff(string id, string text) => ApplyUserChange(id, "handoff", state =>
    {
        var parsed = Handoff.Parse(text);
        var reconciled = Handoff.Reconcile(parsed, state);
        // Store as information only; do not change stage, authority, decisions, or verification.
        state.ImportedInformation = parsed.Fields.ToDictionary();
        state.Unknown = reconciled.Fields.Where(premise => premise.Value == "UNKNOWN").Select(premise => premise.Key).ToList();
        state.Warnings.AddRange(reconciled.Conflicts.Select(item => "handoff_conflict:" + item));
    });
}
