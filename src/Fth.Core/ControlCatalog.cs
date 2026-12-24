using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fth.Core;

public sealed class ControlCatalog
{
    public IReadOnlyDictionary<string, string> Conditions { get; }

    public IReadOnlyDictionary<string, ControlDescriptor> Controls { get; }

    public IReadOnlyList<string> PrivateIds { get; private init; } = [];

    private readonly Dictionary<string, byte[]> payloads;

    public ControlCatalog(string json, IReadOnlyDictionary<string, byte[]> payloadByReference)
    {
        using var document = StrictJson.Parse(json);
        var element = document.RootElement;
        StrictJson.ValidateFields(element, "conditions controls", "conditions controls");
        if (element.GetProperty("conditions").ValueKind != JsonValueKind.Object
            || element.GetProperty("controls").ValueKind != JsonValueKind.Array)
            throw new CoreException(ErrorCode.CONTROL_INVALID);
        var conditions = new Dictionary<string, string>();
        foreach (var property in element.GetProperty("conditions").EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.String)
                throw new CoreException(ErrorCode.CONDITION_INVALID, property.Name);
            conditions.Add(property.Name, property.Value.GetString()!);
        }

        var controls = new Dictionary<string, ControlDescriptor>();
        payloads = [];
        foreach (var controlElement in element.GetProperty("controls").EnumerateArray())
        {
            StrictJson.ValidateFields(controlElement, "id payload_reference payload_sha256 hard_requires conditional_requires include_trigger exclude_trigger",
                "id payload_reference payload_sha256 hard_requires conditional_requires");
            var id = StrictJson.ReadString(controlElement, "id");
            var reference = StrictJson.ReadString(controlElement, "payload_reference");
            var hash = StrictJson.ReadString(controlElement, "payload_sha256");
            var hard = StrictJson.ReadStrings(controlElement, "hard_requires");
            if (controlElement.GetProperty("conditional_requires").ValueKind != JsonValueKind.Array)
                throw new CoreException(ErrorCode.CONTROL_INVALID, id);
            var conditional = new List<ConditionalControl>();
            foreach (var edge in controlElement.GetProperty("conditional_requires").EnumerateArray())
            {
                StrictJson.ValidateFields(edge, "when target", "when target");
                var when = StrictJson.ReadString(edge, "when");
                if (!conditions.ContainsKey(when))
                    throw new CoreException(ErrorCode.CONDITION_INVALID, when);
                conditional.Add(new(when, StrictJson.ReadString(edge, "target")));
            }

            if (!controls.TryAdd(id, new(id, reference, hash, hard, conditional,
                StrictJson.ReadString(controlElement, "include_trigger", true), StrictJson.ReadString(controlElement, "exclude_trigger", true))))
                throw new CoreException(ErrorCode.CONTROL_INVALID, id);
            if (!payloadByReference.TryGetValue(reference, out var bytes) || Codec.ComputeHash(bytes) != hash)
                throw new CoreException(ErrorCode.CONTROL_HASH, id);
            try
            {
                if (Codec.Utf8.GetString(bytes).Contains('\0'))
                    throw new CoreException(ErrorCode.CONTROL_INVALID, id);
            }
            catch (System.Text.DecoderFallbackException)
            {
                throw new CoreException(ErrorCode.CONTROL_INVALID, id);
            }

            payloads[id] = bytes.ToArray();
        }

        Conditions = conditions;
        Controls = controls;
        foreach (var control in controls.Values)
            foreach (var dependency in control.HardRequires.Concat(control.ConditionalRequires.Select(dependency => dependency.Target)))
                if (!controls.ContainsKey(dependency))
                    throw new CoreException(ErrorCode.CONTROL_INVALID, dependency);
        var done = new HashSet<string>();
        var stack = new HashSet<string>();
        void Visit(string id)
        {
            if (done.Contains(id))
                return;
            if (!stack.Add(id))
                throw new CoreException(ErrorCode.DEPENDENCY_CYCLE, id);
            foreach (var dependency in controls[id].HardRequires)
                Visit(dependency);
            stack.Remove(id);
            done.Add(id);
        }

        foreach (var id in controls.Keys)
            Visit(id);
    }

    public static ControlCatalog LoadBuiltIn()
    {
        var files = ReadBuiltInFiles();
        return new(Codec.Utf8.GetString(files["catalog.json"]), files);
    }

    // Adds the controls that the user keeps outside the application. Any fault stops the load, so a control is never skipped silently.
    public static ControlCatalog Load(string privateDirectory)
    {
        if (!Directory.Exists(privateDirectory))
            return LoadBuiltIn();
        var part = "catalog.json";
        try
        {
            var texts = Directory.GetFiles(privateDirectory, "*.md").Select(path => Path.GetFileName(path)).ToHashSet();
            var catalogPath = Path.Combine(privateDirectory, part);
            if (!File.Exists(catalogPath))
                return texts.Count == 0 ? LoadBuiltIn() : throw new CoreException(ErrorCode.PRIVATE_CONTROLS_INVALID, part);
            var files = ReadBuiltInFiles();
            var merged = JsonNode.Parse(files["catalog.json"])!;
            var conditions = merged["conditions"]!.AsObject();
            var controls = merged["controls"]!.AsArray();
            var privateIds = new List<string>();
            var ids = controls.Select(control => (string)control!["id"]!).ToHashSet();
            using var document = StrictJson.Parse(File.ReadAllText(catalogPath));
            StrictJson.ValidateFields(document.RootElement, "conditions controls", "controls");
            if (document.RootElement.TryGetProperty("conditions", out var added))
                foreach (var property in added.EnumerateObject())
                {
                    part = property.Name;
                    if (!conditions.TryAdd(property.Name, JsonNode.Parse(property.Value.GetRawText())))
                        throw new CoreException(ErrorCode.CONDITION_INVALID, part);
                }

            part = "catalog.json";
            foreach (var element in document.RootElement.GetProperty("controls").EnumerateArray())
            {
                part = "catalog.json";
                var id = StrictJson.ReadString(element, "id");
                part = id;
                var reference = StrictJson.ReadString(element, "payload_reference");
                if (!ids.Add(id) || !texts.Remove(reference) || files.ContainsKey(reference))
                    throw new CoreException(ErrorCode.CONTROL_INVALID, id);
                files[reference] = File.ReadAllBytes(Path.Combine(privateDirectory, reference));
                var control = JsonNode.Parse(element.GetRawText())!.AsObject();
                // The user edits these files by hand, so the checksum is optional here and still verified when present.
                control.TryAdd("payload_sha256", Codec.ComputeHash(files[reference]));
                control.TryAdd("hard_requires", new JsonArray());
                control.TryAdd("conditional_requires", new JsonArray());
                controls.Add((JsonNode)control);
                privateIds.Add(id);
            }

            if (texts.Count > 0)
            {
                part = texts.Order(StringComparer.Ordinal).First();
                throw new CoreException(ErrorCode.CONTROL_INVALID, part);
            }

            part = "catalog.json";
            return new(merged.ToJsonString(), files) { PrivateIds = privateIds };
        }
        catch (CoreException exception)
        {
            throw new CoreException(ErrorCode.PRIVATE_CONTROLS_INVALID, exception.Parameter is { Length: > 0 } detail ? detail : part);
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            throw new CoreException(ErrorCode.PRIVATE_CONTROLS_INVALID, part);
        }
    }

    private static Dictionary<string, byte[]> ReadBuiltInFiles()
    {
        const string prefix = "Fth.Core.Controls.";
        var assembly = typeof(ControlCatalog).Assembly;
        var files = new Dictionary<string, byte[]>();
        foreach (var name in assembly.GetManifestResourceNames().Where(name => name.StartsWith(prefix, StringComparison.Ordinal)))
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            files[name[prefix.Length..]] = bytes;
        }

        return files;
    }

    internal List<string> ComputeClosure(IEnumerable<ControlRoot> roots)
    {
        var result = new HashSet<string>();
        foreach (var root in roots)
        {
            foreach (var (name, value) in root.Conditions)
                if (!Conditions.ContainsKey(name) || value is not ("yes" or "no" or "uncertain"))
                    throw new CoreException(ErrorCode.CONDITION_INVALID, name);
            var seen = new HashSet<string>();
            void Expand(string id)
            {
                if (!Controls.TryGetValue(id, out var control))
                    throw new CoreException(ErrorCode.CONTROL_INVALID, id);
                if (!seen.Add(id))
                    return;
                result.Add(id);
                foreach (var dependency in control.HardRequires)
                    Expand(dependency);
                foreach (var conditionalDependency in control.ConditionalRequires)
                    if (root.Conditions.GetValueOrDefault(conditionalDependency.When, "uncertain") != "no")
                        Expand(conditionalDependency.Target);
            }

            Expand(root.Id);
        }

        return result.Order(StringComparer.Ordinal).ToList();
    }

    internal byte[] ReadPayload(string id) => payloads[id].ToArray();
}
