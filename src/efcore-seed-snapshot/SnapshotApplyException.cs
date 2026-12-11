namespace EfCoreSeedSnapshot;

/// <summary>
/// Thrown when saving a phase of a snapshot apply fails at the database. The message names the entity type and the
/// phase, followed by the message of the innermost exception, which carries the provider's text such as the violated
/// constraint.
/// </summary>
public sealed class SnapshotApplyException : InvalidOperationException
{
    /// <summary>Creates the exception.</summary>
    public SnapshotApplyException()
        : this(string.Empty)
    {
    }

    /// <summary>Creates the exception.</summary>
    public SnapshotApplyException(string message)
        : base(message)
    {
        Phase = string.Empty;
    }

    /// <summary>Creates the exception.</summary>
    public SnapshotApplyException(string message, Exception innerException)
        : base(message, innerException)
    {
        Phase = string.Empty;
    }

    /// <summary>
    /// Creates the exception for a failed phase. The message is built from <paramref name="entityType"/>,
    /// <paramref name="rowCount"/> and the innermost message of <paramref name="inner"/>.
    /// </summary>
    /// <param name="entityType">The entity type whose rows were being inserted, or <c>null</c> for the deferred-update phase.</param>
    /// <param name="phase"><c>"insert"</c> or <c>"deferred-update"</c>.</param>
    /// <param name="rowCount">Rows in the failed phase: snapshot rows of the type, or distinct rows with deferred foreign keys.</param>
    /// <param name="inner">The exception thrown by the database save. It is kept as <see cref="Exception.InnerException"/>.</param>
    public SnapshotApplyException(string? entityType, string phase, int rowCount, Exception inner)
        : base(BuildMessage(entityType, phase, rowCount, inner), inner)
    {
        EntityType = entityType;
        Phase = phase;
        RowCount = rowCount;
    }

    /// <summary>Gets the CLR full name of the entity type being inserted, or <c>null</c> in the deferred-update phase.</summary>
    public string? EntityType { get; }

    /// <summary>Gets the failed phase: <c>"insert"</c> or <c>"deferred-update"</c>. Empty when the exception was created without a phase.</summary>
    public string Phase { get; }

    /// <summary>Gets the number of rows in the failed phase. Zero when the exception was created without a phase.</summary>
    public int RowCount { get; }

    private static string BuildMessage(string? entityType, string phase, int rowCount, Exception inner)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(phase);
        ArgumentNullException.ThrowIfNull(inner);

        var detail = Innermost(inner).Message;
        return entityType is null
            ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Failed to apply {rowCount} deferred updates: {detail}")
            : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Failed to insert {rowCount} {entityType} rows: {detail}");
    }

    private static Exception Innermost(Exception exception)
    {
        var current = exception;
        while (current.InnerException is { } next)
        {
            current = next;
        }

        return current;
    }
}
