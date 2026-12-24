using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Fth.Core;

public sealed class CoreException(ErrorCode code, string parameter = "") : Exception(code.ToString())
{
    public ErrorCode Code { get; } = code;

    public string Parameter { get; } = parameter;
}
