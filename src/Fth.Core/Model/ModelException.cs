namespace Fth.Core;

public sealed class ModelException(ModelError error, string detail = "") : Exception(error + (detail.Length > 0 ? ": " + detail : ""))
{
    public ModelError Error { get; } = error;

    public string Detail { get; } = detail;
}
