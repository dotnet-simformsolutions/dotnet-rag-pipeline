using System.Text;

namespace RagPoc.Infrastructure.Documents;

/// <summary>
/// Reads CSV files and rewrites every row as a self-describing sentence ("Name: Alice; Team: Finance; Days: 12."),
/// so each chunk still carries its column names and a search for a value finds the right row.
/// </summary>
internal sealed class CsvDocumentReader : IDocumentReader
{
    public string Format => "CSV";

    public IReadOnlyList<string> Extensions { get; } = [".csv"];

    public async Task<DocumentContent> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(stream, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        var rows = Parse(await reader.ReadToEndAsync(cancellationToken));
        if (rows.Count < 2)
        {
            return new DocumentContent(string.Join('\n', rows.Select(r => string.Join(", ", r))));
        }

        var header = rows[0].Select((name, i) => string.IsNullOrWhiteSpace(name) ? $"Column {i + 1}" : name.Trim()).ToList();
        var text = new StringBuilder();
        foreach (var row in rows.Skip(1).Where(r => r.Any(v => !string.IsNullOrWhiteSpace(v))))
        {
            var fields = row
                .Select((value, i) => (Name: i < header.Count ? header[i] : $"Column {i + 1}", Value: value.Trim()))
                .Where(f => f.Value.Length > 0)
                .Select(f => $"{f.Name}: {f.Value}");
            text.AppendJoin("; ", fields).Append(".\n");
        }

        return new DocumentContent(text.ToString());
    }

    /// <summary>RFC 4180 parsing: quoted fields may contain commas, line breaks and doubled quotes.</summary>
    internal static List<List<string>> Parse(string csv)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < csv.Length; i++)
        {
            var c = csv[i];
            if (inQuotes)
            {
                if (c == '"' && i + 1 < csv.Length && csv[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                }
                else if (c == '"')
                {
                    inQuotes = false;
                }
                else
                {
                    field.Append(c);
                }

                continue;
            }

            switch (c)
            {
                case '"':
                    inQuotes = true;
                    break;
                case ',':
                    row.Add(field.ToString());
                    field.Clear();
                    break;
                case '\r':
                    break;
                case '\n':
                    row.Add(field.ToString());
                    field.Clear();
                    rows.Add(row);
                    row = [];
                    break;
                default:
                    field.Append(c);
                    break;
            }
        }

        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            rows.Add(row);
        }

        return rows;
    }
}
