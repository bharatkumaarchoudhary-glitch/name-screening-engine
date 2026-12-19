namespace NameScreening.Core;

/// <summary>
/// American Soundex. Groups names that sound alike ("mohammed" / "muhammad" -> M530)
/// so the index can find candidates even when the first letters differ in spelling.
/// </summary>
public static class PhoneticKey
{
    public static string Soundex(string token)
    {
        if (string.IsNullOrEmpty(token) || !char.IsLetter(token[0]))
        {
            return string.Empty;
        }

        Span<char> code = stackalloc char[4] { char.ToUpperInvariant(token[0]), '0', '0', '0' };
        var written = 1;
        var previous = Digit(token[0]);

        for (var i = 1; i < token.Length && written < 4; i++)
        {
            var ch = token[i];
            var digit = Digit(ch);
            if (digit != '0' && digit != previous)
            {
                code[written++] = digit;
            }

            // 'h' and 'w' do not separate letters with the same code; vowels do.
            if (ch is not ('h' or 'w'))
            {
                previous = digit;
            }
        }

        return new string(code);
    }

    private static char Digit(char ch) => char.ToLowerInvariant(ch) switch
    {
        'b' or 'f' or 'p' or 'v' => '1',
        'c' or 'g' or 'j' or 'k' or 'q' or 's' or 'x' or 'z' => '2',
        'd' or 't' => '3',
        'l' => '4',
        'm' or 'n' => '5',
        'r' => '6',
        _ => '0'
    };
}
