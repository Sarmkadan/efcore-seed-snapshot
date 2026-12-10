namespace EfCoreSeedSnapshot.Tests;

public class SnapshotWriterFileTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "snapshot-writer-tests-" + Guid.NewGuid().ToString("N"));

    public SnapshotWriterFileTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    private static SeedSnapshotDocument Document(string schemaHash) =>
        new(new SnapshotHeader(1, schemaHash, "T", 1, 0, new Dictionary<string, int>()), []);

    [Fact]
    public async Task Write_CancelledToken_LeavesNoTempFileAndKeepsOldSnapshot()
    {
        var path = Path.Combine(_root, "a.jsonl");
        await SnapshotWriter.WriteAsync(path, Document("abc"));
        var first = File.ReadAllBytes(path);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            SnapshotWriter.WriteAsync(path, Document("def"), new CancellationToken(true)));

        var entries = Directory.GetFiles(_root);
        Assert.Single(entries);
        Assert.Equal("a.jsonl", Path.GetFileName(entries[0]));
        Assert.Equal(first, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task Write_FailingRows_LeavesNoTempFile()
    {
        var path = Path.Combine(_root, "a.jsonl");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SnapshotWriter.WriteAsync(path, new SeedSnapshotDocument(
                new SnapshotHeader(1, "abc", "T", 1, 0, new Dictionary<string, int>()), new ThrowingRows())));

        Assert.Empty(Directory.GetFileSystemEntries(_root));
    }

    [Fact]
    public async Task Write_DoesNotTouchExistingDotTmpFile()
    {
        var path = Path.Combine(_root, "a.jsonl");
        File.WriteAllText(path + ".tmp", "keep");

        await SnapshotWriter.WriteAsync(path, Document("abc"));

        Assert.Equal("keep", File.ReadAllText(path + ".tmp"));
        Assert.Contains("\"schemaHash\":\"abc\"", File.ReadAllText(path), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Write_CreatesMissingDirectoryAndOverwrites()
    {
        var path = Path.Combine(_root, "x", "y", "a.jsonl");

        await SnapshotWriter.WriteAsync(path, Document("abc"));
        await SnapshotWriter.WriteAsync(path, Document("def"));

        var text = File.ReadAllText(path);
        Assert.Contains("\"schemaHash\":\"def\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\"schemaHash\":\"abc\"", text, StringComparison.Ordinal);
    }

    private sealed class ThrowingRows : IReadOnlyList<SnapshotRow>
    {
        public int Count => 1;

        public SnapshotRow this[int index] => throw new InvalidOperationException("boom");

        public IEnumerator<SnapshotRow> GetEnumerator() => throw new InvalidOperationException("boom");

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
