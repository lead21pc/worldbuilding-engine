using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Fth.Core;

public sealed record ControlRoot(string Id, string Reason, Dictionary<string, string> Conditions);
