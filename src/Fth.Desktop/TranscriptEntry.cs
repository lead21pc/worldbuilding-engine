using Fth.Core;

namespace Fth.Desktop;

// Exactly one of Request and Answer is set.
internal sealed record TranscriptEntry(string Text, UserMessage? Request, Answer? Answer, IReadOnlyList<string> Sources);
