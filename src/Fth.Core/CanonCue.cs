using System.Text;
using System.Text.RegularExpressions;

namespace Fth.Core;

// The fixed user cue is "Thông tin này là [canon]". Recognition uses explicit syntax,
// never inferred intent; other occurrences of [canon] remain discussion.
internal static class CanonCue
{
    private static readonly Regex cuePattern = new(@"^\s*(tôi (xác lập|chốt) )?((các|những) )?thông tin này là \[canon\]\s*\.?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex fencePattern = new(@"^ {0,3}(`{3,}|~{3,})(.*)$");

    // Null means no cue; otherwise return the remaining message, possibly empty, to prefill the card.
    internal static string? Read(string text)
    {
        var rest = new List<string>();
        var found = false;
        var fence = "";
        foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
        {
            var mark = fencePattern.Match(line);
            if (fence.Length > 0)
            {
                if (mark.Success && mark.Groups[1].Value.StartsWith(fence,
                    StringComparison.Ordinal) && string.IsNullOrWhiteSpace(mark.Groups[2].Value))
                    fence = "";
            }
            else if (mark.Success && !(mark.Groups[1].Value[0] == '`' && mark.Groups[2].Value.Contains('`')))
                fence = mark.Groups[1].Value;
            else if (cuePattern.IsMatch(line.Normalize(NormalizationForm.FormC)))
            {
                found = true;
                continue;
            }

            rest.Add(line);
        }

        return found ? string.Join('\n', rest).Trim() : null;
    }
}
