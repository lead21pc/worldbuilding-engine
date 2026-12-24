using System.Text.RegularExpressions;

namespace Fth.Core;

internal sealed record SourceRead(string Id, string Path, SourceKind Kind, string Scope, string Contract, string Role, byte[] Bytes,
    string Text);
