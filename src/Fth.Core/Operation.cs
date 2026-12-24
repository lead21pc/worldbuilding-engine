using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Fth.Core;

public enum Operation
{
    Discussion,
    SeedExtraction,
    PrimitiveDecomposition,
    VerifiedCurrentLore,
    FormalAudit,
    CandidateComparison,
    Localization,
    ImplementationProposal,
    Simulation,
    ControlledAuthoringApply,
    CanonMutation
}
