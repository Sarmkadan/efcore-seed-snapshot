using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace EfCoreSeedSnapshot.Tests;

public sealed class RuleOutputValidationTests : IDisposable
{
    private readonly SqliteDatabase _source = new();
    private readonly SqliteConnection _codeConnection = new("DataSource=:memory:");

    public RuleOutputValidationTests()
    {
        using (var shop = _source.CreateContext())
        {
            ShopData.Seed(shop);
        }

        _codeConnection.Open();
        using var context = CreateCodeContext();
        context.Database.EnsureCreated();
        context.Codes.Add(new Code { Id = 1, Value = "ABC-123" });
        context.SaveChanges();
    }

    public void Dispose()
    {
        _source.Dispose();
        _codeConnection.Dispose();
    }

    private CodeContext CreateCodeContext() =>
        new(new DbContextOptionsBuilder<CodeContext>().UseSqlite(_codeConnection).Options);

    [Fact]
    public async Task Capture_RuleReturnsWrongType_ThrowsNamingRuleAndProperty()
    {
        var plan = SubsetPlan.Create()
            .Root<Order>()
            .Anonymize<Order>(o => o.Total, Rules.Fake("bad-total", _ => "n/a"))
            .Build();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => SeedSnapshot.CaptureDocumentAsync(_source.CreateContext(), plan));

        Assert.Contains("bad-total", exception.Message);
        Assert.Contains("Order.Total", exception.Message);
        Assert.Contains("Decimal", exception.Message);
    }

    [Fact]
    public async Task Capture_RuleReturnsNullForRequired_Throws()
    {
        var plan = SubsetPlan.Create()
            .Root<Customer>()
            .Anonymize<Customer>(c => c.Name, Rules.Fake("nuller", _ => null))
            .Build();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => SeedSnapshot.CaptureDocumentAsync(_source.CreateContext(), plan));

        Assert.Contains("nuller", exception.Message);
        Assert.Contains("required", exception.Message);
    }

    [Fact]
    public async Task Capture_RuleOutputExceedsMaxLength_Throws()
    {
        await using var context = CreateCodeContext();
        var plan = SubsetPlan.Create()
            .Root<Code>()
            .Anonymize<Code>(c => c.Value, Rules.Hash)
            .Build();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => SeedSnapshot.CaptureDocumentAsync(context, plan));

        Assert.Contains("maximum length is 10", exception.Message);
    }

    [Fact]
    public async Task Capture_ErrorMessage_DoesNotLeakValues()
    {
        var plan = SubsetPlan.Create()
            .Root<Order>()
            .Anonymize<Order>(o => o.Total, Rules.Fake("bad-total", _ => "n/a"))
            .Build();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => SeedSnapshot.CaptureDocumentAsync(_source.CreateContext(), plan));

        Assert.DoesNotContain("n/a", exception.Message);
    }

    [Fact]
    public async Task Capture_ValidCustomRule_StillWorks()
    {
        var plan = SubsetPlan.Create()
            .Root<Order>()
            .Anonymize<Order>(o => o.Total, Rules.Fake("total", r => (decimal)r.Next(100)))
            .Build();

        var document = await SeedSnapshot.CaptureDocumentAsync(_source.CreateContext(), plan);

        Assert.Equal(6, document.Rows.Count(row => row.EntityType == typeof(Order).FullName));
    }
}

public class Code
{
    public int Id { get; set; }

    public string Value { get; set; } = string.Empty;
}

public class CodeContext(DbContextOptions<CodeContext> options) : DbContext(options)
{
    public DbSet<Code> Codes => Set<Code>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Code>().Property(c => c.Value).HasMaxLength(10);
    }
}
