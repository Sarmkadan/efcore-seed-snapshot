using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace EfCoreSeedSnapshot.Tests;

public sealed class ComputedColumnTests : IDisposable
{
    private readonly SqliteConnection _source = OpenInMemory();

    public ComputedColumnTests()
    {
        using var context = CreateContext(_source);
        context.Database.EnsureCreated();
        context.ComputedInvoices.AddRange(
            new ComputedInvoice { Id = 1, Net = 100m },
            new ComputedInvoice { Id = 2, Net = 250m });
        context.SaveChanges();
    }

    public void Dispose() => _source.Dispose();

    private static SqliteConnection OpenInMemory()
    {
        var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        return connection;
    }

    private static ComputedContext CreateContext(SqliteConnection connection) =>
        new(new DbContextOptionsBuilder<ComputedContext>().UseSqlite(connection).Options);

    private static SubsetPlan Plan() => SubsetPlan.Create().Root<ComputedInvoice>().MaxDepth(0).Build();

    [Fact]
    public async Task Capture_OmitsComputedAndRowVersionColumns()
    {
        await using var context = CreateContext(_source);

        var document = await SeedSnapshot.CaptureDocumentAsync(context, Plan());

        Assert.All(document.Rows, row => Assert.Equal(["Id", "Net"], row.Values.Keys.Order()));
    }

    [Fact]
    public async Task Apply_IntoDatabaseWithGeneratedColumn_Succeeds()
    {
        await using var sourceContext = CreateContext(_source);
        var document = await SeedSnapshot.CaptureDocumentAsync(sourceContext, Plan());

        using var target = OpenInMemory();
        await using (var targetContext = CreateContext(target))
        {
            targetContext.Database.EnsureCreated();
            await SeedSnapshot.ApplyAsync(targetContext, document);
        }

        await using var check = CreateContext(target);
        var invoices = await check.ComputedInvoices.OrderBy(i => i.Id).ToListAsync();
        Assert.Equal([119m, 297.5m], invoices.Select(i => i.Gross));
    }

    [Fact]
    public async Task Capture_TwiceAfterTouchingRows_IsByteIdentical()
    {
        await using (var context = CreateContext(_source))
        {
            // Simulate the store regenerating the row version on every write.
            await context.ComputedInvoices.ExecuteUpdateAsync(s => s.SetProperty(i => i.Version, new byte[] { 0, 0, 0, 0, 0, 0, 0, 1 }));
        }

        var first = new MemoryStream();
        await using (var context = CreateContext(_source))
        {
            await SeedSnapshot.CaptureAsync(context, Plan(), first);
        }

        await using (var context = CreateContext(_source))
        {
            await context.ComputedInvoices.ExecuteUpdateAsync(s => s.SetProperty(i => i.Version, new byte[] { 0, 0, 0, 0, 0, 0, 0, 2 }));
        }

        var second = new MemoryStream();
        await using (var context = CreateContext(_source))
        {
            await SeedSnapshot.CaptureAsync(context, Plan(), second);
        }

        Assert.Equal(first.ToArray(), second.ToArray());
    }
}

public sealed class ComputedContext(DbContextOptions<ComputedContext> options) : DbContext(options)
{
    public DbSet<ComputedInvoice> ComputedInvoices => Set<ComputedInvoice>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ComputedInvoice>(entity =>
        {
            entity.Property(i => i.Gross).HasComputedColumnSql("Net * 1.19", stored: true);
            entity.Property(i => i.Version).IsRowVersion();
        });
    }
}

public sealed class ComputedInvoice
{
    public int Id { get; set; }
    public decimal Net { get; set; }
    public decimal Gross { get; set; }
    // Nullable so SQLite (which does not generate row versions) can insert rows without a value.
    public byte[]? Version { get; set; }
}
