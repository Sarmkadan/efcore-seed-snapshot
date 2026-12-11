using System.Text.Json;
using EfCoreSeedSnapshot.Tool;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace EfCoreSeedSnapshot.Tests;

public sealed class CancellationTests : IDisposable
{
    private readonly SqliteDatabase _source = new();
    private readonly SqliteDatabase _target = new();
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "efcore-seed-snapshot-tests", Guid.NewGuid().ToString("N"));

    public CancellationTests()
    {
        using var context = _source.CreateContext();
        ShopData.Seed(context);
    }

    public void Dispose()
    {
        _source.Dispose();
        _target.Dispose();
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private static SubsetPlan Plan() => SubsetPlan.Create().Root<Order>(q => q.Where(o => o.Id <= 2)).MaxDepth(1).Build();

    private async Task<string> CaptureToFileAsync(string name = "snapshot.jsonl")
    {
        var path = Path.Combine(_directory, name);
        await using var context = _source.CreateContext();
        await SeedSnapshot.CaptureAsync(context, Plan(), path);
        return path;
    }

    /// <summary>A context over the target database whose saves go through <paramref name="interceptor"/>.</summary>
    private ShopContext CreateTargetContext(IInterceptor interceptor)
    {
        // The connection belongs to the test database; the context does not own it, so it stays open after disposal.
        using var probe = _target.CreateContext();
        var options = new DbContextOptionsBuilder<ShopContext>()
            .UseSqlite(probe.Database.GetDbConnection())
            .AddInterceptors(interceptor)
            .Options;
        return new ShopContext(options);
    }

    private static SeedSnapshotDocument LargeDocument(int rowCount)
    {
        var rows = new List<SnapshotRow>(rowCount);
        for (var i = 1; i <= rowCount; i++)
        {
            var row = new SnapshotRow("Category");
            row.Values["Id"] = JsonSerializer.SerializeToElement(i);
            row.Values["Name"] = JsonSerializer.SerializeToElement($"Category {i}");
            row.Values["ParentId"] = JsonSerializer.SerializeToElement<int?>(null);
            rows.Add(row);
        }

        var header = new SnapshotHeader(
            SnapshotHeader.CurrentVersion,
            "cancellation-test",
            "Category",
            1,
            rowCount,
            new Dictionary<string, int> { ["Category"] = rowCount });
        return new SeedSnapshotDocument(header, rows);
    }

    [Fact]
    public async Task Capture_PreCancelledToken_ThrowsOperationCanceled()
    {
        using var stream = new MemoryStream();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await using var context = _source.CreateContext();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            SeedSnapshot.CaptureAsync(context, Plan(), stream, cts.Token));

        Assert.Equal(0, stream.Length);
    }

    [Fact]
    public async Task Capture_ToPath_Cancelled_LeavesNoFileAndNoTempFile()
    {
        var path = Path.Combine(_directory, "snapshot.jsonl");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await using var context = _source.CreateContext();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            SeedSnapshot.CaptureAsync(context, Plan(), path, cts.Token));

        Assert.False(File.Exists(path));
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public async Task Capture_ToStream_LeavesStreamOpenAndPositioned()
    {
        await using (var captureContext = _source.CreateContext())
        await using (var documentContext = _source.CreateContext())
        {
            using var stream = new MemoryStream();
            var result = await SeedSnapshot.CaptureAsync(captureContext, Plan(), stream);

            var document = await SeedSnapshot.CaptureDocumentAsync(documentContext, Plan());
            using var expected = new MemoryStream();
            await SnapshotWriter.WriteAsync(expected, document);

            Assert.True(stream.CanWrite);
            Assert.Equal(stream.Length, stream.Position);
            Assert.Equal(expected.ToArray(), stream.ToArray());
            Assert.Equal(document.Header.RowCount, result.RowCount);
        }
    }

    [Fact]
    public async Task Apply_PreCancelled_ThrowsAndInsertsNothing()
    {
        var path = await CaptureToFileAsync();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await using var target = _target.CreateContext();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            SeedSnapshot.ApplyAsync(target, path, null, cts.Token));

        Assert.Equal(0, await target.Orders.CountAsync());
        Assert.Equal(0, await target.Customers.CountAsync());
        Assert.Empty(target.ChangeTracker.Entries());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Apply_CancelledBetweenTypes_ClearsTrackerAndRestoresAutoDetect(bool autoDetectBefore)
    {
        var path = await CaptureToFileAsync();
        using var cts = new CancellationTokenSource();
        await using var target = CreateTargetContext(new CancelAfterFirstSaveInterceptor(cts));
        target.ChangeTracker.AutoDetectChangesEnabled = autoDetectBefore;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            SeedSnapshot.ApplyAsync(target, path, null, cts.Token));

        Assert.Equal(autoDetectBefore, target.ChangeTracker.AutoDetectChangesEnabled);
        Assert.Empty(target.ChangeTracker.Entries());
    }

    [Fact]
    public async Task Walk_Cancelled_Throws()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await using var context = _source.CreateContext();
        var order = await context.Orders.SingleAsync(o => o.Id == 2);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new RelationshipWalker(context, 1).WalkAsync([order], cts.Token));
    }

    [Fact]
    public async Task Writer_CancelledDuringLargeWrite_Throws()
    {
        var document = LargeDocument(20_000);
        using var expected = new MemoryStream();
        await SnapshotWriter.WriteAsync(expected, document);

        using var cts = new CancellationTokenSource();
        using var stream = new CancelAfterWritesStream(cts, cancelAfter: 3);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            SnapshotWriter.WriteAsync(stream, document, cts.Token));

        Assert.True(stream.Length < expected.Length, "The writer must stop before the whole document is written.");
    }

    [Fact]
    public async Task Reader_FromStream_Cancelled_Throws()
    {
        using var bytes = new MemoryStream();
        await SnapshotWriter.WriteAsync(bytes, LargeDocument(3));
        using var stream = new MemoryStream(bytes.ToArray());
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            SnapshotReader.ReadAsync(stream, cts.Token));
    }

    [Fact]
    public async Task Reader_FromStream_LeavesStreamOpen()
    {
        using var bytes = new MemoryStream();
        await SnapshotWriter.WriteAsync(bytes, LargeDocument(3));
        using var stream = new MemoryStream(bytes.ToArray());

        var document = await SnapshotReader.ReadAsync(stream);

        Assert.Equal(3, document.Rows.Count);
        Assert.True(stream.CanRead);
        // Seeking throws ObjectDisposedException if the reader disposed the stream.
        Assert.Equal(0, stream.Seek(0, SeekOrigin.Begin));
    }

    [Fact]
    public async Task Cli_Cancelled_PropagatesOperationCanceled()
    {
        var path = await CaptureToFileAsync();
        using var output = new StringWriter();
        using var error = new StringWriter();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        // CliApp.RunAsync only converts specific exception types into exit codes, so cancellation escapes it today.
        // Once CliApp handles OperationCanceledException (exit code 130), assert that exit code here instead.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CliApp.RunAsync(["inspect", path], output, error, cts.Token));
    }

    /// <summary>Cancels the token once the first save has completed, so the next type's save runs with a cancelled token.</summary>
    private sealed class CancelAfterFirstSaveInterceptor(CancellationTokenSource cts) : SaveChangesInterceptor
    {
        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            cts.Cancel();
            return ValueTask.FromResult(result);
        }
    }

    /// <summary>A stream that cancels the token when write number <paramref name="cancelAfter"/> starts.</summary>
    private sealed class CancelAfterWritesStream(CancellationTokenSource cts, int cancelAfter) : MemoryStream
    {
        private int _writes;

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (++_writes == cancelAfter)
            {
                cts.Cancel();
            }

            return base.WriteAsync(buffer, cancellationToken);
        }
    }
}
