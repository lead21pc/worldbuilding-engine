using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Fth.Core;

public sealed record Result(IReadOnlyList<Fault> Errors, IReadOnlyList<Delivery> Deliveries)
{
    [System.Text.Json.Serialization.JsonPropertyName("Ok")]
    public bool IsSuccess => Errors.Count == 0;

    internal static Result Fail(ErrorCode code, string parameter = "", int index = -1) => new([new(code, parameter, index)], []);

    internal static Result Succeed(IReadOnlyList<Delivery>? deliveries = null) => new([], deliveries ?? []);
}
