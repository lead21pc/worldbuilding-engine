using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Fth.Core;

public sealed class Premise
{
    public bool FromHistory { get; set; }

    public int Turn { get; set; }

    public string Id { get; set; } = Identifiers.Create();

    public string Text { get; set; } = "";

    public string MessageId { get; set; } = "";

    public string Scope { get; set; } = "";

    public bool Decision { get; set; }
    // Only user actions or the cue can set canon; the model has no canon mutation path.
    public bool Canon { get; set; }

    public string Provenance { get; set; } = UserProvided;

    public const string UserProvided = "user provided";

    public const string ModelProposal = "model proposal";

    public PremiseStatus Status { get; set; } = PremiseStatus.PROPOSAL;

    public string? SupersededBy { get; set; }
}
