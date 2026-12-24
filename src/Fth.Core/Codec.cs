using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Fth.Core;

internal static class Codec
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        Converters =
        {
            new JsonStringEnumConverter()
        }
    };
    // Preserve accented text in the model projection instead of escaping it as \uXXXX.
    internal static readonly JsonSerializerOptions Readable = new(Json)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    internal static readonly UTF8Encoding Utf8 = new(false, true);

    internal static byte[] Serialize<TValue>(TValue value) => JsonSerializer.SerializeToUtf8Bytes(value, Json);

    internal static TValue Deserialize<TValue>(byte[] bytes) => JsonSerializer.Deserialize<TValue>(bytes,
        Json) ?? throw new CoreException(ErrorCode.STORE_CORRUPT);

    internal static string ComputeHash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    internal static TValue Clone<TValue>(TValue value) => Deserialize<TValue>(Serialize(value));
}
