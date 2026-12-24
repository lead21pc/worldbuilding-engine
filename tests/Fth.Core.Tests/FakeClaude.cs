using System.Text.Json;

namespace Fth.Core.Tests;

// Stands in for the Claude CLI process: same arguments, same stream-json events, no model.
internal static class FakeClaude
{
    internal static ClaudeCliSession CreateSession(string mode, string home, TimeSpan? silenceLimit = null) => new("model-a",
        Path.Combine(home, "empty-" + Guid.NewGuid().ToString("N")), "dotnet",
            [typeof(FakeClaude).Assembly.Location, "--fake-claude", mode, Path.Combine(home, "fake-claude.json")],
                silenceLimit ?? TimeSpan.FromSeconds(20));

    internal static string ReadRecord(string home) => File.ReadAllText(Path.Combine(home, "fake-claude.json"));

    internal static int Run(string[] args)
    {
        var mode = args[0];
        if (mode == "logged-out")
        {
            Console.Error.WriteLine("Please run /login");
            return 1;
        }

        using var input = new StreamReader(Console.OpenStandardInput(), Codec.Utf8);
        for (var turn = 1; input.ReadLine() is { } line; turn++)
        {
            var text = JsonDocument.Parse(line).RootElement.GetProperty("message").GetProperty("content").GetString();
            File.WriteAllText(args[1], JsonSerializer.Serialize(new
            {
                pid = Environment.ProcessId,
                text,
                arguments = args[2..],
                variables = Environment.GetEnvironmentVariables().Keys.Cast<string>().ToArray(),
                files = Directory.GetFileSystemEntries(Directory.GetCurrentDirectory()).Length
            }, Codec.Readable));
            if (mode == "hang")
            {
                input.ReadLine();
                return 0;
            }

            Write(new
            {
                type = "system",
                subtype = "init",
                tools = mode == "extra-tool" ? new[] { "StructuredOutput", "Bash" } : ["StructuredOutput"],
                mcp_servers = Array.Empty<string>(),
                model = mode == "other-model" ? "model-b" : "model-a"
            });
            if (mode == "compacted")
                Write(new { type = "system", subtype = "compact_boundary" });
            if (mode == "limit")
                Write(new { type = "result", subtype = "success", is_error = true, api_error_status = 429, result = "limit" });
            else if (mode is "too-long" or "odd-failure")
                Write(new { type = "result", subtype = "success", is_error = true, result = mode == "too-long" ? "Prompt is too long" : "Odd\nfailure" });
            else if (mode == "prose")
                Write(new { type = "result", subtype = "success", is_error = false, result = "Xin lỗi" });
            else
                Write(new { type = "result", subtype = "success", structured_output = new { stop = new { reason = "Lượt " + turn } } });
        }

        return 0;
    }

    private static void Write(object value)
    {
        Console.WriteLine(JsonSerializer.Serialize(value));
        Console.Out.Flush();
    }
}
