using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Fth.Core;

public enum ClaimStatus
{
    SUPPORTED,
    PROPOSAL,
    ALTERNATIVE,
    HYPOTHETICAL,
    UNKNOWN,
    DEFERRED,
    CONFLICTED,
    DECIDED,
    ACCEPTED,
    STALE,
    OBSERVED,
    IMPLEMENTED,
    VERIFIED
}
