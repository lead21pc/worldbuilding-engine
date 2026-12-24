namespace Fth.Core;

internal static class ModelProtocol
{
    internal static string Instructions { get; } = Read("Instructions.md");

    internal static string ReplySchema { get; } = Read("ReplySchema.json");

    private static string Read(string name)
    {
        using var stream = typeof(ModelProtocol).Assembly.GetManifestResourceStream("Fth.Core.Model." + name)!;
        using var reader = new StreamReader(stream, Codec.Utf8);
        return reader.ReadToEnd();
    }
}
