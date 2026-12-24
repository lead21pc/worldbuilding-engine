using System.Text.Json;

namespace Fth.Core;

public sealed class ControlCatalog
{
    public IReadOnlyDictionary<string, string> Conditions { get; }

    public IReadOnlyDictionary<string, ControlDescriptor> Controls { get; }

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

        return new(Codec.Utf8.GetString(files["catalog.json"]), files);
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
