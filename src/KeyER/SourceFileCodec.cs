using System.Security.Cryptography;
using System.Text;

namespace KeyER;

internal sealed record SourceFileSnapshot(string Text, string Stamp, Encoding Encoding, string NewLine);

internal static class SourceFileCodec
{
    internal const int MaximumBytes = 10_000_000;
    internal static readonly Encoding Utf8 = new UTF8Encoding(false, true);

    internal static string Stamp(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    internal static byte[] ReadBounded(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > MaximumBytes) throw new IOException("Файл превышает 10 МБ.");
        using var buffer = new MemoryStream((int)stream.Length);
        stream.CopyTo(buffer);
        if (buffer.Length > MaximumBytes) throw new IOException("Файл превышает 10 МБ.");
        return buffer.ToArray();
    }

    internal static SourceFileSnapshot Read(string path)
    {
        var bytes = ReadBounded(path);
        Encoding encoding = Utf8;
        int skip = 0;
        foreach (var candidate in new Encoding[]
        {
            new UTF32Encoding(false, true, true), new UTF32Encoding(true, true, true),
            new UTF8Encoding(true, true), new UnicodeEncoding(false, true, true),
            new UnicodeEncoding(true, true, true)
        })
        {
            var bom = candidate.GetPreamble();
            if (!bytes.AsSpan().StartsWith(bom)) continue;
            encoding = candidate;
            skip = bom.Length;
            break;
        }
        var text = encoding.GetString(bytes, skip, bytes.Length - skip);
        if (text.Contains('\0') || !UnicodeElements.IsWellFormed(text))
            throw new InvalidDataException("Файл не является корректным текстом.");
        // Preserve a uniform line ending convention; mixed input is normalized
        // to its first line ending, documented in Editor Pro.
        var firstBreak = text.IndexOfAny(['\r', '\n']);
        var newline = firstBreak < 0 ? "\n" :
            text[firstBreak] == '\n' ? "\n" :
            firstBreak + 1 < text.Length && text[firstBreak + 1] == '\n' ? "\r\n" : "\r";
        return new(text.Replace("\r\n", "\n").Replace('\r', '\n'), Stamp(bytes), encoding, newline);
    }

    internal static string WithNewLines(string value, string newline) =>
        value.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", newline);
}
