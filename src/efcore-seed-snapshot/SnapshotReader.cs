using System.Text;
using System.Text.Json;

namespace EfCoreSeedSnapshot;

/// <summary>
/// Reads JSON-lines snapshots produced by <see cref="SnapshotWriter"/> and validates their structure.
/// </summary>
public static class SnapshotReader
{
    /// <summary>Reads a snapshot file.</summary>
    public static async Task<SeedSnapshotDocument> ReadAsync(string path, CancellationToken cancellationToken = default) =>
        await ReadAsync(path, options: null, cancellationToken).ConfigureAwait(false);

    /// <summary>Reads a snapshot file, applying the given limits; <c>null</c> uses the defaults of <see cref="SnapshotReadOptions"/>.</summary>
    public static async Task<SeedSnapshotDocument> ReadAsync(string path, SnapshotReadOptions? options, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return await ReadAsync(stream, options, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads only the header line of a snapshot file.</summary>
    public static async Task<SnapshotHeader> ReadHeaderAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using var reader = new StreamReader(path);
        var lines = new BoundedLineReader(reader, new SnapshotReadOptions().MaxLineLength);
        var line = await NextLineAsync(lines, 1, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidDataException("Snapshot is empty.");
        return ParseHeader(line);
    }

    /// <summary>Reads a snapshot from a stream. The stream is left open.</summary>
    public static async Task<SeedSnapshotDocument> ReadAsync(Stream stream, CancellationToken cancellationToken = default) =>
        await ReadAsync(stream, options: null, cancellationToken).ConfigureAwait(false);

    /// <summary>Reads a snapshot from a stream, applying the given limits; <c>null</c> uses the defaults of <see cref="SnapshotReadOptions"/>. The stream is left open.</summary>
    public static async Task<SeedSnapshotDocument> ReadAsync(Stream stream, SnapshotReadOptions? options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        options ??= new SnapshotReadOptions();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxLineLength);
        ArgumentOutOfRangeException.ThrowIfNegative(options.MaxRows);

        using var reader = new StreamReader(stream, leaveOpen: true);
        var lines = new BoundedLineReader(reader, options.MaxLineLength);
        var headerLine = await NextLineAsync(lines, 1, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidDataException("Snapshot is empty.");
        var header = ParseHeader(headerLine);
        var rows = new List<SnapshotRow>(Math.Clamp(header.RowCount, 0, 4096));
        var lineNumber = 1;
        while (await NextLineAsync(lines, lineNumber + 1, cancellationToken).ConfigureAwait(false) is { } line)
        {
            lineNumber++;
            if (rows.Count == header.RowCount)
            {
                throw new InvalidDataException($"Snapshot header declares {header.RowCount} rows but more were found; the file is truncated or was edited.");
            }

            if (rows.Count == options.MaxRows)
            {
                throw new InvalidDataException($"Snapshot has more than {options.MaxRows} rows; raise {nameof(SnapshotReadOptions)}.{nameof(SnapshotReadOptions.MaxRows)} to read it.");
            }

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

    /// <summary>Returns the next non-blank line, or <c>null</c> at end of input. <paramref name="lineNumber"/> is used only in error messages.</summary>
    private static async Task<string?> NextLineAsync(BoundedLineReader lines, int lineNumber, CancellationToken cancellationToken)
    {
        while (await lines.ReadLineAsync(lineNumber, cancellationToken).ConfigureAwait(false) is { } line)
        {
            if (!string.IsNullOrWhiteSpace(line))
            {
                return line;
            }
        }

        return null;
    }

    /// <summary>
    /// Reads lines from a <see cref="StreamReader"/> and fails as soon as a line exceeds the limit, instead of
    /// buffering an unbounded line. Lines end at '\n', '\r' or "\r\n"; the terminator is not included.
    /// </summary>
    private sealed class BoundedLineReader
    {
        private readonly StreamReader _reader;
        private readonly int _maxLength;
        private readonly char[] _chunk = new char[8192];
        private readonly StringBuilder _line = new();
        private int _position;
        private int _length;

        public BoundedLineReader(StreamReader reader, int maxLength)
        {
            _reader = reader;
            _maxLength = maxLength;
        }

        /// <summary>Returns the next line, or <c>null</c> at end of input.</summary>
        public async Task<string?> ReadLineAsync(int lineNumber, CancellationToken cancellationToken)
        {
            _line.Clear();
            while (true)
            {
                if (_position == _length)
                {
                    _length = await _reader.ReadAsync(_chunk.AsMemory(), cancellationToken).ConfigureAwait(false);
                    _position = 0;
                    if (_length == 0)
                    {
                        return _line.Length > 0 ? _line.ToString() : null;
                    }
                }

                if (AppendToTerminator(lineNumber))
                {
                    return _line.ToString();
                }
            }
        }

        /// <summary>Appends buffered characters up to the next terminator; returns <c>true</c> when a terminator was consumed.</summary>
        private bool AppendToTerminator(int lineNumber)
        {
            var pending = _chunk.AsSpan(_position, _length - _position);
            var terminator = pending.IndexOfAny('\r', '\n');
            var take = terminator < 0 ? pending.Length : terminator;
            if (_line.Length + take > _maxLength)
            {
                throw new InvalidDataException($"Snapshot line {lineNumber} exceeds the maximum length of {_maxLength} characters.");
            }

            _line.Append(pending[..take]);
            if (terminator < 0)
            {
                _position = _length;
                return false;
            }

            _position += terminator + 1;
            return true;
        }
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
