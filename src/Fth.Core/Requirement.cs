using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Fth.Core;

public sealed class Requirement
{
    public string Id { get; set; } = Identifiers.Create();

    public RequirementKind Kind { get; set; }

    public string Question { get; set; } = "";

    public string? Target { get; set; }

    public List<string> Alternatives { get; set; } = [];

    public RequirementStatus Status { get; set; }

    public string Outcome { get; set; } = "";

    public string Reason { get; set; } = "";

    public bool FromHistory { get; set; }
}
