using System.Text.RegularExpressions;

namespace Fth.Core;

public sealed class Issues92
{
    private sealed class Block(string key, Block? parent)
    {
        internal string Key = key;

        internal Block? Parent = parent;

        internal List<Block> Children = [];

        internal List<int> OwnLines = [];

        internal Dictionary<string, string> Directives = [];
    }

    private readonly string[] lines;

    private readonly Dictionary<string, Block> blocks = [];

    private readonly Block root;

    public const string Contract = "GROUP_CLOSURE_V1";

    public Issues92(string text)
    {
        if (text.Contains('\r') || !text.EndsWith('\n'))
            throw new CoreException(ErrorCode.ISSUE_INVALID, "LF");
        lines = text[..^1].Split('\n');
        Block? current = null;
        Block? first = null;
        var notes = 0;
        var contracts = 0;
        var childSeen = false;
        var marker = new Regex(@"^<!-- FTH92 (BEGIN|END) ((?:document|group|constraint|index):[a-z0-9]+(?:-[a-z0-9]+)*) -->$");
        var directive = new Regex(@"^<!-- FTH92 (CONTEXT|REQUIRE|FULL_FILE|DESCRIPTION|NOTE|CONTRACT)(?: (.*))? -->$");
        for (var index = 0; index < lines.Length; index++)
        {
            var match = marker.Match(lines[index]);
            if (match.Success && match.Groups[1].Value == "BEGIN")
            {
                var block = new Block(match.Groups[2].Value, current);
                if (!blocks.TryAdd(block.Key, block))
                    throw new CoreException(ErrorCode.ISSUE_INVALID, block.Key);
                if (current is null)
                {
                    if (first is not null || block.Key != "document:92")
                        throw new CoreException(ErrorCode.ISSUE_INVALID, "root");
                    first = block;
                }
                else
                {
                    if (block.Key.StartsWith("document:"))
                        throw new CoreException(ErrorCode.ISSUE_INVALID, block.Key);
                    current.Children.Add(block);
                    childSeen = true;
                }

                current = block;
                block.OwnLines.Add(index);
                continue;
            }

            if (current is null)
                throw new CoreException(ErrorCode.ISSUE_INVALID, "outside");
            current.OwnLines.Add(index);
            if (match.Success)
            {
                if (current.Key != match.Groups[2].Value)
                    throw new CoreException(ErrorCode.ISSUE_INVALID, "nesting");
                current = current.Parent;
                continue;
            }

            var directiveMatch = directive.Match(lines[index]);
            if (directiveMatch.Success)
            {
                var name = directiveMatch.Groups[1].Value;
                var value = directiveMatch.Groups[2].Value;
                if (!current.Directives.TryAdd(name, value))
                    throw new CoreException(ErrorCode.ISSUE_INVALID, name);
                if (name == "NOTE")
                {
                    if (current != first || childSeen || string.IsNullOrWhiteSpace(value))
                        throw new CoreException(ErrorCode.ISSUE_INVALID, "NOTE");
                    notes++;
                }

                if (name == "CONTRACT")
                {
                    if (current != first || value != Contract)
                        throw new CoreException(ErrorCode.ISSUE_INVALID, "CONTRACT");
                    contracts++;
                }

                if (name == "FULL_FILE" && value.Length != 0)
                    throw new CoreException(ErrorCode.ISSUE_INVALID, name);
            }
            else if (lines[index].Contains("<!-- FTH92", StringComparison.Ordinal))
                throw new CoreException(ErrorCode.ISSUE_INVALID, "marker");
        }

        if (current is not null || first is null || notes != 1 || contracts != 1)
            throw new CoreException(ErrorCode.ISSUE_INVALID, "root");
        root = first;
        var context = ReadTargets(root, "CONTEXT").ToHashSet();
        var constraints = root.Children.Where(block => block.Key.StartsWith("constraint:")).ToHashSet();
        if (constraints.Count == 0 || !context.SetEquals(constraints))
            throw new CoreException(ErrorCode.ISSUE_INVALID, "CONTEXT");
        var done = new HashSet<Block>();
        var stack = new HashSet<Block>();
        void Visit(Block block)
        {
            if (done.Contains(block))
                return;
            if (!stack.Add(block))
                throw new CoreException(ErrorCode.DEPENDENCY_CYCLE, block.Key);
            // Only CONTEXT/REQUIRE edges define dependency cycles; a child may require its parent.
            foreach (var relatedBlock in ReadTargets(block, "CONTEXT").Concat(ReadTargets(block, "REQUIRE")))
                Visit(relatedBlock);
            stack.Remove(block);
            done.Add(block);
        }

        foreach (var relatedBlock in blocks.Values)
            Visit(relatedBlock);
    }

    private Block Find(string id)
    {
        if (blocks.TryGetValue(id, out var block))
            return block;
        var matches = blocks.Values.Where(block => block.Key.Split(':')[1] == id).ToArray();
        return matches.Length == 1 ? matches[0] : throw new CoreException(ErrorCode.ISSUE_INVALID, id);
    }

    private IEnumerable<Block> ReadTargets(Block block, string directive) => block.Directives.GetValueOrDefault(directive, "").Split(' ',
        StringSplitOptions.RemoveEmptyEntries).Select(Find);

    public string ReadCatalog() => string.Join('\n',
        blocks.Values.Where(block => block.Key.StartsWith("group:") || block.Key.StartsWith("index:")).Select(block => block.Key + " "
            + (block.Directives.GetValueOrDefault("DESCRIPTION")
                ?? block.OwnLines.Select(index => lines[index]).FirstOrDefault(line => line.StartsWith('#'))?.TrimStart('#',
                    ' ') ?? ""))) + "\n";

    public string ComputeClosure(string id)
    {
        var selected = Find(id);
        if (!selected.Key.StartsWith("group:") && !selected.Key.StartsWith("index:"))
            throw new CoreException(ErrorCode.ISSUE_INVALID, id);
        var full = new HashSet<Block>();
        var frame = new HashSet<Block>();
        var queue = new Queue<Block>();
        void AddTree(Block block)
        {
            if (!full.Add(block))
                return;
            queue.Enqueue(block);
            foreach (var relatedBlock in block.Children)
                AddTree(relatedBlock);
        }

        void AddAncestors(Block block)
        {
            for (var relatedBlock = block.Parent; relatedBlock is not null; relatedBlock = relatedBlock.Parent)
                if (frame.Add(relatedBlock))
                    queue.Enqueue(relatedBlock);
        }

        AddTree(selected);
        AddAncestors(selected);
        while (queue.TryDequeue(out var block))
        {
            if (block.Directives.ContainsKey("FULL_FILE"))
                throw new CoreException(ErrorCode.FULL_FILE_REQUIRED, block.Key);
            foreach (var relatedBlock in ReadTargets(block, "CONTEXT").Concat(ReadTargets(block, "REQUIRE")))
            {
                AddTree(relatedBlock);
                AddAncestors(relatedBlock);
            }
        }

        var indices = full.Concat(frame).SelectMany(block => block.OwnLines).Distinct().Order().ToArray();
        return string.Join('\n', indices.Select(index => lines[index])) + "\n";
    }
}
