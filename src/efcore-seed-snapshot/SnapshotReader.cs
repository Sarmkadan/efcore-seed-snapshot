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
        var rows = new List<SnapshotRow>(Math.Min(Math.Max(0, header.RowCount), 4096));
        var lineNumber = 1;
        while (await NextLineAsync(reader, cancellationToken).ConfigureAwait(false) is { } line)
        {
            lineNumber++;
            try
            {
                using var document = JsonDocument.Parse(line);
                rows.Add(ParseRow(document.RootElement, navigation: null));
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException($"Snapshot line {lineNumber} is not valid JSON: {ex.Message}", ex);
            }
            catch (InvalidDataException ex)
            {
                throw new InvalidDataException($"Snapshot line {lineNumber}: {ex.Message}", ex);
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
                || format.ValueKind != JsonValueKind.String
                || format.GetString() != SnapshotHeader.FormatName)
            {
                throw new InvalidDataException("Not an efcore-seed-snapshot file: missing or wrong format marker.");
            }

            var version = RequiredInt32(root, "version");
            if (version != SnapshotHeader.CurrentVersion)
            {
                throw new InvalidDataException($"Unsupported snapshot version {version}; this library reads version {SnapshotHeader.CurrentVersion}.");
            }

            var types = new SortedDictionary<string, int>(StringComparer.Ordinal);
            if (root.TryGetProperty("types", out var typesElement))
            {
                if (typesElement.ValueKind != JsonValueKind.Object)
                {
                    throw new InvalidDataException("Snapshot header field 'types' must be an object.");
                }

                foreach (var property in typesElement.EnumerateObject())
                {
                    if (property.Value.ValueKind != JsonValueKind.Number || !property.Value.TryGetInt32(out var count) || count < 0)
                    {
                        throw new InvalidDataException($"Snapshot header count for type '{property.Name}' must be a non-negative 32-bit integer.");
                    }

                    types[property.Name] = count;
                }
            }

            var rowCount = RequiredInt32(root, "rows");
            if (rowCount < 0)
            {
                throw new InvalidDataException("Snapshot header field 'rows' must not be negative.");
            }

            if (types.Count > 0)
            {
                long typeTotal = types.Values.Sum(count => (long)count);
                if (typeTotal != rowCount)
                {
                    throw new InvalidDataException($"Snapshot header 'types' add up to {typeTotal} rows but 'rows' declares {rowCount}; the header was edited or is corrupted.");
                }
            }

            return new SnapshotHeader(
                version,
                RequiredString(root, "schemaHash"),
                RequiredString(root, "root"),
                RequiredInt32(root, "seed"),
                rowCount,
                types);
        }
    }

    private static JsonElement Required(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value)
            ? value
            : throw new InvalidDataException($"Snapshot element is missing required field '{name}'.");

    private static int RequiredInt32(JsonElement element, string name)
    {
        var field = Required(element, name);
        if (field.ValueKind == JsonValueKind.Number && field.TryGetInt32(out var value))
        {
            return value;
        }

        throw new InvalidDataException($"Snapshot header field '{name}' must be a 32-bit integer.");
    }

    private static string RequiredString(JsonElement element, string name)
    {
        var value = Required(element, name);
        if (value.ValueKind != JsonValueKind.String)
        {
            throw new InvalidDataException($"Snapshot header field '{name}' must be a string.");
        }

        return value.GetString() ?? string.Empty;
    }

    private static SnapshotRow ParseRow(JsonElement element, string? navigation)
    {
        var where = navigation is null ? "row" : $"owned '{navigation}'";
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException($"Snapshot {where} must be a JSON object.");
        }

        var typeElement = Required(element, "type");
        if (typeElement.ValueKind != JsonValueKind.String)
        {
            throw new InvalidDataException($"Snapshot {where} field 'type' must be a string.");
        }

        var type = typeElement.GetString();
        if (string.IsNullOrWhiteSpace(type))
        {
            throw new InvalidDataException($"Snapshot {where} has an empty type.");
        }

        var row = new SnapshotRow(type);
        var values = Required(element, "values");
        if (values.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException($"Snapshot {where} field 'values' must be an object.");
        }

        foreach (var property in values.EnumerateObject())
        {
            row.Values[property.Name] = property.Value.Clone();
        }

        if (element.TryGetProperty("owned", out var owned))
        {
            if (owned.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException($"Snapshot {where} field 'owned' must be an object.");
            }

            foreach (var property in owned.EnumerateObject())
            {
                row.Owned[property.Name] = property.Value.ValueKind == JsonValueKind.Null ? null : ParseRow(property.Value, property.Name);
            }
        }

        return row;
    }
}
