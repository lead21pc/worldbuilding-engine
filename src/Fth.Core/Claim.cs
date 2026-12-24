using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Fth.Core;

public sealed class Claim
{
    public string Id { get; set; } = Identifiers.Create();

    public string Text { get; set; } = "";

    public ClaimStatus Status { get; set; }

    public List<string> Dependencies { get; set; } = [];

    public long ReviewedRevision { get; set; }

    public int ReviewedEpoch { get; set; }

    public bool Retracted { get; set; }

    public string RetractionReason { get; set; } = "";
    // Mask model text written with history in context after permission expires, regardless of declared dependencies.
    public bool FromHistory { get; set; }
}
