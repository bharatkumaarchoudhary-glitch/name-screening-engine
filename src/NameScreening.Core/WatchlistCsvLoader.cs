using System.Globalization;

namespace NameScreening.Core;

/// <summary>
/// Loads a watchlist from CSV with the header:
/// id,primary_name,aliases,list_source,country,date_of_birth
/// Aliases are separated by '|'. Fields may be quoted with double quotes.
/// </summary>
public static class WatchlistCsvLoader
{
    public static IReadOnlyList<WatchlistEntry> Load(string path)
    {
        using var reader = new StreamReader(path);
        return Parse(reader).ToList();
    }

    public static IEnumerable<WatchlistEntry> Parse(TextReader reader)
    {
        var header = reader.ReadLine();
        if (header is null)
        {
            yield break;
        }

        string? line;
        var lineNumber = 1;
        while ((line = reader.ReadLine()) is not null)
        {
            lineNumber++;
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var fields = SplitCsvLine(line);
            if (fields.Count < 4)
            {
                throw new FormatException($"Line {lineNumber}: expected at least 4 fields, found {fields.Count}.");
            }

            var aliases = fields[2]
                .Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            DateOnly? dob = null;
            if (fields.Count > 5 && !string.IsNullOrWhiteSpace(fields[5]))
            {
                dob = DateOnly.ParseExact(fields[5].Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture);
            }

            yield return new WatchlistEntry(
                Id: fields[0].Trim(),
                PrimaryName: fields[1].Trim(),
                Aliases: aliases,
                ListSource: fields[3].Trim(),
                Country: fields.Count > 4 && fields[4].Length > 0 ? fields[4].Trim() : null,
                DateOfBirth: dob);
        }
    }

    private static List<string> SplitCsvLine(string line)
    {
        var fields = new List<string>();
        var current = new System.Text.StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (inQuotes)
            {
                if (ch == '"' && i + 1 < line.Length && line[i + 1] == '"')
                {
                    current.Append('"');
                    i++;
                }
                else if (ch == '"')
                {
                    inQuotes = false;
                }
                else
                {
                    current.Append(ch);
                }
            }
            else if (ch == '"')
            {
                inQuotes = true;
            }
            else if (ch == ',')
            {
                fields.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(ch);
            }
        }

        fields.Add(current.ToString());
        return fields;
    }
}
