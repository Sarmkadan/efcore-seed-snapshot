using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace EfCoreSeedSnapshot.Tests;

public sealed class QueryFilterWalkTests : IDisposable
{
    private readonly SoftDeleteDatabase _source = new();
    private readonly SoftDeleteDatabase _target = new();

    public QueryFilterWalkTests()
    {
        using var context = _source.CreateContext();
        context.Authors.AddRange(
            new Author { Id = 1, Name = "Retired", IsDeleted = true },
            new Author { Id = 2, Name = "Active", IsDeleted = false });
        context.Books.AddRange(
            new Book { Id = 10, AuthorId = 1, IsDeleted = false },
            new Book { Id = 20, AuthorId = 2, IsDeleted = false },
            new Book { Id = 21, AuthorId = 2, IsDeleted = true });
        context.SaveChanges();
    }

    public void Dispose()
    {
        _source.Dispose();
        _target.Dispose();
    }

    [Fact]
    public async Task Walk_ParentHiddenByQueryFilter_IsStillCaptured()
    {
        await using var context = _source.CreateContext();
        var root = await context.Books.SingleAsync(b => b.Id == 10);

        var entries = await new RelationshipWalker(context, 0).WalkAsync([root]);

        var items = entries.Select(e => e.Metadata.ClrType.Name + ":" + e.Property("Id").CurrentValue).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(["Author:1", "Book:10"], items);
    }

    [Fact]
    public async Task Walk_ChildrenRespectQueryFilter()
    {
        await using var context = _source.CreateContext();
        var root = await context.Authors.SingleAsync(a => a.Id == 2);

        var entries = await new RelationshipWalker(context, 1).WalkAsync([root]);

        var books = entries.Where(e => e.Metadata.ClrType == typeof(Book)).Select(e => (int)e.Property("Id").CurrentValue!).ToList();
        Assert.Contains(20, books);
        Assert.DoesNotContain(21, books);
    }

    [Fact]
    public async Task CaptureApply_SoftDeletedParent_RoundTrips()
    {
        var document = await CaptureAsync();

        await using (var target = _target.CreateContext())
        {
            await SeedSnapshot.ApplyAsync(target, document);
        }

        await using var check = _target.CreateContext();
        Assert.Equal(1, await check.Books.IgnoreQueryFilters().CountAsync(b => b.Id == 10));
        Assert.Equal(1, await check.Authors.IgnoreQueryFilters().CountAsync());
        var author = await check.Authors.IgnoreQueryFilters().SingleAsync();
        Assert.True(author.IsDeleted);
    }

    private async Task<SeedSnapshotDocument> CaptureAsync()
    {
        var plan = SubsetPlan.Create().Root<Book>(q => q.Where(b => b.Id == 10)).MaxDepth(0).Build();
        await using var context = _source.CreateContext();
        return await SeedSnapshot.CaptureDocumentAsync(context, plan);
    }

    private sealed class SoftDeleteDatabase : IDisposable
    {
        private readonly SqliteConnection _connection;

        public SoftDeleteDatabase()
        {
            _connection = new SqliteConnection("DataSource=:memory:");
            _connection.Open();
            using var context = CreateContext();
            context.Database.EnsureCreated();
        }

        public SoftDeleteContext CreateContext() =>
            new(new DbContextOptionsBuilder<SoftDeleteContext>().UseSqlite(_connection).Options);

        public void Dispose() => _connection.Dispose();
    }
}

public class SoftDeleteContext(DbContextOptions<SoftDeleteContext> options) : DbContext(options)
{
    public DbSet<Author> Authors => Set<Author>();

    public DbSet<Book> Books => Set<Book>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Author>(entity =>
        {
            entity.HasKey(a => a.Id);
            entity.HasQueryFilter(a => !a.IsDeleted);
            entity.HasMany(a => a.Books).WithOne(b => b.Author).HasForeignKey(b => b.AuthorId);
        });

        modelBuilder.Entity<Book>(entity =>
        {
            entity.HasKey(b => b.Id);
            entity.HasQueryFilter(b => !b.IsDeleted);
        });
    }
}

public class Author
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public bool IsDeleted { get; set; }

    public List<Book> Books { get; set; } = [];
}

public class Book
{
    public int Id { get; set; }

    public int AuthorId { get; set; }

    public Author Author { get; set; } = null!;

    public bool IsDeleted { get; set; }
}
