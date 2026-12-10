using System.Text.Json;

namespace EfCoreSeedSnapshot;

/// <summary>
/// Reads JSON-lines snapshots produced by <see cref="SnapshotWriter"/> and validates their structure.
/// </summary>
public static class SnapshotReader
{
    /// <summary>Reads a snapshot file.</summary>
    public static async Task<SeedSnapshotDocument> ReadAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return await ReadAsync(stream, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads only the header line of a snapshot file.</summary>
    public static async Task<SnapshotHeader> ReadHeaderAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using var reader = new StreamReader(path);
        var line = await NextLineAsync(reader, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidDataException("Snapshot is empty.");
        return ParseHeader(line);
    }

    /// <summary>Reads a snapshot from a stream. The stream is left open.</summary>
    public static async Task<SeedSnapshotDocument> ReadAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var reader = new StreamReader(stream, leaveOpen: true);
        var headerLine = await NextLineAsync(reader, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidDataException("Snapshot is empty.");
        var header = ParseHeader(headerLine);
        var rows = new List<SnapshotRow>(header.RowCount);
        var lineNumber = 1;
        while (await NextLineAsync(reader, cancellationToken).ConfigureAwait(false) is { } line)
        {
            lineNumber++;
            try
            {
                using var document = JsonDocument.Parse(line);
                rows.Add(ParseRow(document.RootElement));
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException($"Snapshot line {lineNumber} is not valid JSON: {ex.Message}", ex);
            }
        }

        if (rows.Count != header.RowCount)
        {
            throw new InvalidDataException($"Snapshot header declares {header.RowCount} rows but {rows.Count} were found; the file is truncated or was edited.");
        }

        return new SeedSnapshotDocument(header, rows);
    }

    private static async Task<string?> NextLineAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            if (!string.IsNullOrWhiteSpace(line))
            {
                return line;
            }
        }

        return null;
    }

    private static SnapshotHeader ParseHeader(string line)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(line);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Snapshot header is not valid JSON.", ex);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("format", out var format)
                || format.GetString() != SnapshotHeader.FormatName)
            {
                throw new InvalidDataException("Not an efcore-seed-snapshot file: missing or wrong format marker.");
            }

            var version = Required(root, "version").GetInt32();
            if (version != SnapshotHeader.CurrentVersion)
            {
                throw new InvalidDataException($"Unsupported snapshot version {version}; this library reads version {SnapshotHeader.CurrentVersion}.");
            }

            var types = new SortedDictionary<string, int>(StringComparer.Ordinal);
            if (root.TryGetProperty("types", out var typesElement))
            {
                foreach (var property in typesElement.EnumerateObject())
                {
                    types[property.Name] = property.Value.GetInt32();
                }
            }

            return new SnapshotHeader(
                version,
                Required(root, "schemaHash").GetString() ?? string.Empty,
                Required(root, "root").GetString() ?? string.Empty,
                Required(root, "seed").GetInt32(),
                Required(root, "rows").GetInt32(),
                types);
        }
    }

    private static JsonElement Required(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value)
            ? value
            : throw new InvalidDataException($"Snapshot element is missing required field '{name}'.");

    private static SnapshotRow ParseRow(JsonElement element)
    {
        var type = Required(element, "type").GetString();
        if (string.IsNullOrWhiteSpace(type))
        {
            throw new InvalidDataException("Snapshot row has an empty type.");
        }

        var row = new SnapshotRow(type);
        foreach (var property in Required(element, "values").EnumerateObject())
        {
            row.Values[property.Name] = property.Value.Clone();
        }

        if (element.TryGetProperty("owned", out var owned))
        {
            foreach (var property in owned.EnumerateObject())
            {
                row.Owned[property.Name] = property.Value.ValueKind == JsonValueKind.Null ? null : ParseRow(property.Value);
            }
        }

        return row;
    }
}
