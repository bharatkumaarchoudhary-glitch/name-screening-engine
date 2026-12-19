using System.Globalization;
using System.Text;

namespace NameScreening.Core;

/// <summary>
/// Turns a raw name into a canonical form so that "Dr. José  O'Neil-Smith" and
/// "jose oneil smith" compare as the same thing.
/// </summary>
public static class NameNormalizer
{
    private static readonly HashSet<string> Honorifics = new(StringComparer.Ordinal)
    {
        "mr", "mrs", "ms", "miss", "dr", "prof", "sir", "madam", "sheikh", "haji", "hajji", "shri", "smt", "jr", "sr"
    };

    public static string Normalize(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        // Split accented characters into base letter + accent, then drop the accents.
        var decomposed = input.Normalize(NormalizationForm.FormD);
        var buffer = new StringBuilder(decomposed.Length);
        var lastWasSpace = true;

        foreach (var ch in decomposed)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (category == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (ch is '\'' or '’' or '`')
            {
                // O'Neil -> oneil: apostrophes join, they don't split.
                continue;
            }

            if (char.IsLetterOrDigit(ch))
            {
                buffer.Append(char.ToLowerInvariant(ch));
                lastWasSpace = false;
            }
            else if (!lastWasSpace)
            {
                buffer.Append(' ');
                lastWasSpace = true;
            }
        }

        var tokens = buffer.ToString()
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(t => !Honorifics.Contains(t));

        return string.Join(' ', tokens);
    }

    public static string[] Tokenize(string normalized) =>
        normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);
}
