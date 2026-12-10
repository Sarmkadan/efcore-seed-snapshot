using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace EfCoreSeedSnapshot.Tests;

public sealed class CaptureTrackingTests : IDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");

    public CaptureTrackingTests()
    {
        _connection.Open();
        using var context = CreateContext(noTracking: false);
        context.Database.EnsureCreated();

        var owner = new Owner { Id = 7, Name = "Ada" };
        var note = new Note { Id = 1, Text = "first" };
        context.Owners.Add(owner);
        context.Notes.Add(note);
        context.Entry(note).Property("OwnerId").CurrentValue = 7;
        context.SaveChanges();
    }

    public void Dispose() => _connection.Dispose();

    private CaptureTrackingContext CreateContext(bool noTracking)
    {
        var builder = new DbContextOptionsBuilder<CaptureTrackingContext>().UseSqlite(_connection);
        if (noTracking)
        {
            builder.UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking);
        }

        return new CaptureTrackingContext(builder.Options);
    }

    [Fact]
    public async Task Capture_OnNoTrackingContext_ReadsShadowForeignKeys()
    {
        await using var context = CreateContext(noTracking: true);

        var document = await SeedSnapshot.CaptureDocumentAsync(context, SubsetPlan.For<Note>());

        Assert.Equal(2, document.Rows.Count);
        var note = document.Rows.Single(r => r.EntityType == typeof(Note).FullName);
        Assert.Equal(7, note.Values["OwnerId"].GetInt32());
        Assert.Contains(document.Rows, r => r.EntityType == typeof(Owner).FullName && r.Values["Id"].GetInt32() == 7);
    }

    [Fact]
    public async Task Capture_RestoresQueryTrackingBehavior()
    {
        await using var context = CreateContext(noTracking: true);

        await SeedSnapshot.CaptureDocumentAsync(context, SubsetPlan.For<Note>());
        Assert.Equal(QueryTrackingBehavior.NoTracking, context.ChangeTracker.QueryTrackingBehavior);

        // Customer is not part of this model, so capture throws; tracking must still be restored.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SeedSnapshot.CaptureDocumentAsync(context, SubsetPlan.For<Customer>()));
        Assert.Equal(QueryTrackingBehavior.NoTracking, context.ChangeTracker.QueryTrackingBehavior);
    }

    [Fact]
    public async Task Capture_RootFilterWithAsNoTracking_ThrowsHelpfulError()
    {
        await using var context = CreateContext(noTracking: false);
        var plan = SubsetPlan.Create().Root<Note>(q => q.AsNoTracking()).Build();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SeedSnapshot.CaptureDocumentAsync(context, plan));
        Assert.Contains("AsNoTracking", ex.Message);
    }
}

public sealed class Owner
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;
}

public sealed class Note
{
    public int Id { get; set; }

    public string Text { get; set; } = string.Empty;
}

public sealed class CaptureTrackingContext(DbContextOptions<CaptureTrackingContext> options) : DbContext(options)
{
    public DbSet<Owner> Owners => Set<Owner>();

    public DbSet<Note> Notes => Set<Note>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Owner>().HasKey(o => o.Id);
        modelBuilder.Entity<Note>(b =>
        {
            b.HasKey(n => n.Id);
            b.HasOne<Owner>().WithMany().HasForeignKey("OwnerId").IsRequired();
        });
    }
}
