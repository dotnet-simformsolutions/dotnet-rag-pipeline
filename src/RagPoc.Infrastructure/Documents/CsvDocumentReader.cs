using System.Globalization;
using System.Text;

namespace RagPoc.Infrastructure.Documents;

/// <summary>
/// Reads CSV files and rewrites every row as a self-describing sentence ("Name: Alice; Team: Finance; Days: 12."),
/// so each chunk still carries its column names and a search for a value finds the right row.
/// Repeating the column names makes the text larger than the file (a long header times many short rows), so the
/// output is capped while it is built, like the Word reader's.
/// </summary>
internal sealed class CsvDocumentReader : IDocumentReader
{
    /// <summary>Most extracted text kept, the same cap as for Word and PDF documents.</summary>
    internal const int MaxTextCharacters = DocxDocumentReader.MaxTextCharacters;

    /// <summary>Most columns in one row (Excel's own limit).</summary>
    internal const int MaxColumns = 16_384;

    internal const string TooLargeMessage = "This CSV file is too large to index: with its column names repeated on every row it becomes too much text.";

    public string Format => "CSV";

    public IReadOnlyList<string> Extensions { get; } = [".csv"];

    public async Task<DocumentContent> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(stream, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        var csv = await reader.ReadToEndAsync(cancellationToken);

        var text = new StringBuilder();
        List<string>? header = null;
        string? firstRow = null;
        var rowCount = 0;

        foreach (var row in Parse(csv))
        {
            if (++rowCount % 1024 == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (header is null)
            {
                firstRow = string.Join(", ", row);
                header = row.Select((name, i) => string.IsNullOrWhiteSpace(name) ? $"Column {i + 1}" : name.Trim()).ToList();
                continue;
            }

            if (row.All(string.IsNullOrWhiteSpace))
            {
                continue;
            }

            var fields = row
                .Select((value, i) => (Name: i < header.Count ? header[i] : $"Column {i + 1}", Value: value.Trim()))
                .Where(f => f.Value.Length > 0)
                .Select(f => $"{f.Name}: {f.Value}");
            text.AppendJoin("; ", fields).Append(".\n");

            if (text.Length > MaxTextCharacters)
            {
                throw DocumentRejection.Create(TooLargeMessage);
            }
        }

        // A file with only one row has no header to repeat: it is kept as it is.
        return new DocumentContent(rowCount < 2 ? firstRow ?? string.Empty : text.ToString());
    }

    /// <summary>RFC 4180 parsing, one row at a time: quoted fields may contain commas, line breaks and doubled quotes.</summary>
    internal static IEnumerable<List<string>> Parse(string csv)
    {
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
                    AddField(row, field);
                    break;
                case '\r':
                    break;
                case '\n':
                    AddField(row, field);
                    yield return row;
                    row = [];
                    break;
                default:
                    field.Append(c);
                    break;
            }
        }

        if (field.Length > 0 || row.Count > 0)
        {
            AddField(row, field);
            yield return row;
        }
    }

    private static void AddField(List<string> row, StringBuilder field)
    {
        if (row.Count >= MaxColumns)
        {
            throw DocumentRejection.Create($"This CSV file has a row with more than {MaxColumns.ToString("N0", CultureInfo.InvariantCulture)} columns.");
        }

        row.Add(field.ToString());
        field.Clear();
    }
}
