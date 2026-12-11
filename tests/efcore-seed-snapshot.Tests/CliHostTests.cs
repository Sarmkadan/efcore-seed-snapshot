using EfCoreSeedSnapshot.Tool;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace EfCoreSeedSnapshot.Tests;

public sealed class CliHostTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "efcore-seed-snapshot-tests", Guid.NewGuid().ToString("N"));

    public CliHostTests()
    {
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task Host_SourceThrowsUnexpectedException_ReturnsOneWithMessage()
    {
        var snapshot = Path.Combine(_directory, "unexpected.jsonl");
        using var output = new StringWriter();
        using var error = new StringWriter();

        var code = await CliHost.RunAsync(
            ["capture", "--assembly", typeof(FileShopSource).Assembly.Location, "--source", nameof(FileShopSource), "--output", snapshot],
            output,
            error,
            CancellationToken.None);

        Assert.Equal(1, code);
        Assert.StartsWith("error: ", error.ToString(), StringComparison.Ordinal);
        Assert.Contains("ArgumentOutOfRangeException", error.ToString(), StringComparison.Ordinal);
        Assert.False(File.Exists(snapshot));
    }

    [Fact]
    public async Task Host_CancelledToken_Returns130()
    {
        var sourceDb = await SeedSourceDatabaseAsync();
        var snapshot = Path.Combine(_directory, "cancelled.jsonl");
        using var output = new StringWriter();
        using var error = new StringWriter();

        var code = await CliHost.RunAsync(
            ["capture", "--assembly", typeof(FileShopSource).Assembly.Location, "--source", nameof(FileShopSource), "--output", snapshot, "--", sourceDb],
            output,
            error,
            new CancellationToken(true));

        Assert.Equal(130, code);
        Assert.Contains("cancelled", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Host_UsageError_StillReturnsTwo()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        var code = await CliHost.RunAsync(["export"], output, error, CancellationToken.None);

        Assert.Equal(2, code);
        Assert.Contains("Usage:", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Host_Success_ReturnsZero()
    {
        var sourceDb = await SeedSourceDatabaseAsync();
        var snapshot = Path.Combine(_directory, "success.jsonl");
        using var output = new StringWriter();
        using var error = new StringWriter();

        var code = await CliHost.RunAsync(
            ["capture", "--assembly", typeof(FileShopSource).Assembly.Location, "--source", nameof(FileShopSource), "--output", snapshot, "--", sourceDb],
            output,
            error,
            CancellationToken.None);

        Assert.Equal(0, code);
        Assert.Contains("Captured", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(string.Empty, error.ToString());
    }

    private async Task<string> SeedSourceDatabaseAsync()
    {
        var path = Path.Combine(_directory, "source.db");
        await using var context = (ShopContext)new FileShopSource().CreateContext([path]);
        await context.Database.EnsureCreatedAsync();
        ShopData.Seed(context);
        return path;
    }
}
