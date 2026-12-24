using System.Text;

namespace Fth.Core;

public sealed record RecoveryView(IReadOnlyDictionary<string, string> Fields, IReadOnlyList<string> Conflicts,
    IReadOnlyList<string>? ObservedFields = null);
