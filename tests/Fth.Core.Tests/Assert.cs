using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Fth.Core;

namespace Fth.Core.Tests;

internal static class Assert
{
    internal static void IsTrue(bool condition, string message = "Condition failed")
    {
        if (!condition)
            throw new Exception(message);
    }

    internal static void AreEqual<TValue>(TValue expected, TValue actual)
    {
        if (!EqualityComparer<TValue>.Default.Equals(expected, actual))
            throw new Exception($"Expected {expected}; received {actual}");
    }

    internal static void Succeed(Result result)
    {
        if (!result.IsSuccess)
            throw new Exception("Expected success; received " + string.Join(',',
                result.Errors.Select(element => element.Code + ":" + element.Parameter)));
    }

    internal static void RejectWithoutMutation(Fixture fixture, Func<Result> call, ErrorCode code, int? index = null)
    {
        var before = Codec.ComputeHash(Codec.Serialize(fixture.State));
        var result = call();
        IsTrue(!result.IsSuccess, "Expected rejection: " + code);
        IsTrue(result.Errors.Any(item => item.Code == code && (index is null || item.OperationIndex == index)),
            "Unexpected error code: " + string.Join(',', result.Errors.Select(element => element.Code)));
        AreEqual(before, Codec.ComputeHash(Codec.Serialize(fixture.State)));
    }

    internal static void ThrowCoreError(Action action, ErrorCode code)
    {
        try
        {
            action();
        }
        catch (CoreException exception)
        {
            AreEqual(code, exception.Code);
            return;
        }

        throw new Exception("Missing error " + code);
    }
}
