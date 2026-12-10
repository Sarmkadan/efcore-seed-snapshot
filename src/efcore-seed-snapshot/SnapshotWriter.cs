using System.Buffers;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace EfCoreSeedSnapshot;

/// <summary>
/// Writes snapshots as ordered JSON lines: one header line, then one line per row.
/// The writer adds no timestamps or machine data, so identical input yields identical bytes.
/// </summary>
public static class SnapshotWriter
{
    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Indented = false,
    };

    /// <summary>Writes a snapshot to a file, creating the directory if needed and replacing any existing file.</summary>
    public static async Task WriteAsync(string path, SeedSnapshotDocument document, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temp = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous))
            {
                await WriteAsync(stream, document, cancellationToken).ConfigureAwait(false);
            }

            File.Move(temp, fullPath, overwrite: true);
        }
        catch
        {
            TryDeleteTempFile(temp);
            throw;
        }
    }

    private static void TryDeleteTempFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Writes a snapshot to a stream. The stream is left open.</summary>
    public static async Task WriteAsync(Stream stream, SeedSnapshotDocument document, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(document);
        var buffer = new ArrayBufferWriter<byte>();
        WriteLine(buffer, w => WriteHeader(w, document.Header));
        await FlushAsync(stream, buffer, cancellationToken).ConfigureAwait(false);
        foreach (var row in document.Rows)
        {
            WriteLine(buffer, w => WriteRow(w, row));
            if (buffer.WrittenCount > 64 * 1024)
            {
                await FlushAsync(stream, buffer, cancellationToken).ConfigureAwait(false);
            }
        }

        await FlushAsync(stream, buffer, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task FlushAsync(Stream stream, ArrayBufferWriter<byte> buffer, CancellationToken cancellationToken)
    {
        await stream.WriteAsync(buffer.WrittenMemory, cancellationToken).ConfigureAwait(false);
        buffer.ResetWrittenCount();
    }

    private static void WriteLine(ArrayBufferWriter<byte> buffer, Action<Utf8JsonWriter> write)
    {
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            write(writer);
        }

        buffer.Write("\n"u8);
    }

    private static void WriteHeader(Utf8JsonWriter writer, SnapshotHeader header)
    {
        writer.WriteStartObject();
        writer.WriteString("format", SnapshotHeader.FormatName);
        writer.WriteNumber("version", header.Version);
        writer.WriteString("schemaHash", header.SchemaHash);
        writer.WriteString("root", header.RootType);
        writer.WriteNumber("seed", header.Seed);
        writer.WriteNumber("rows", header.RowCount);
        writer.WriteStartObject("types");
        foreach (var pair in header.Types.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            writer.WriteNumber(pair.Key, pair.Value);
        }

        writer.WriteEndObject();
        writer.WriteEndObject();
    }

    private static void WriteRow(Utf8JsonWriter writer, SnapshotRow row)
    {
        writer.WriteStartObject();
        writer.WriteString("type", row.EntityType);
        WriteRowBody(writer, row);
        writer.WriteEndObject();
    }

    private static void WriteRowBody(Utf8JsonWriter writer, SnapshotRow row)
    {
        writer.WriteStartObject("values");
        foreach (var pair in row.Values)
        {
            writer.WritePropertyName(pair.Key);
            pair.Value.WriteTo(writer);
        }

        writer.WriteEndObject();
        if (row.Owned.Count == 0)
        {
            return;
        }

        writer.WriteStartObject("owned");
        foreach (var pair in row.Owned)
        {
            if (pair.Value is null)
            {
                writer.WriteNull(pair.Key);
                continue;
            }

            writer.WriteStartObject(pair.Key);
            writer.WriteString("type", pair.Value.EntityType);
            WriteRowBody(writer, pair.Value);
            writer.WriteEndObject();
        }

        writer.WriteEndObject();
    }
}
