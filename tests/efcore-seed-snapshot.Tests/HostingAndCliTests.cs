using EfCoreSeedSnapshot.Tool;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EfCoreSeedSnapshot.Tests;

/// <summary>
/// Source used by the command-line tests: args[0] is the SQLite file to open.
/// </summary>
public sealed class FileShopSource : ISeedSnapshotSource
{
    public DbContext CreateContext(IReadOnlyList<string> args) =>
        new ShopContext(new DbContextOptionsBuilder<ShopContext>().UseSqlite("Data Source=" + args[0] + ";Pooling=False").Options);

    public SubsetPlan CreatePlan() =>
        SubsetPlan.Create().Root<Order>(q => q.Where(o => o.Id <= 3)).MaxDepth(1).Anonymize<Customer>(c => c.Email, Rules.FakeEmail).Build();
}

public sealed class HostingAndCliTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "efcore-seed-snapshot-tests", Guid.NewGuid().ToString("N"));

    public HostingAndCliTests()
    {
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task AddSeedSnapshot_RegistersRunnerThatCapturesAndApplies()
    {
        using var source = new SqliteDatabase();
        using var target = new SqliteDatabase();
        await using (var seed = source.CreateContext())
        {
            ShopData.Seed(seed);
        }

        var path = Path.Combine(_directory, "di.jsonl");
        var services = new ServiceCollection();
        services.AddScoped(_ => source.CreateContext());
        services.AddSeedSnapshot<ShopContext>(o => o.Root<Order>(q => q.Take(2)).Anonymize<Customer>(c => c.Email, Rules.FakeEmail));
        await using (var provider = services.BuildServiceProvider())
        await using (var scope = provider.CreateAsyncScope())
        {
            var runner = scope.ServiceProvider.GetRequiredService<SeedSnapshotRunner<ShopContext>>();
            var result = await runner.CaptureAsync(path);
            Assert.True(result.RowCount > 2);
        }

        var applyServices = new ServiceCollection();
        applyServices.AddScoped(_ => target.CreateContext());
        applyServices.AddSeedSnapshot<ShopContext>(o => o.Root<Order>());
        await using (var provider = applyServices.BuildServiceProvider())
        await using (var scope = provider.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<SeedSnapshotRunner<ShopContext>>().ApplyAsync(path);
        }

        await using var check = target.CreateContext();
        Assert.True(await check.Orders.CountAsync() >= 2);
        Assert.All(await check.Customers.ToListAsync(), c => Assert.EndsWith("@example.com", c.Email, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData]
    [InlineData("export")]
    [InlineData("capture", "--output", "x.jsonl")]
    [InlineData("apply", "--assembly", "a.dll")]
    [InlineData("inspect", "a.jsonl", "--remap-keys")]
    public async Task Cli_InvalidArguments_ReturnUsageError(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        var code = await CliApp.RunAsync(args, output, error);

        Assert.Equal(2, code);
        Assert.Contains("Usage:", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void CliArguments_ParsesApplyOptionsAndPassthrough()
    {
        var parsed = CliArguments.Parse(["apply", "-a", "app.dll", "-i", "s.jsonl", "--remap-keys", "--no-verify", "--", "db.sqlite", "x"]);

        Assert.Equal("app.dll", parsed.AssemblyPath);
        Assert.Equal("s.jsonl", parsed.SnapshotPath);
        Assert.Equal(KeyStrategy.Remap, parsed.KeyStrategy);
        Assert.False(parsed.VerifySchema);
        Assert.Equal(["db.sqlite", "x"], parsed.Passthrough);
    }

    [Fact]
    public async Task Cli_CaptureInspectApply_EndToEndWithFileDatabases()
    {
        var sourceDb = Path.Combine(_directory, "source.db");
        var targetDb = Path.Combine(_directory, "target.db");
        var snapshot = Path.Combine(_directory, "out", "shop.jsonl");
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
        Assert.Equal(0, await CliApp.RunAsync(["inspect", snapshot], output, error));
        Assert.Equal(0, await CliApp.RunAsync(["apply", "--assembly", assembly, "--input", snapshot, "--", targetDb], output, error));

        var text = output.ToString();
        Assert.Contains("Captured", text, StringComparison.Ordinal);
        Assert.Contains("root:    " + typeof(Order).FullName, text, StringComparison.Ordinal);
        Assert.Contains("Applied", text, StringComparison.Ordinal);
        Assert.Equal(string.Empty, error.ToString());

        await using var check = (ShopContext)sourceFactory.CreateContext([targetDb]);
        Assert.Equal(4, await check.Orders.CountAsync());
    }

    [Fact]
    public async Task Cli_MissingAssembly_ReturnsFailure()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        var code = await CliApp.RunAsync(["capture", "--assembly", Path.Combine(_directory, "missing.dll"), "--output", "x.jsonl"], output, error);

        Assert.Equal(1, code);
        Assert.Contains("does not exist", error.ToString(), StringComparison.Ordinal);
    }
}
