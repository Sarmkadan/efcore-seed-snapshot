namespace EfCoreSeedSnapshot;

/// <summary>
/// Limits applied while reading a snapshot. Snapshots can come from untrusted sources, so these bound memory use.
/// </summary>
public sealed class SnapshotReadOptions
{
    /// <summary>Gets the maximum length of one line in characters, excluding its terminator. A longer line makes the read throw <see cref="InvalidDataException"/>.</summary>
    public int MaxLineLength { get; init; } = 16 * 1024 * 1024;

    /// <summary>Gets the maximum number of row lines accepted. Reading more makes it throw <see cref="InvalidDataException"/>.</summary>
    public int MaxRows { get; init; } = 50_000_000;
}
