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

    [Fact]
    public void AddSeedSnapshot_CalledTwice_KeepsSingleRegistrationWithLastPlan()
    {
        var services = new ServiceCollection();
        services.AddSeedSnapshot<ShopContext>(o => o.Root<Order>().MaxDepth(1));
        services.AddSeedSnapshot<ShopContext>(o => o.Root<Order>().MaxDepth(3));

        Assert.Single(services, d => d.ServiceType == typeof(SeedSnapshotRegistration<ShopContext>));
        using var provider = services.BuildServiceProvider();
        Assert.Equal(3, provider.GetRequiredService<SeedSnapshotRegistration<ShopContext>>().Plan.MaxDepth);
    }

    [Fact]
    public async Task Runner_ApplyWithConfigure_CanDisableSchemaVerification()
    {
        using var source = new SqliteDatabase();
        using var strictTarget = new SqliteDatabase();
        using var lenientTarget = new SqliteDatabase();
        await using (var seed = source.CreateContext())
        {
            ShopData.Seed(seed);
        }

        var captured = Path.Combine(_directory, "captured.jsonl");
        var tampered = Path.Combine(_directory, "tampered.jsonl");
        var captureServices = new ServiceCollection();
        captureServices.AddScoped(_ => source.CreateContext());
        captureServices.AddSeedSnapshot<ShopContext>(o => o.Root<Order>());
        await using (var provider = captureServices.BuildServiceProvider())
        await using (var scope = provider.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<SeedSnapshotRunner<ShopContext>>().CaptureAsync(captured);
        }

        var document = await SnapshotReader.ReadAsync(captured);
        await SnapshotWriter.WriteAsync(tampered, document with { Header = document.Header with { SchemaHash = "not-the-model-hash" } });

        await using (var provider = CreateApplyServices(strictTarget).BuildServiceProvider())
        await using (var scope = provider.CreateAsyncScope())
        {
            var runner = scope.ServiceProvider.GetRequiredService<SeedSnapshotRunner<ShopContext>>();
            await Assert.ThrowsAsync<SchemaMismatchException>(() => runner.ApplyAsync(tampered));
        }

        await using (var provider = CreateApplyServices(lenientTarget).BuildServiceProvider())
        await using (var scope = provider.CreateAsyncScope())
        {
            var runner = scope.ServiceProvider.GetRequiredService<SeedSnapshotRunner<ShopContext>>();
            var result = await runner.ApplyAsync(tampered, o => o.VerifySchemaHash = false);
            Assert.Equal(document.Rows.Count, result.RowCount);
        }

        ServiceCollection CreateApplyServices(SqliteDatabase database)
        {
            var applyServices = new ServiceCollection();
            applyServices.AddScoped(_ => database.CreateContext());
            applyServices.AddSeedSnapshot<ShopContext>(o => o.Root<Order>());
            return applyServices;
        }
    }

    [Fact]
    public async Task Runner_CaptureToStream_LeavesStreamOpen()
    {
        using var source = new SqliteDatabase();
        await using (var seed = source.CreateContext())
        {
            ShopData.Seed(seed);
        }

        using var stream = new MemoryStream();
        var services = new ServiceCollection();
        services.AddScoped(_ => source.CreateContext());
        services.AddSeedSnapshot<ShopContext>(o => o.Root<Order>());
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();

        var result = await scope.ServiceProvider.GetRequiredService<SeedSnapshotRunner<ShopContext>>().CaptureAsync(stream);

        Assert.True(result.RowCount > 0);
        Assert.True(stream.Length > 0);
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
    public void CliArguments_VerifyRejectedForApply()
    {
        Assert.Throws<CliUsageException>(() => CliArguments.Parse(["apply", "-a", "app.dll", "-i", "s.jsonl", "--verify"]));
    }

    [Fact]
    public async Task Inspect_TruncatedFile_PrintsHeaderWithoutVerify()
    {
        var path = WriteTwoRowSnapshot("truncated-inspect.jsonl", dropLastLine: true);
        using var output = new StringWriter();
        using var error = new StringWriter();

        var code = await CliApp.RunAsync(["inspect", path], output, error);

        Assert.Equal(0, code);
        Assert.Equal(string.Empty, error.ToString());
        Assert.Contains("rows:    2", output.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("verified:", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Inspect_Verify_TruncatedFile_ReturnsFailure()
    {
        var path = WriteTwoRowSnapshot("truncated-verify.jsonl", dropLastLine: true);
        using var output = new StringWriter();
        using var error = new StringWriter();

        var code = await CliApp.RunAsync(["inspect", path, "--verify"], output, error);

        Assert.Equal(1, code);
        Assert.Contains("truncated", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Inspect_Verify_ValidFile_PrintsVerifiedLine()
    {
        var path = WriteTwoRowSnapshot("valid-verify.jsonl", dropLastLine: false);
        using var output = new StringWriter();
        using var error = new StringWriter();

        var code = await CliApp.RunAsync(["inspect", path, "--verify"], output, error);

        Assert.Equal(0, code);
        Assert.Contains("verified: 2 rows, structure OK", output.ToString(), StringComparison.Ordinal);
    }

    private string WriteTwoRowSnapshot(string fileName, bool dropLastLine)
    {
        var header = new SnapshotHeader(SnapshotHeader.CurrentVersion, "abc", "Shop.Customer", 3, 2, new Dictionary<string, int> { ["Shop.Customer"] = 2 });
        var rows = Enumerable.Range(1, 2).Select(i =>
        {
            var row = new SnapshotRow("Shop.Customer");
            row.Values["Id"] = System.Text.Json.JsonSerializer.SerializeToElement(i);
            return row;
        }).ToList();
        var path = Path.Combine(_directory, fileName);
        SnapshotWriter.WriteAsync(path, new SeedSnapshotDocument(header, rows)).GetAwaiter().GetResult();
        if (dropLastLine)
        {
            var lines = File.ReadAllLines(path);
            File.WriteAllText(path, string.Join('\n', lines[..^1]) + "\n");
        }

        return path;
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
        Assert.Equal(0, await CliApp.RunAsync(["apply", "--assembly", assembly, "--source", nameof(FileShopSource), "--input", snapshot, "--", targetDb], output, error));

        var text = output.ToString();
        Assert.Contains("Captured", text, StringComparison.Ordinal);
        Assert.Contains("root:    " + typeof(Order).FullName, text, StringComparison.Ordinal);
        Assert.Contains("Applied", text, StringComparison.Ordinal);
        Assert.Equal(string.Empty, error.ToString());

        await using var check = (ShopContext)sourceFactory.CreateContext([targetDb]);
        Assert.Equal(4, await check.Orders.CountAsync());
    }

    [Fact]
    public void LoadSource_CalledTwice_LoadsIndependentSourcesInOneProcess()
    {
        var assembly = typeof(FileShopSource).Assembly.Location;

        using var first = CliApp.LoadSource(assembly, nameof(FileShopSource));
        using var second = CliApp.LoadSource(assembly, nameof(FileShopSource));

        Assert.Equal(typeof(FileShopSource).FullName, first.Source.GetType().FullName);
        Assert.Equal(typeof(FileShopSource).FullName, second.Source.GetType().FullName);
        Assert.NotEqual(first.Source.GetType(), second.Source.GetType());
        Assert.Contains(typeof(ISeedSnapshotSource), first.Source.GetType().GetInterfaces());
        Assert.Contains(typeof(ISeedSnapshotSource), second.Source.GetType().GetInterfaces());
    }

    [Fact]
    public async Task Cli_SourceFilterMatchingNothing_ReturnsFailureListingAvailableSources()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        var code = await CliApp.RunAsync(
            ["capture", "--assembly", typeof(FileShopSource).Assembly.Location, "--source", "NoSuchSource", "--output", Path.Combine(_directory, "x.jsonl")],
            output,
            error);

        Assert.Equal(1, code);
        Assert.Contains("NoSuchSource", error.ToString(), StringComparison.Ordinal);
        Assert.Contains("Available sources: " + typeof(FileShopSource).FullName, error.ToString(), StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_directory, "x.jsonl")));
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
