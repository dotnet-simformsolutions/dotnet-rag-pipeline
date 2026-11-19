using System.Buffers;
using System.IO.Compression;
using System.Runtime.InteropServices;
using UglyToad.PdfPig.Filters;
using UglyToad.PdfPig.Parser.Parts;
using UglyToad.PdfPig.Tokenization.Scanner;
using UglyToad.PdfPig.Tokens;

namespace RagPoc.Infrastructure.Documents;

/// <summary>
/// Decodes PDF streams without ever producing more than a given number of bytes. PDF streams are usually compressed, and
/// a few kilobytes of Flate data can expand to gigabytes; PdfPig decodes a stream completely before using it, so sizes are
/// checked here first.
/// </summary>
internal static class PdfStreams
{
    /// <summary>
    /// Worst-case expansion of the filters other than Flate. ASCIIHex and ASCII85 only shrink data; run-length data expands
    /// at most 64 times; LZW, with 12-bit codes, at most about 1,400 times.
    /// </summary>
    private static double Expansion(string filter) => filter switch
    {
        "ASCIIHexDecode" or "AHx" or "ASCII85Decode" or "A85" => 1,
        "RunLengthDecode" or "RL" => 64,
        "LZWDecode" or "LZW" => 1400,
        _ => double.PositiveInfinity,
    };

    private static bool IsFlate(string filter) => filter is "FlateDecode" or "Fl";

    /// <summary>The stream's filters, in the order they are applied when decoding.</summary>
    public static List<string> Filters(StreamToken stream, IPdfTokenScanner scanner)
    {
        var filters = new List<string>();
        if (!stream.StreamDictionary.Data.TryGetValue("Filter", out var value))
        {
            return filters;
        }

        if (DirectObjectFinder.TryGet(value, scanner, out NameToken? single))
        {
            filters.Add(single.Data);
        }
        else if (DirectObjectFinder.TryGet(value, scanner, out ArrayToken? chain))
        {
            foreach (var item in chain.Data)
            {
                if (DirectObjectFinder.TryGet(item, scanner, out NameToken? name))
                {
                    filters.Add(name.Data);
                }
            }
        }

        return filters;
    }

    /// <summary>
    /// The decoded size of a stream as far as Flate expansion goes, or null when it is larger than <paramref name="maxBytes"/>.
    /// Only Flate is decoded, by counting; a stream with other filters (images: DCT, JPX, CCITT…) counts at its stored size.
    /// </summary>
    public static long? DecodedLength(StreamToken stream, long maxBytes, IPdfTokenScanner scanner)
    {
        var filters = Filters(stream, scanner);
        if (filters.Count == 0 || !filters.Any(IsFlate))
        {
            return stream.Data.Length <= maxBytes ? stream.Data.Length : null;
        }

        // Stages before the first Flate (ASCII85 or hex wrapping) are decoded for real: they only shrink data.
        var data = stream.Data;
        var index = 0;
        for (; !IsFlate(filters[index]); index++)
        {
            if (Expansion(filters[index]) > 1)
            {
                return stream.Data.Length <= maxBytes ? stream.Data.Length : null;
            }

            data = DecodeWithPdfPig(data, filters[index], stream, index);
        }

        return Inflate(data, maxBytes, output: null, out var length) ? length : null;
    }

    /// <summary>
    /// Decodes a stream completely, or returns null when the result would be larger than <paramref name="maxBytes"/>.
    /// Filters that PdfPig can't decode for page content (image codecs) leave the data as stored.
    /// </summary>
    public static byte[]? Decode(StreamToken stream, long maxBytes, IPdfTokenScanner scanner)
    {
        var data = stream.Data;
        var filters = Filters(stream, scanner);
        for (var index = 0; index < filters.Count; index++)
        {
            var filter = filters[index];
            if (IsFlate(filter))
            {
                using var output = new MemoryStream();
                if (!Inflate(data, maxBytes, output, out _))
                {
                    return null;
                }

                data = output.ToArray();
                continue;
            }

            var expansion = Expansion(filter);
            if (double.IsPositiveInfinity(expansion))
            {
                break;
            }

            if (data.Length * expansion > maxBytes)
            {
                return null;
            }

            data = DecodeWithPdfPig(data, filter, stream, index);
        }

        return data.Length <= maxBytes ? data.ToArray() : null;
    }

    private static Memory<byte> DecodeWithPdfPig(Memory<byte> data, string filter, StreamToken stream, int index)
    {
        var decoder = DefaultFilterProvider.Instance.GetNamedFilters([NameToken.Create(filter)])[0];
        return decoder.Decode(data, stream.StreamDictionary, DefaultFilterProvider.Instance, index);
    }

    /// <summary>
    /// Inflates Flate data the way PdfPig does (the two-byte zlib header is skipped), writing to <paramref name="output"/>
    /// when given. Returns false as soon as more than <paramref name="maxBytes"/> come out. Damaged or truncated data ends
    /// the stream early, as in PDF readers, and is not an error here.
    /// </summary>
    private static bool Inflate(ReadOnlyMemory<byte> data, long maxBytes, Stream? output, out long length)
    {
        length = 0;
        if (data.Length <= 2)
        {
            return true;
        }

        var input = MemoryMarshal.TryGetArray(data[2..], out var segment)
            ? new MemoryStream(segment.Array!, segment.Offset, segment.Count, writable: false)
            : new MemoryStream(data[2..].ToArray(), writable: false);

        var buffer = ArrayPool<byte>.Shared.Rent(81920);
        try
        {
            using var deflate = new DeflateStream(input, CompressionMode.Decompress);
            int read;
            while ((read = deflate.Read(buffer)) > 0)
            {
                length += read;
                if (length > maxBytes)
                {
                    return false;
                }

                output?.Write(buffer, 0, read);
            }
        }
        catch (InvalidDataException)
        {
            // Damaged data: keep what was decoded so far.
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        return true;
    }
}
