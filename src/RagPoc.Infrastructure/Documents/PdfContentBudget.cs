using System.Runtime.CompilerServices;
using System.Text;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Parser.Parts;
using UglyToad.PdfPig.Tokenization.Scanner;
using UglyToad.PdfPig.Tokens;

namespace RagPoc.Infrastructure.Documents;

/// <summary>
/// Works out, before PdfPig lays out any page, how much content text extraction would run, and refuses a PDF that needs
/// too much. Page content is a list of drawing operators that can be compressed, and a page can draw a "form" (reusable
/// content) that draws other forms, so a few kilobytes can expand to gigabytes of operators. PdfPig keeps an object for
/// every letter of a page (about 0.4 KB each), so two things are counted per page: the bytes of content it runs, with
/// every form counted each time it is drawn, and the bytes of text inside its text strings.
/// </summary>
internal sealed class PdfContentBudget
{
    /// <summary>Decoded content one page may run, counting every form each time it is drawn.</summary>
    internal const long MaxContentBytesPerPage = 8 * 1024 * 1024;

    /// <summary>Bytes in text strings one page may show. A dense real page has fewer than 10,000.</summary>
    internal const long MaxTextBytesPerPage = 256 * 1024;

    /// <summary>Content the whole document may run.</summary>
    internal const long MaxContentBytesPerDocument = 256 * 1024 * 1024;

    /// <summary>How deeply forms may be nested inside forms.</summary>
    private const int MaxFormDepth = 16;

    private readonly IPdfTokenScanner _scanner;
    private readonly Dictionary<IndirectReference, ContentStats> _formContent = [];
    private readonly Dictionary<(IndirectReference Form, DictionaryToken? Resources), Cost> _formCosts = new(new FormKeyComparer());
    private readonly HashSet<IndirectReference> _drawing = [];
    private long _documentContentBytes;

    private PdfContentBudget(IPdfTokenScanner scanner) => _scanner = scanner;

    /// <summary>Throws the "too large" rejection when any page, or the whole document, is over budget.</summary>
    public static void Check(PdfDocument pdf, CancellationToken cancellationToken)
    {
        var budget = new PdfContentBudget(pdf.Structure.TokenScanner);
        foreach (var (page, resources) in budget.Pages(pdf.Structure.Catalog.CatalogDictionary))
        {
            cancellationToken.ThrowIfCancellationRequested();
            budget.CheckPage(page, resources);
        }
    }

    private static InvalidDataException TooLarge() => DocumentRejection.Create(PdfDocumentReader.TooLargeMessage);

    /// <summary>
    /// Every page dictionary with the resources it inherits. The page tree is walked without recursion, and a node that
    /// appears twice (a tree that refers back to itself) makes the file damaged.
    /// </summary>
    private IEnumerable<(DictionaryToken Page, DictionaryToken? Resources)> Pages(DictionaryToken catalog)
    {
        var visited = new HashSet<IndirectReference>();
        var pending = new Stack<(IToken Node, DictionaryToken? Resources)>();
        if (catalog.Data.TryGetValue("Pages", out var root))
        {
            pending.Push((root, null));
        }

        while (pending.Count > 0)
        {
            var (token, inherited) = pending.Pop();
            if (token is IndirectReferenceToken reference && !visited.Add(reference.Data))
            {
                throw new InvalidDataException("The page tree of this PDF refers back to itself.");
            }

            if (!DirectObjectFinder.TryGet(token, _scanner, out DictionaryToken? node))
            {
                continue;
            }

            var resources = Resolve<DictionaryToken>(node, "Resources") ?? inherited;
            if (Resolve<ArrayToken>(node, "Kids") is { } kids)
            {
                for (var i = kids.Data.Count - 1; i >= 0; i--)
                {
                    pending.Push((kids.Data[i], resources));
                }
            }
            else
            {
                yield return (node, resources);
            }
        }
    }

    private void CheckPage(DictionaryToken page, DictionaryToken? resources)
    {
        var content = ContentStats.Read(PageContent(page));
        var cost = Checked(new Cost(content.ContentBytes, content.TextBytes) + Draws(content, resources, depth: 1));

        _documentContentBytes += cost.ContentBytes;
        if (_documentContentBytes > MaxContentBytesPerDocument)
        {
            throw TooLarge();
        }
    }

    /// <summary>A page's content streams, decoded and joined. Its /Contents is one stream or an array of them.</summary>
    private byte[] PageContent(DictionaryToken page)
    {
        if (!page.Data.TryGetValue("Contents", out var contents))
        {
            return [];
        }

        var streams = new List<StreamToken>();
        if (DirectObjectFinder.TryGet(contents, _scanner, out StreamToken? single))
        {
            streams.Add(single);
        }
        else if (DirectObjectFinder.TryGet(contents, _scanner, out ArrayToken? parts))
        {
            foreach (var part in parts.Data)
            {
                if (DirectObjectFinder.TryGet(part, _scanner, out StreamToken? stream))
                {
                    streams.Add(stream);
                }
            }
        }

        using var all = new MemoryStream();
        foreach (var stream in streams)
        {
            var data = PdfStreams.Decode(stream, MaxContentBytesPerPage - all.Length, _scanner) ?? throw TooLarge();
            all.Write(data);
            all.WriteByte((byte)'\n');
        }

        return all.ToArray();
    }

    /// <summary>The cost of the forms a piece of content draws ("/Name Do"), each counted as often as it is drawn.</summary>
    private Cost Draws(ContentStats content, DictionaryToken? resources, int depth)
    {
        var total = default(Cost);
        if (content.Draws.Count == 0 || resources is null || Resolve<DictionaryToken>(resources, "XObject") is not { } xObjects)
        {
            return total;
        }

        foreach (var (name, count) in content.Draws)
        {
            if (Lookup(xObjects, name) is IndirectReferenceToken reference)
            {
                total = Checked(total + FormCost(reference.Data, resources, depth) * count);
            }
        }

        return total;
    }

    /// <summary>Looks a name up as Latin-1 and as UTF-8, because PDF names are bytes and producers differ.</summary>
    private static IToken? Lookup(DictionaryToken dictionary, byte[] name)
    {
        if (dictionary.Data.TryGetValue(Encoding.Latin1.GetString(name), out var token))
        {
            return token;
        }

        return dictionary.Data.TryGetValue(Encoding.UTF8.GetString(name), out token) ? token : null;
    }

    private Cost FormCost(IndirectReference reference, DictionaryToken? inherited, int depth)
    {
        // Only forms are run as content; images and anything else cost nothing here.
        if (_scanner.Get(reference)?.Data is not StreamToken stream || Resolve<NameToken>(stream.StreamDictionary, "Subtype")?.Data != "Form")
        {
            return default;
        }

        if (depth > MaxFormDepth)
        {
            throw TooLarge();
        }

        // A form without resources of its own uses those of whatever draws it, so its cost depends on them.
        var own = Resolve<DictionaryToken>(stream.StreamDictionary, "Resources");
        var key = (reference, own is null ? inherited : null);
        if (_formCosts.TryGetValue(key, out var known))
        {
            return known;
        }

        if (!_drawing.Add(reference))
        {
            throw new InvalidDataException("A form in this PDF draws itself.");
        }

        try
        {
            if (!_formContent.TryGetValue(reference, out var content))
            {
                content = ContentStats.Read(PdfStreams.Decode(stream, MaxContentBytesPerPage, _scanner) ?? throw TooLarge());
                _formContent[reference] = content;
            }

            var cost = Checked(new Cost(content.ContentBytes, content.TextBytes) + Draws(content, own ?? inherited, depth + 1));
            _formCosts[key] = cost;
            return cost;
        }
        finally
        {
            _drawing.Remove(reference);
        }
    }

    private static Cost Checked(Cost cost) =>
        cost.ContentBytes > MaxContentBytesPerPage || cost.TextBytes > MaxTextBytesPerPage ? throw TooLarge() : cost;

    private T? Resolve<T>(DictionaryToken dictionary, string key)
        where T : class, IToken =>
        dictionary.Data.TryGetValue(key, out var token) && DirectObjectFinder.TryGet(token, _scanner, out T? value) ? value : null;

    /// <summary>Bytes of content run and bytes of text shown. Both stay within the page limits, so products fit in a long.</summary>
    private readonly record struct Cost(long ContentBytes, long TextBytes)
    {
        public static Cost operator +(Cost a, Cost b) => new(a.ContentBytes + b.ContentBytes, a.TextBytes + b.TextBytes);

        public static Cost operator *(Cost cost, int times) => new(cost.ContentBytes * times, cost.TextBytes * times);
    }

    private sealed class FormKeyComparer : IEqualityComparer<(IndirectReference Form, DictionaryToken? Resources)>
    {
        public bool Equals((IndirectReference Form, DictionaryToken? Resources) x, (IndirectReference Form, DictionaryToken? Resources) y) =>
            x.Form.Equals(y.Form) && ReferenceEquals(x.Resources, y.Resources);

        public int GetHashCode((IndirectReference Form, DictionaryToken? Resources) key) =>
            HashCode.Combine(key.Form, key.Resources is null ? 0 : RuntimeHelpers.GetHashCode(key.Resources));
    }

    /// <summary>
    /// What a content stream contains, from a light scan of its syntax: its size, the bytes inside its text strings, and
    /// how often it draws each named XObject. Inline image data is skipped, so binary bytes are not read as operators.
    /// </summary>
    internal sealed record ContentStats(long ContentBytes, long TextBytes, IReadOnlyList<(byte[] Name, int Count)> Draws)
    {
        public static ContentStats Read(ReadOnlySpan<byte> data)
        {
            long text = 0;
            var draws = new Dictionary<string, (byte[] Name, int Count)>(StringComparer.Ordinal);
            byte[]? lastName = null;
            var i = 0;

            while (i < data.Length)
            {
                var c = data[i];
                if (IsWhitespace(c))
                {
                    i++;
                    continue;
                }

                switch (c)
                {
                    case (byte)'%':
                        while (i < data.Length && data[i] is not ((byte)'\r' or (byte)'\n'))
                        {
                            i++;
                        }

                        break;

                    case (byte)'(':
                        text += SkipLiteralString(data, ref i);
                        lastName = null;
                        break;

                    case (byte)'<' when i + 1 < data.Length && data[i + 1] == (byte)'<':
                        i += 2;
                        break;

                    case (byte)'<':
                        var close = data[i..].IndexOf((byte)'>');
                        var end = close < 0 ? data.Length : i + close;
                        text += (end - i) / 2;
                        i = end + 1;
                        lastName = null;
                        break;

                    case (byte)'/':
                        var start = ++i;
                        while (i < data.Length && IsRegular(data[i]))
                        {
                            i++;
                        }

                        lastName = DecodeName(data[start..i]);
                        break;

                    default:
                        var tokenStart = i;
                        while (i < data.Length && IsRegular(data[i]))
                        {
                            i++;
                        }

                        if (i == tokenStart)
                        {
                            i++; // a lone delimiter: ">", "[", "]", "{", "}" or a stray ")"
                            break;
                        }

                        var token = data[tokenStart..i];
                        if (token.SequenceEqual("Do"u8) && lastName is not null)
                        {
                            var key = Convert.ToHexString(lastName);
                            draws[key] = (lastName, draws.TryGetValue(key, out var seen) ? seen.Count + 1 : 1);
                        }
                        else if (token.SequenceEqual("ID"u8))
                        {
                            i = SkipInlineImage(data, i);
                        }

                        lastName = null;
                        break;
                }
            }

            return new ContentStats(data.Length, text, draws.Values.ToList());
        }

        /// <summary>Skips a "(…)" string, which may contain balanced parentheses and backslash escapes; returns its length.</summary>
        private static long SkipLiteralString(ReadOnlySpan<byte> data, ref int i)
        {
            long length = 0;
            var depth = 0;
            for (; i < data.Length; i++)
            {
                switch (data[i])
                {
                    case (byte)'\\':
                        i++;
                        length++;
                        break;
                    case (byte)'(':
                        if (depth++ > 0)
                        {
                            length++;
                        }

                        break;
                    case (byte)')':
                        if (--depth == 0)
                        {
                            i++;
                            return length;
                        }

                        length++;
                        break;
                    default:
                        length++;
                        break;
                }
            }

            return length;
        }

        /// <summary>Inline image data follows "ID" and runs until "EI" between whitespace.</summary>
        private static int SkipInlineImage(ReadOnlySpan<byte> data, int i)
        {
            for (var j = i + 1; j + 1 < data.Length; j++)
            {
                if (data[j] == (byte)'E' && data[j + 1] == (byte)'I' && IsWhitespace(data[j - 1])
                    && (j + 2 == data.Length || IsWhitespace(data[j + 2])))
                {
                    return j + 2;
                }
            }

            return data.Length;
        }

        /// <summary>"/F#20one" → the bytes of "F one".</summary>
        private static byte[] DecodeName(ReadOnlySpan<byte> raw)
        {
            if (raw.IndexOf((byte)'#') < 0)
            {
                return raw.ToArray();
            }

            var bytes = new List<byte>(raw.Length);
            for (var i = 0; i < raw.Length; i++)
            {
                if (raw[i] == (byte)'#' && i + 2 < raw.Length && IsHex(raw[i + 1]) && IsHex(raw[i + 2]))
                {
                    bytes.Add(Convert.ToByte(Encoding.ASCII.GetString(raw.Slice(i + 1, 2)), 16));
                    i += 2;
                }
                else
                {
                    bytes.Add(raw[i]);
                }
            }

            return [.. bytes];
        }

        private static bool IsHex(byte b) => b is >= (byte)'0' and <= (byte)'9' or >= (byte)'a' and <= (byte)'f' or >= (byte)'A' and <= (byte)'F';

        private static bool IsWhitespace(byte b) => b is 0 or 9 or 10 or 12 or 13 or 32;

        private static bool IsRegular(byte b) => !IsWhitespace(b) && b is not ((byte)'(' or (byte)')' or (byte)'<' or (byte)'>'
            or (byte)'[' or (byte)']' or (byte)'{' or (byte)'}' or (byte)'/' or (byte)'%');
    }
}
