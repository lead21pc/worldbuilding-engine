using System.Text.Json;

namespace Fth.Core;

public sealed record ControlDescriptor(string Id, string PayloadReference, string PayloadHash, IReadOnlyList<string> HardRequires,
    IReadOnlyList<ConditionalControl> ConditionalRequires,
    string IncludeTrigger = "", string ExcludeTrigger = "");
