using System.Text.Json.Nodes;

namespace Fth.Core.Tests;

/// <summary>Checks and maintains the built-in control files described in docs/controls.md.</summary>
internal static class ControlFiles
{
    private const string HashHelp = "Run: dotnet run --project tests/Fth.Core.Tests -c Release -- --update-control-hashes";

    private static readonly string[] sections = ["## Purpose", "## Keep apart", "## Rules", "## Check before you answer", "## Stop when"];

    private static string FindFolder() => Path.Combine(ConventionsTests.FindApplicationRoot(), "src", "Fth.Core", "Controls");

    internal static void Check()
    {
        var folder = FindFolder();
        var controls = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "catalog.json")))!["controls"]!.AsArray();
        var listed = controls.Select(control => (string)control!["payload_reference"]!).Order().ToArray();
        var present = Directory.GetFiles(folder, "*.md").Select(path => Path.GetFileName(path)).Order().ToArray();
        Assert.IsTrue(listed.SequenceEqual(present), "catalog.json and the .md files differ: " + string.Join(", ", listed.Except(present).Concat(present.Except(listed))));
        foreach (var control in controls)
        {
            var name = (string)control!["payload_reference"]!;
            var bytes = File.ReadAllBytes(Path.Combine(folder, name));
            Assert.IsTrue(name == (string)control["id"]! + ".md", name + ": the file name must be the control ID.");
            Assert.IsTrue(bytes.All(value => value is >= 32 and < 127 or 10), name + ": use plain ASCII text with LF line endings.");
            Assert.IsTrue(Codec.ComputeHash(bytes) == (string)control["payload_sha256"]!, name + ": the hash in catalog.json is out of date. " + HashHelp);
            var lines = Codec.Utf8.GetString(bytes).Split('\n');
            Assert.IsTrue(lines[0].StartsWith("# ", StringComparison.Ordinal), name + ": the first line must be the title.");
            Assert.IsTrue(lines.Where(line => line.StartsWith("## ", StringComparison.Ordinal)).SequenceEqual(sections),
                name + ": the sections must be, in order: " + string.Join(", ", sections));
            var numbers = lines.Select(line => line.Split(". ", 2)).Where(parts => parts.Length == 2 && int.TryParse(parts[0], out _))
                .Select(parts => int.Parse(parts[0]));
            Assert.IsTrue(numbers.Select((number, index) => number == index + 1).All(isNext => isNext), name + ": number the rules 1, 2, 3 without gaps.");
        }
    }

    internal static int UpdateHashes()
    {
        var folder = FindFolder();
        var path = Path.Combine(folder, "catalog.json");
        var text = File.ReadAllText(path);
        foreach (var control in JsonNode.Parse(text)!["controls"]!.AsArray())
        {
            var name = (string)control!["payload_reference"]!;
            var recorded = (string)control["payload_sha256"]!;
            var actual = Codec.ComputeHash(File.ReadAllBytes(Path.Combine(folder, name)));
            if (recorded == actual)
                continue;
            // The entry is located by its file name, so two new entries may share a placeholder hash.
            var start = text.IndexOf($"\"payload_reference\": \"{name}\"", StringComparison.Ordinal);
            var position = start < 0 ? -1 : text.IndexOf($"\"{recorded}\"", start, StringComparison.Ordinal);
            if (position < 0)
            {
                Console.WriteLine($"FAIL {name}: put payload_reference before payload_sha256 in its entry.");
                return 1;
            }

            text = text[..(position + 1)] + actual + text[(position + 1 + recorded.Length)..];
            Console.WriteLine("Updated " + name);
        }

        File.WriteAllText(path, text, Codec.Utf8);
        return 0;
    }
}
