using System.Text;

namespace KeyER;

/// <summary>
/// Explicit Save As with a temp file in the destination directory. A failed
/// write never truncates the existing document. Never autosaves source code.
/// </summary>
internal static class AtomicDocumentWriter
{
    internal static void WriteText(string destination, string text, Encoding? encoding = null,
        string? expectedStamp = null, bool expectAbsent = false)
    {
        if (string.IsNullOrWhiteSpace(destination))
            throw new ArgumentException("Не указан путь файла.", nameof(destination));

        var full = Path.GetFullPath(destination);
        var directory = Path.GetDirectoryName(full)
            ?? throw new IOException("Недопустимая папка.");
        var temporary = Path.Combine(directory,
            "." + Path.GetFileName(full) + "." + Guid.NewGuid().ToString("N") + ".tmp");

        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew,
                FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, encoding ?? SourceFileCodec.Utf8))
            {
                writer.Write(text);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            // Verify the last observed file immediately before replacement.
            // Never silently overwrite a changed or removed opened document.
            if (expectedStamp is not null &&
                (!File.Exists(full) || SourceFileCodec.Stamp(SourceFileCodec.ReadBounded(full)) != expectedStamp))
                throw new IOException("Файл изменился на диске.");
            if (expectAbsent && File.Exists(full))
                throw new IOException("Файл появился после выбора имени.");

            if (expectAbsent) File.Move(temporary, full);
            else if (expectedStamp is not null || File.Exists(full))
                File.Replace(temporary, full, destinationBackupFileName: null);
            else File.Move(temporary, full);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (IOException) { /* Original failure must not be masked. */ }
            catch (UnauthorizedAccessException) { /* Best effort cleanup. */ }
        }
    }
}
