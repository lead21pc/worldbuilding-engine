using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Fth.Core;

public sealed class Evidence
{
    public string Id { get; set; } = Identifiers.Create();

    public string SourceId { get; set; } = "";

    public string Path { get; set; } = "";

    public SourceKind Kind { get; set; }

    public string Scope { get; set; } = "";

    public string Contract { get; set; } = "";

    public string SourceHash { get; set; } = "";

    public string ContentHash { get; set; } = "";

    public string Role { get; set; } = "CURRENT_SOURCE";

    public string AuthorityAssessment { get; set; } = "UNKNOWN";

    public string Reconciliation { get; set; } = "UNKNOWN";

    public int Epoch { get; set; }

    public bool Released { get; set; }

    public bool Superseded { get; set; }

    public bool Stale { get; set; }

    public string ReleaseReason { get; set; } = "";
}
