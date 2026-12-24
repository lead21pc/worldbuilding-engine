using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;

namespace Fth.Core;

public sealed class ClaudeCliSession : IModelSession
{
    private const string OutputTool = "StructuredOutput";

    // An allow list keeps credentials of other providers and settings of a parent Claude session out of the child process.
    private static readonly string[] inheritedVariables = ["PATH", "PATHEXT", "SYSTEMROOT", "WINDIR", "COMSPEC", "SYSTEMDRIVE", "HOME",
        "HOMEDRIVE", "HOMEPATH", "USERPROFILE", "USERNAME", "USER", "APPDATA", "LOCALAPPDATA", "PROGRAMDATA", "TEMP", "TMP", "TMPDIR",
        "LANG", "HTTP_PROXY", "HTTPS_PROXY", "NO_PROXY", "XDG_CONFIG_HOME", "XDG_RUNTIME_DIR", "DBUS_SESSION_BUS_ADDRESS"];

    private readonly ProcessStartInfo start;
    private readonly string model;
    private readonly TimeSpan silenceLimit;
    private Process? process;
    private Task<string>? errorOutput;
    private bool isolationChecked;

    // The working directory must be empty so that the CLI finds no project files or instructions in it.
    public ClaudeCliSession(string model, string workingDirectory) : this(model, workingDirectory, "claude", [], TimeSpan.FromMinutes(5))
    {
    }

    internal ClaudeCliSession(string model, string workingDirectory, string executable, string[] leadingArguments, TimeSpan silenceLimit)
    {
        this.model = model;
        this.silenceLimit = silenceLimit;
        Directory.CreateDirectory(workingDirectory);
        if (Directory.EnumerateFileSystemEntries(workingDirectory).Any())
            throw new ModelException(ModelError.NOT_ISOLATED, "working directory is not empty");
        start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = Codec.Utf8,
            StandardOutputEncoding = Codec.Utf8,
            StandardErrorEncoding = Codec.Utf8
        };
        foreach (var argument in leadingArguments.Concat(["-p", "--model", model, "--tools", "", "--strict-mcp-config",
            "--setting-sources", "", "--disable-slash-commands", "--no-session-persistence", "--system-prompt", ModelProtocol.Instructions,
            "--json-schema", ModelProtocol.ReplySchema, "--input-format", "stream-json", "--output-format", "stream-json", "--verbose"]))
            start.ArgumentList.Add(argument);
        var environment = start.Environment.Where(pair => inheritedVariables.Contains(pair.Key, StringComparer.OrdinalIgnoreCase)).ToArray();
        start.Environment.Clear();
        foreach (var (name, value) in environment)
            start.Environment[name] = value;
        start.Environment["DISABLE_COMPACT"] = "1";
        start.Environment["CLAUDE_CODE_DISABLE_AUTO_MEMORY"] = "1";
        start.Environment["CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC"] = "1";
    }

    public async Task<string> SendAsync(string message, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var running = process ?? Start();
        try
        {
            await running.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new
            {
                type = "user",
                message = new { role = "user", content = message }
            }).AsMemory(), cancellation);
            await running.StandardInput.FlushAsync(cancellation);
        }
        catch (IOException)
        {
            throw await DescribeExitAsync(running);
        }

        while (true)
        {
            string? line;
            try
            {
                line = await running.StandardOutput.ReadLineAsync(cancellation).AsTask().WaitAsync(silenceLimit, cancellation);
            }
            catch (TimeoutException)
            {
                throw new ModelException(ModelError.TIMEOUT);
            }

            if (line is null)
                throw await DescribeExitAsync(running);
            if (ReadEvent(line) is { } reply)
                return reply;
        }
    }

    private Process Start()
    {
        try
        {
            process = Process.Start(start)!;
        }
        catch (Win32Exception exception)
        {
            throw new ModelException(ModelError.CLI_MISSING, exception.Message);
        }

        errorOutput = process.StandardError.ReadToEndAsync();
        return process;
    }

    private string? ReadEvent(string line)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(line);
        }
        catch (JsonException)
        {
            throw new ModelException(ModelError.FAILED, "unreadable CLI output");
        }

        using (document)
        {
            var element = document.RootElement;
            var subtype = ReadText(element, "subtype");
            switch (ReadText(element, "type"))
            {
                case "system" when subtype == "init":
                    CheckIsolation(element);
                    return null;
                case "system" when subtype == "compact_boundary":
                    throw new ModelException(ModelError.CONTEXT_COMPACTED);
                case "result":
                    if (!isolationChecked)
                        throw new ModelException(ModelError.NOT_ISOLATED, "missing session description");
                    if (subtype == "success" && element.TryGetProperty("structured_output", out var output)
                        && output.ValueKind == JsonValueKind.Object)
                        return output.GetRawText();
                    // Prose instead of a structured reply goes back to the turn, which rejects it and asks again.
                    if (subtype == "success" && element.TryGetProperty("is_error", out var isError) && isError.ValueKind == JsonValueKind.False)
                        return ReadText(element, "result");
                    throw DescribeFailure(element, subtype);
                default:
                    return null;
            }
        }
    }

    // The CLI repeats this description before every turn. A tool that is not listed cannot run, even if the model names it.
    private void CheckIsolation(JsonElement element)
    {
        var tools = element.TryGetProperty("tools", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Select(tool => tool.GetString()).ToArray() : null;
        if (tools is null || tools.Any(tool => tool != OutputTool)
            || !element.TryGetProperty("mcp_servers", out var servers) || servers.ValueKind != JsonValueKind.Array || servers.GetArrayLength() != 0)
            throw new ModelException(ModelError.NOT_ISOLATED, "tools are available to the model");
        if (ReadText(element, "model") != model)
            throw new ModelException(ModelError.FAILED, "different model: " + ReadText(element, "model"));
        isolationChecked = true;
    }

    private static ModelException DescribeFailure(JsonElement element, string subtype)
    {
        var status = element.TryGetProperty("api_error_status", out var value) && value.ValueKind == JsonValueKind.Number ? value.GetInt32() : 0;
        var detail = ReadText(element, "result");
        if (detail.Length == 0)
            detail = subtype;
        return Classify(status, detail);
    }

    private static ModelException Classify(int status, string detail)
    {
        var error = status == 429 || detail.Contains("limit reached", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("hit your", StringComparison.OrdinalIgnoreCase) ? ModelError.USAGE_LIMIT
            : detail.Contains("prompt is too long", StringComparison.OrdinalIgnoreCase) ? ModelError.CONTEXT_FULL
            : status == 401 || detail.Contains("/login", StringComparison.OrdinalIgnoreCase) ? ModelError.LOGIN_REQUIRED : ModelError.FAILED;
        return new(error, detail.Length > 300 ? detail[..300] : detail);
    }

    private async Task<ModelException> DescribeExitAsync(Process running)
    {
        try
        {
            await running.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            return Classify(0, $"CLI exited with code {running.ExitCode}. {(await errorOutput!).Trim()}");
        }
        catch (TimeoutException)
        {
            return new(ModelError.FAILED, "CLI closed its output");
        }
    }

    private static string ReadText(JsonElement element, string name) => element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";

    public async ValueTask DisposeAsync()
    {
        if (process is null)
            return;
        try
        {
            process.Kill(true);
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or TimeoutException)
        {
            // The process already ended or the operating system is still closing it.
        }

        process.Dispose();
        process = null;
    }
}
