using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace EfCoreSeedSnapshot.Tests;

public class Invoice
{
    public Invoice(int id, string number)
    {
        Id = id;
        Number = number;
    }

    public int Id { get; }

    public string Number { get; }

    public Money Total { get; set; } = null!;
}

public class Money
{
    public Money(decimal amount, string currency)
    {
        Amount = amount;
        Currency = currency;
    }

    public decimal Amount { get; }

    public string Currency { get; }
}

public abstract class Doc
{
    public int Id { get; set; }
}

public class Memo : Doc
{
}

public class ConstructorBindingContext(DbContextOptions<ConstructorBindingContext> options) : DbContext(options)
{
    public DbSet<Invoice> Invoices => Set<Invoice>();

    public DbSet<Doc> Docs => Set<Doc>();

    public DbSet<Memo> Memos => Set<Memo>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Invoice>(b =>
        {
            b.Property(i => i.Id).ValueGeneratedNever();
            b.Property(i => i.Number);
            b.OwnsOne(i => i.Total, t =>
            {
                t.Property(m => m.Amount);
                t.Property(m => m.Currency);
            });
        });
    }
}

/// <summary>
/// A private SQLite in-memory database for <see cref="ConstructorBindingContext"/> that lives as long as this object.
/// </summary>
public sealed class ConstructorBindingDatabase : IDisposable
{
    private readonly SqliteConnection _connection;

    public ConstructorBindingDatabase()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        using var context = CreateContext();
        context.Database.EnsureCreated();
    }

    public ConstructorBindingContext CreateContext() =>
        new(new DbContextOptionsBuilder<ConstructorBindingContext>().UseSqlite(_connection).Options);

    public void Dispose() => _connection.Dispose();
}

public sealed class ConstructorBindingApplyTests : IDisposable
{
    private readonly ConstructorBindingDatabase _source = new();
    private readonly ConstructorBindingDatabase _target = new();

    public void Dispose()
    {
        _source.Dispose();
        _target.Dispose();
    }

    [Fact]
    public async Task Apply_EntityWithParameterizedConstructor_RoundTrips()
    {
        await using (var seed = _source.CreateContext())
        {
            seed.Invoices.Add(new Invoice(5, "INV-5") { Total = new Money(12.5m, "EUR") });
            await seed.SaveChangesAsync();
        }

        var document = await SeedSnapshot.CaptureDocumentAsync(_source.CreateContext(), SubsetPlan.For<Invoice>());

        await using (var target = _target.CreateContext())
        {
            var result = await SeedSnapshot.ApplyAsync(target, document, new ApplyOptions { VerifySchemaHash = false });
            Assert.Equal(1, result.RowCount);
        }

        await using var check = _target.CreateContext();
        var invoice = await check.Invoices.SingleAsync();
        Assert.Equal(5, invoice.Id);
        Assert.Equal("INV-5", invoice.Number);
        Assert.Equal(12.5m, invoice.Total.Amount);
        Assert.Equal("EUR", invoice.Total.Currency);
    }

    [Fact]
    public async Task Apply_AbstractEntityTypeInRow_ThrowsClearError()
    {
        var typeName = typeof(Doc).FullName!;
        var row = new SnapshotRow(typeName);
        row.Values["Id"] = JsonSerializer.SerializeToElement(1);
        var header = new SnapshotHeader(SnapshotHeader.CurrentVersion, "unused", typeName, 0, 1, new Dictionary<string, int> { [typeName] = 1 });
        var document = new SeedSnapshotDocument(header, [row]);

        await using var target = _target.CreateContext();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SeedSnapshot.ApplyAsync(target, document, new ApplyOptions { VerifySchemaHash = false }));
        Assert.Contains("abstract", ex.Message);
    }
}
