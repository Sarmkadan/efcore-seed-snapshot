using Microsoft.EntityFrameworkCore;

namespace EfCoreSeedSnapshot;

/// <summary>
/// Entry points for capturing a database subset into a snapshot file and applying it to a context.
/// </summary>
public static class SeedSnapshot
{
    /// <summary>
    /// Captures the subset described by <paramref name="plan"/> from <paramref name="context"/> and writes it to <paramref name="path"/>.
    /// The context must be a tracking context; captured entities stay tracked by it.
    /// </summary>
    public static async Task<CaptureResult> CaptureAsync(DbContext context, SubsetPlan plan, string path, CancellationToken cancellationToken = default)
    {
        var document = await CaptureDocumentAsync(context, plan, cancellationToken).ConfigureAwait(false);
        await SnapshotWriter.WriteAsync(path, document, cancellationToken).ConfigureAwait(false);
        return ToResult(document);
    }

    /// <summary>Captures a subset and writes it to a stream.</summary>
    public static async Task<CaptureResult> CaptureAsync(DbContext context, SubsetPlan plan, Stream output, CancellationToken cancellationToken = default)
    {
        var document = await CaptureDocumentAsync(context, plan, cancellationToken).ConfigureAwait(false);
        await SnapshotWriter.WriteAsync(output, document, cancellationToken).ConfigureAwait(false);
        return ToResult(document);
    }

    /// <summary>Captures a subset into memory without writing it anywhere.</summary>
    public static Task<SeedSnapshotDocument> CaptureDocumentAsync(DbContext context, SubsetPlan plan, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(plan);
        return SnapshotCapture.CaptureAsync(context, plan, cancellationToken);
    }

    /// <summary>Reads the snapshot at <paramref name="path"/> and inserts its rows through <paramref name="context"/>.</summary>
    /// <remarks>
    /// Applying clears the context's change tracker. Entities that are tracked but unchanged are detached silently.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The context has Added, Modified or Deleted entities that were not saved. Nothing is applied and they stay tracked.</exception>
    public static async Task<ApplyResult> ApplyAsync(DbContext context, string path, ApplyOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        var document = await SnapshotReader.ReadAsync(path, cancellationToken).ConfigureAwait(false);
        return await ApplyAsync(context, document, options, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Inserts the rows of an in-memory snapshot through <paramref name="context"/>.</summary>
    /// <remarks>
    /// Applying clears the context's change tracker. Entities that are tracked but unchanged are detached silently.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The context has Added, Modified or Deleted entities that were not saved. Nothing is applied and they stay tracked.</exception>
    public static Task<ApplyResult> ApplyAsync(DbContext context, SeedSnapshotDocument document, ApplyOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(document);
        return new SnapshotApplier(context, options ?? new ApplyOptions()).ApplyAsync(document, cancellationToken);
    }

    private static CaptureResult ToResult(SeedSnapshotDocument document) =>
        new(document.Header.SchemaHash, document.Header.RowCount, document.Header.Types);
}
