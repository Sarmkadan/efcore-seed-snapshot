using System.Threading;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace EfCoreSeedSnapshot.Tests;

public class RelationshipWalkerEdgeTests
{
    private static ShopContext SeedAndOpen(SqliteDatabase db)
    {
        using (var seed = db.CreateContext())
        {
            ShopData.Seed(seed);
        }

        return db.CreateContext();
    }

    private static string Name(EntityEntry entry) => entry.Metadata.ClrType.Name + ":" + entry.Property("Id").CurrentValue;

    /// <summary>Walks and returns the names in discovery order.</summary>
    private static async Task<List<string>> WalkNamesAsync(DbContext context, int depth, params object[] roots)
    {
        var entries = await new RelationshipWalker(context, depth).WalkAsync(roots);
        return entries.Select(Name).ToList();
    }

    [Fact]
    public async Task Walk_DuplicateRoots_AreReturnedOnce()
    {
        using var db = new SqliteDatabase();
        await using var context = SeedAndOpen(db);
        var order = await context.Orders.SingleAsync(o => o.Id == 1);

        var names = await WalkNamesAsync(context, 0, order, order, await context.Orders.SingleAsync(o => o.Id == 1));

        Assert.Single(names, n => n == "Order:1");
        Assert.Equal(names.Count, names.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public async Task Walk_DepthTwoFromOrder_DoesNotPullSiblingOrdersOfCustomer()
    {
        // Depth 0: order 2 is the root; its customer 2 is reached upward, so customer 2 is never expanded into its orders.
        // Depth 1: lines 21 and 22 are children of order 2 (1 < 2, so they are loaded). Their products 2 and 3 and the
        // categories above them are reached upward and are not expanded downward.
        // Depth 2: nothing further is expanded: lines have no children and every parent is ascended.
        // So order 5 (customer 2's other order) and its lines 51 and 52 stay out of the subset.
        using var db = new SqliteDatabase();
        await using var context = SeedAndOpen(db);

        var names = await WalkNamesAsync(context, 2, await context.Orders.SingleAsync(o => o.Id == 2));

        Assert.Equal(
            ["Category:1", "Category:2", "Category:3", "Customer:2", "Order:2", "OrderLine:21", "OrderLine:22", "Product:2", "Product:3"],
            names.Order(StringComparer.Ordinal).ToList());
    }

    [Fact]
    public async Task Walk_ResultIsInDiscoveryOrder_RootsFirst()
    {
        using var db = new SqliteDatabase();
        await using var context = SeedAndOpen(db);

        var names = await WalkNamesAsync(
            context,
            0,
            await context.Orders.SingleAsync(o => o.Id == 3),
            await context.Orders.SingleAsync(o => o.Id == 2));

        Assert.Equal(["Order:3", "Order:2"], names.Take(2).ToList());
        Assert.Equal(names.Count, names.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public async Task Walk_AlternateKeyForeignKey_PullsPrincipal()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        var options = new DbContextOptionsBuilder<CountryCityContext>().UseSqlite(connection).Options;
        using (var setup = new CountryCityContext(options))
        {
            setup.Database.EnsureCreated();
            setup.Countries.AddRange(new Country { Id = 1, Code = "BG" }, new Country { Id = 2, Code = "RO" });
            setup.Cities.AddRange(
                new City { Id = 1, CountryCode = "BG" },
                new City { Id = 2, CountryCode = "BG" },
                new City { Id = 3, CountryCode = "RO" });
            setup.SaveChanges();
        }

        await using var context = new CountryCityContext(options);
        var sofia = await context.Cities.SingleAsync(c => c.Id == 1);
        var plovdiv = await context.Cities.SingleAsync(c => c.Id == 2);

        var names = await WalkNamesAsync(context, 0, sofia, plovdiv);

        Assert.Single(names, n => n == "Country:1");
        Assert.DoesNotContain("Country:2", names);
    }

    [Fact]
    public async Task Walk_OrphanedRow_ThrowsNamingForeignKey()
    {
        using var db = new SqliteDatabase();
        await using var context = SeedAndOpen(db);
        await context.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = OFF");
        await context.Database.ExecuteSqlRawAsync("INSERT INTO OrderLines (Id, OrderId, ProductId, Quantity) VALUES (901, 2, 999, 1)");
        var orphan = await context.OrderLines.SingleAsync(l => l.Id == 901);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => new RelationshipWalker(context, 0).WalkAsync([orphan]));

        Assert.Contains("references a missing", ex.Message);
        Assert.Contains("Product", ex.Message);
    }

    [Fact]
    public async Task Walk_OwnedRoot_IsIgnored()
    {
        using var db = new SqliteDatabase();
        await using var context = SeedAndOpen(db);
        var customer = await context.Customers.SingleAsync(c => c.Id == 2);

        var names = await WalkNamesAsync(context, 2, customer.Address);

        Assert.Empty(names);
    }

    [Fact]
    public async Task Walk_CancelledToken_Throws()
    {
        using var db = new SqliteDatabase();
        await using var context = SeedAndOpen(db);
        var order = await context.Orders.SingleAsync(o => o.Id == 2);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new RelationshipWalker(context, 0).WalkAsync([order], new CancellationToken(true)));
    }

    [Fact]
    public async Task Constructor_Guards()
    {
        using var db = new SqliteDatabase();
        await using var context = db.CreateContext();

        Assert.Throws<ArgumentNullException>(() => new RelationshipWalker(null!, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RelationshipWalker(context, -1));
        await Assert.ThrowsAsync<ArgumentNullException>(() => new RelationshipWalker(context, 0).WalkAsync(null!));
    }

    [Fact]
    public async Task Walk_SelfReferencingParentChain_IsFollowedToTheTop()
    {
        using var db = new SqliteDatabase();
        await using var context = SeedAndOpen(db);
        var product = await context.Products.SingleAsync(p => p.Id == 1);

        var names = await WalkNamesAsync(context, 0, product);

        // Product 1 is in Pizza (2), whose parent is Food (1); Food has no parent.
        Assert.Contains("Category:2", names);
        Assert.Contains("Category:1", names);
    }
}

public class Country
{
    public int Id { get; set; }

    public string Code { get; set; } = string.Empty;
}

public class City
{
    public int Id { get; set; }

    public string CountryCode { get; set; } = string.Empty;
}

public class CountryCityContext(DbContextOptions<CountryCityContext> options) : DbContext(options)
{
    public DbSet<Country> Countries => Set<Country>();

    public DbSet<City> Cities => Set<City>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Country>().HasAlternateKey(c => c.Code);
        modelBuilder.Entity<City>().HasOne<Country>().WithMany().HasForeignKey(c => c.CountryCode).HasPrincipalKey(c => c.Code);
    }
}
