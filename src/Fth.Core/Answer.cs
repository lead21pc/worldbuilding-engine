using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Fth.Core;

public sealed record Answer(string Id, string ContentHash, List<string> OpenRequirements, List<string> Dependencies,
    Verification Mechanical, Verification Semantic, Verification Live, string StopAt, bool InputsChanged = false,
    string AfterMessage = "");
