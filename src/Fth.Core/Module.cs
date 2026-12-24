using System.Text.RegularExpressions;

namespace Fth.Core;

internal sealed record Module(string Id, string Path, string Role, string Scope, string HeaderHash, List<string> Requires,
    List<string> Owners, bool Available);
