using System.Text.Json;

namespace EfCoreSeedSnapshot;

/// <summary>
/// One captured entity: its EF entity type name, scalar values (JSON) and owned references.
/// Keys of both dictionaries are kept in ordinal order so serialized output is stable.
/// </summary>
public sealed class SnapshotRow
{
    /// <summary>Creates an empty row for the given entity type.</summary>
    public SnapshotRow(string entityType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entityType);
        EntityType = entityType;
    }

    /// <summary>Gets the EF entity type name (<c>IEntityType.Name</c>).</summary>
    public string EntityType { get; }

    /// <summary>Gets scalar property values, including keys, foreign keys and shadow properties.</summary>
    public SortedDictionary<string, JsonElement> Values { get; } = new(StringComparer.Ordinal);

    /// <summary>Gets owned reference navigations; a <c>null</c> value means the owned instance was absent.</summary>
    public SortedDictionary<string, SnapshotRow?> Owned { get; } = new(StringComparer.Ordinal);
}

/// <summary>
/// First line of a snapshot file.
/// </summary>
/// <param name="Version">Format version.</param>
/// <param name="SchemaHash">Hash of the EF model the snapshot was captured from.</param>
/// <param name="RootType">Entity type name of the plan root.</param>
/// <param name="Seed">Anonymization seed used during capture.</param>
/// <param name="RowCount">Number of entity rows that follow the header.</param>
/// <param name="Types">Row count per entity type.</param>
public sealed record SnapshotHeader(
    int Version,
    string SchemaHash,
    string RootType,
    int Seed,
    int RowCount,
    IReadOnlyDictionary<string, int> Types)
{
    /// <summary>Format marker written into every header.</summary>
    public const string FormatName = "efcore-seed-snapshot";

    /// <summary>Current format version.</summary>
    public const int CurrentVersion = 1;
}

/// <summary>
/// A parsed snapshot: header plus rows in insert order.
/// </summary>
/// <param name="Header">Snapshot header.</param>
/// <param name="Rows">Rows, parents before children.</param>
public sealed record SeedSnapshotDocument(SnapshotHeader Header, IReadOnlyList<SnapshotRow> Rows);

/// <summary>Outcome of a capture.</summary>
/// <param name="SchemaHash">Model hash written into the header.</param>
/// <param name="RowCount">Total rows written.</param>
/// <param name="RowsPerType">Rows per entity type.</param>
public sealed record CaptureResult(string SchemaHash, int RowCount, IReadOnlyDictionary<string, int> RowsPerType);

/// <summary>Outcome of an apply.</summary>
/// <param name="RowCount">Total rows inserted.</param>
/// <param name="DeferredUpdates">Rows updated in the second phase to close foreign key cycles.</param>
/// <param name="RowsPerType">Rows per entity type.</param>
public sealed record ApplyResult(int RowCount, int DeferredUpdates, IReadOnlyDictionary<string, int> RowsPerType);

/// <summary>Options for <see cref="SeedSnapshot.ApplyAsync(Microsoft.EntityFrameworkCore.DbContext, string, ApplyOptions?, CancellationToken)"/>.</summary>
public sealed class ApplyOptions
{
    /// <summary>Gets or sets how primary keys are handled. Default <see cref="EfCoreSeedSnapshot.KeyStrategy.Preserve"/>.</summary>
    public KeyStrategy KeyStrategy { get; set; } = KeyStrategy.Preserve;

    /// <summary>Gets or sets whether to refuse snapshots captured from a different model. Default <c>true</c>.</summary>
    public bool VerifySchemaHash { get; set; } = true;

    /// <summary>
    /// Gets or sets whether the header's row count, per-type counts and root type are checked against the rows and the
    /// target model before anything is inserted. A mismatch throws <see cref="InvalidOperationException"/>. Default <c>true</c>.
    /// </summary>
    public bool VerifyHeader { get; set; } = true;

    /// <summary>
    /// Gets or sets whether identity sequences are advanced past the largest key of each preserved table after the apply.
    /// Only PostgreSQL (Npgsql) and SQL Server are affected; other providers ignore it. Default <c>true</c>.
    /// </summary>
    public bool ReseedIdentities { get; set; } = true;

    /// <summary>
    /// Gets or sets whether the apply runs in a single transaction, so a failure leaves no rows behind.
    /// When the context already has a current transaction, that transaction is reused and neither committed nor
    /// rolled back by the apply, even on failure. When <c>false</c>, each entity type is committed on its own.
    /// Default <c>true</c>.
    /// </summary>
    public bool UseTransaction { get; set; } = true;
}

/// <summary>Thrown when a snapshot was captured from a model that differs from the target context's model.</summary>
public sealed class SchemaMismatchException : InvalidOperationException
{
    /// <summary>Creates the exception.</summary>
    public SchemaMismatchException(string expected, string actual)
        : base($"Snapshot schema hash {expected} does not match the target model hash {actual}. Recapture the snapshot or disable ApplyOptions.VerifySchemaHash.")
    {
        Expected = expected;
        Actual = actual;
    }

    /// <summary>Creates the exception.</summary>
    public SchemaMismatchException()
        : this(string.Empty, string.Empty)
    {
    }

    /// <summary>Creates the exception.</summary>
    public SchemaMismatchException(string message)
        : base(message)
    {
        Expected = string.Empty;
        Actual = string.Empty;
    }

    /// <summary>Creates the exception.</summary>
    public SchemaMismatchException(string message, Exception innerException)
        : base(message, innerException)
    {
        Expected = string.Empty;
        Actual = string.Empty;
    }

    /// <summary>Gets the hash stored in the snapshot.</summary>
    public string Expected { get; }

    /// <summary>Gets the hash of the target model.</summary>
    public string Actual { get; }
}
