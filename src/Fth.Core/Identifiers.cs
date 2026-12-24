using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Fth.Core;

internal static class Identifiers
{
    internal static string Create() => Guid.NewGuid().ToString("N");
}
