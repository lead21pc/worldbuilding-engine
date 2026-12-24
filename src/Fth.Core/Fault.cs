using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Fth.Core;

public sealed record Fault(ErrorCode Code, string Parameter = "",
    [property: System.Text.Json.Serialization.JsonPropertyName("OpIndex")] int OperationIndex = -1);
