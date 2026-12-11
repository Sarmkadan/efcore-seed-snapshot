using System.Text.Json;
using System.Text.RegularExpressions;
using EfCoreSeedSnapshot.Tool;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace EfCoreSeedSnapshot.Tests;

public sealed class ApplyFailureTests : IDisposable
{
    private readonly SqliteDatabase _source = new();
    private readonly SqliteDatabase _target = new();
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "efcore-seed-snapshot-tests", Guid.NewGuid().ToString("N"));

    public ApplyFailureTests()
    {
        using var context = _source.CreateContext();
        ShopData.Seed(context);
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        _source.Dispose();
        _target.Dispose();
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private async Task<SeedSnapshotDocument> CaptureDocumentAsync(SubsetPlan plan)
    {
        var path = Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".jsonl");
        await using var context = _source.CreateContext();
        await SeedSnapshot.CaptureAsync(context, plan, path);
        return await SnapshotReader.ReadAsync(path);
    }

    [Fact]
    public async Task Apply_UniqueViolation_ThrowsSnapshotApplyExceptionNamingType()
    {
        var document = await CaptureDocumentAsync(SubsetPlan.Create().Root<Customer>(q => q.Where(c => c.Id <= 2)).MaxDepth(0).Build());
        var customerCount = document.Rows.Count(r => r.EntityType == typeof(Customer).FullName);

        await using (var first = _target.CreateContext())
        {
            await SeedSnapshot.ApplyAsync(first, document, new ApplyOptions { KeyStrategy = KeyStrategy.Preserve });
        }

        await using var second = _target.CreateContext();
        var ex = await Assert.ThrowsAsync<SnapshotApplyException>(() =>
            SeedSnapshot.ApplyAsync(second, document, new ApplyOptions { KeyStrategy = KeyStrategy.Preserve }));

        Assert.Equal(typeof(Customer).FullName, ex.EntityType);
        Assert.Equal("insert", ex.Phase);
        Assert.Equal(customerCount, ex.RowCount);
        Assert.Contains("UNIQUE", ex.Message, StringComparison.Ordinal);
        Assert.IsType<DbUpdateException>(ex.InnerException);
    }

    [Fact]
    public async Task Apply_DeferredPhaseFailure_NamesDeferredUpdatePhase()
    {
        var document = await CaptureDocumentAsync(SubsetPlan.Create().Root<Customer>(q => q.Where(c => c.Id == 1)).MaxDepth(1).Build());
        var favourite = document.Rows.Single(r => r.EntityType == typeof(Customer).FullName && r.Values.ContainsKey("FavoriteOrderId"));
        Assert.True(favourite.Values["FavoriteOrderId"].ValueKind != JsonValueKind.Null);
        favourite.Values["FavoriteOrderId"] = JsonSerializer.SerializeToElement(999);

        await using var target = _target.CreateContext();
        await target.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = ON");

        var ex = await Assert.ThrowsAsync<SnapshotApplyException>(() => SeedSnapshot.ApplyAsync(target, document));

        Assert.Null(ex.EntityType);
        Assert.Equal("deferred-update", ex.Phase);
        Assert.Equal(1, ex.RowCount);
        Assert.Contains("FOREIGN KEY", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cli_ApplyFailure_PrintsInnermostMessage()
    {
        var sourceDb = Path.Combine(_directory, "source.db");
        var targetDb = Path.Combine(_directory, "target.db");
        var snapshot = Path.Combine(_directory, "shop.jsonl");
        var sourceFactory = new FileShopSource();
        await using (var context = (ShopContext)sourceFactory.CreateContext([sourceDb]))
        {
            await context.Database.EnsureCreatedAsync();
            ShopData.Seed(context);
        }

        await using (var context = (ShopContext)sourceFactory.CreateContext([targetDb]))
        {
            await context.Database.EnsureCreatedAsync();
        }

        var assembly = typeof(FileShopSource).Assembly.Location;
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(0, await CliApp.RunAsync(["capture", "--assembly", assembly, "--source", nameof(FileShopSource), "--output", snapshot, "--", sourceDb], output, error));
        Assert.Equal(0, await CliApp.RunAsync(["apply", "--assembly", assembly, "--source", nameof(FileShopSource), "--input", snapshot, "--", targetDb], output, error));

        var code = await CliApp.RunAsync(["apply", "--assembly", assembly, "--source", nameof(FileShopSource), "--input", snapshot, "--", targetDb], output, error);

        Assert.Equal(1, code);
        var line = error.ToString().TrimEnd();
        Assert.Matches(@"^error: Failed to insert \d+ " + Regex.Escape(typeof(Customer).Namespace!) + @"\.\w+ rows: .*UNIQUE constraint failed", line);
    }
}
