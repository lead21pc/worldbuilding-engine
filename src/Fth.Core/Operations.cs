namespace Fth.Core;

internal static class Operations
{
    internal static bool RequiresCurrent(
        Operation operation) => operation is Operation.VerifiedCurrentLore or Operation.FormalAudit or Operation.ControlledAuthoringApply;

    internal static bool RequiresFullFile(Operation operation) => operation is Operation.FormalAudit or Operation.ControlledAuthoringApply;

    internal static bool RequiresControlReason(TaskState state) => state.Operation switch
    {
        Operation.Discussion or Operation.CanonMutation => false,
        Operation.SeedExtraction or Operation.PrimitiveDecomposition => state.Evidence.Any(evidence => !evidence.Released
            && !evidence.Superseded && evidence.Role == "CURRENT_SOURCE"),
        _ => true
    };

    internal static string GetStopCondition(Operation operation) => operation switch
    {
        Operation.SeedExtraction => "SEED",
        Operation.PrimitiveDecomposition => "PRIMITIVES",
        Operation.FormalAudit => "FINDINGS",
        Operation.ControlledAuthoringApply => "ACCEPTED_RESULT",
        Operation.CandidateComparison or Operation.Localization or Operation.ImplementationProposal or Operation.Simulation => "PROPOSAL",
        _ => "ANSWER"
    };
}
