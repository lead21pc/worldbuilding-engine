using System.Text.RegularExpressions;

namespace Fth.Core;

internal sealed class Corpus(string root)
{
    internal const string Index = "00_AETHERFIRE_CONSOLIDATION_INDEX.md";

    internal const string Issues = "92_OPEN_ISSUES_CURRENT.md";

    internal const string History = "90_DESIGN_HISTORY_AND_RECONSIDERATIONS.md";

    internal const string Superseded = "93_SUPERSEDED_IDEAS.md";

    internal const string Reconciliation = "91_RECONCILIATION_RECORD.md";

    internal static bool IsHistorical(string path) => path is History or Superseded;

    internal (SourceRead Index, Dictionary<string, Module> Modules) ReadCatalog()
    {
        var (bytes, text) = SafePaths.Read(root, Index);
        const string begin = "<!-- BEGIN GENERATED MODULE CATALOG -->", end = "<!-- END GENERATED MODULE CATALOG -->";
        var beginIndex = text.IndexOf(begin, StringComparison.Ordinal);
        var endIndex = text.IndexOf(end, StringComparison.Ordinal);
        if (beginIndex < 0 || endIndex <= beginIndex || text.IndexOf(begin, beginIndex + begin.Length,
            StringComparison.Ordinal) >= 0 || text.IndexOf(end, endIndex + end.Length, StringComparison.Ordinal) >= 0)
            throw new CoreException(ErrorCode.CATALOG_INVALID);
        var modules = new Dictionary<string, Module>();
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in text[(beginIndex + begin.Length)..endIndex].Split('\n'))
        {
            var match = Regex.Match(line, @"^\| `(?<id>AFM-[0-9]+)` \| `(?<path>[^`]+)` \|");
            if (!match.Success)
            {
                if (line.StartsWith("| `AFM-", StringComparison.Ordinal))
                    throw new CoreException(ErrorCode.CATALOG_INVALID);
                continue;
            }

            var id = match.Groups["id"].Value;
            var path = match.Groups["path"].Value;
            SafePaths.ResolveSourcePath(root, path);
            if (modules.ContainsKey(id) || !paths.Add(path))
                throw new CoreException(ErrorCode.CATALOG_INVALID, id);
            Module module;
            try
            {
                var (_, content) = SafePaths.Read(root, path);
                var header = string.Join('\n', content.Replace("\r\n", "\n").Split('\n').TakeWhile(line => !line.StartsWith("## ")));
                string ReadHeader(string name)
                {
                    var rows = header.Split('\n').Where(item => item.StartsWith("> " + name + ":", StringComparison.Ordinal)).ToArray();
                    if (rows.Length != 1)
                        throw new CoreException(ErrorCode.HEADER_INVALID, id + ":" + name);
                    return rows[0][("> " + name + ":").Length..].Trim();
                }

                if (ReadHeader("Module ID") != "`" + id + "`")
                    throw new CoreException(ErrorCode.HEADER_INVALID, id);
                var role = ReadHeader("Runtime role").Trim('`');
                var scope = ReadHeader("Domain / Scope");
                if (role != "CURRENT_SOURCE" || scope.Length == 0)
                    throw new CoreException(ErrorCode.HEADER_INVALID, id);
                List<string> ReadTargets(string key, string pattern)
                {
                    var result = new List<string>();
                    foreach (var row in header.Split('\n').Where(line => line.StartsWith("> " + key + ":", StringComparison.Ordinal)))
                        foreach (var item in row[("> " + key + ":").Length..].Trim().Trim('[', ']').Split(',',
                            StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                        {
                            var target = item.Trim('`');
                            if (target.Equals("none", StringComparison.OrdinalIgnoreCase))
                                continue;
                            if (!Regex.IsMatch(target, pattern))
                                throw new CoreException(ErrorCode.HEADER_INVALID, id + ":" + key);
                            result.Add(target.Split('#')[0]);
                        }

                    return result.Distinct().ToList();
                }

                module = new(id, path, role, scope, Codec.ComputeHash(Codec.Utf8.GetBytes(header)), ReadTargets("MODULE_REQUIRES",
                    "^AFM-[0-9]+$"), ReadTargets("NODE_REQUIRES", "^AFM-[0-9]+(#.+)?$"), true);
            }
            catch (CoreException exception) when (exception.Code == ErrorCode.SOURCE_UNAVAILABLE)
            {
                module = new(id, path, "UNKNOWN", "UNKNOWN", "", [], [], false);
            }

            modules.Add(id, module);
        }

        var done = new HashSet<string>();
        var stack = new HashSet<string>();
        void Visit(string id)
        {
            if (!modules.ContainsKey(id))
                throw new CoreException(ErrorCode.CATALOG_INVALID, id);
            if (done.Contains(id))
                return;
            if (!stack.Add(id))
                throw new CoreException(ErrorCode.DEPENDENCY_CYCLE, id);
            foreach (var dependency in modules[id].Requires)
                Visit(dependency);
            stack.Remove(id);
            done.Add(id);
        }

        foreach (var id in modules.Keys)
            Visit(id);
        // Node edges require existing owner files, but are not module dependencies and may form cycles.
        foreach (var owner in modules.Values.SelectMany(ownerModule => ownerModule.Owners))
            if (!modules.ContainsKey(owner))
                throw new CoreException(ErrorCode.CATALOG_INVALID, owner);
        return (new("00", Index, SourceKind.FullFile, "catalog", "MODULE_CATALOG_V1", "CURRENT_SOURCE", bytes, text), modules);
    }

    internal List<SourceRead> Read(string id, SourceKind kind = SourceKind.FullFile, string scope = "")
    {
        if (id == "00")
            return [ReadCatalog().Index];
        if (id == "92")
        {
            var (bytes, text) = SafePaths.Read(root, Issues);
            var parsed = new Issues92(text);
            return [new(id, Issues, kind, scope, Issues92.Contract, "CURRENT_SOURCE", bytes, kind switch
            {
                SourceKind.IssueCatalog => parsed.ReadCatalog(),
                SourceKind.IssueClosure => parsed.ComputeClosure(scope),
                SourceKind.FullFile => text,
                _ => throw new CoreException(ErrorCode.ISSUE_INVALID)})];
        }

        var special = id switch
        {
            "90" => History,
            "91" => Reconciliation,
            "93" => Superseded,
            _ => null
        };
        if (special is not null)
        {
            var (bytes, text) = SafePaths.Read(root, special);
            return [new(id, special, SourceKind.FullFile, "full", "UTF8_V1", IsHistorical(special) ? "HISTORICAL" : "CURRENT_SOURCE", bytes,
                text)];
        }

        var (index, modules) = ReadCatalog();
        var result = new List<SourceRead>
        {
            index
        };
        var done = new HashSet<string>();
        void Add(string target)
        {
            if (!modules.TryGetValue(target, out var module))
                throw new CoreException(ErrorCode.ID_UNKNOWN, target);
            if (!done.Add(target))
                return;
            if (!module.Available)
                throw new CoreException(ErrorCode.SOURCE_UNAVAILABLE, target);
            var (bytes, text) = SafePaths.Read(root, module.Path);
            result.Add(new(module.Id, module.Path, SourceKind.FullFile, module.Scope, "MODULE_HEADER_V1", module.Role, bytes, text));
            foreach (var dependency in module.Requires.Concat(module.Owners))
                Add(dependency);
        }

        Add(id);
        return result;
    }

    internal string ComputeCurrentHash(string path) => Codec.ComputeHash(SafePaths.Read(root, path).Bytes);
}
