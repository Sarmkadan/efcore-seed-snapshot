using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace EfCoreSeedSnapshot.Tests;

public class Shelter
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public List<Animal> Animals { get; set; } = [];
}

public abstract class Animal
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public int ShelterId { get; set; }

    public Shelter Shelter { get; set; } = null!;

    public int? BuddyId { get; set; }

    public Animal? Buddy { get; set; }
}

public class Dog : Animal
{
    public string Breed { get; set; } = string.Empty;
}

public class Cat : Animal
{
    public int Lives { get; set; }

    public bool Indoor { get; set; }
}

/// <summary>A table-per-hierarchy model: Animal is the root of a single table with a Discriminator column.</summary>
public class AnimalContext(DbContextOptions<AnimalContext> options) : DbContext(options)
{
    public DbSet<Shelter> Shelters => Set<Shelter>();

    public DbSet<Animal> Animals => Set<Animal>();

    public DbSet<Dog> Dogs => Set<Dog>();

    public DbSet<Cat> Cats => Set<Cat>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Shelter>().HasMany(s => s.Animals).WithOne(a => a.Shelter).HasForeignKey(a => a.ShelterId);
        modelBuilder.Entity<Animal>().HasOne(a => a.Buddy).WithMany().HasForeignKey(a => a.BuddyId).OnDelete(DeleteBehavior.Restrict);
    }
}

/// <summary>
/// A private SQLite in-memory database for <see cref="AnimalContext"/>, kept open for the lifetime of this object.
/// </summary>
public sealed class AnimalDatabase : IDisposable
{
    private readonly SqliteConnection _connection;

    public AnimalDatabase()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        using var context = CreateContext();
        context.Database.EnsureCreated();
    }

    public AnimalContext CreateContext() =>
        new(new DbContextOptionsBuilder<AnimalContext>().UseSqlite(_connection).Options);

    public void Dispose() => _connection.Dispose();
}

public static class AnimalData
{
    /// <summary>
    /// Shelter 1 holds Dog 1 (Rex, buddy Cat 2), Cat 2 (Tom, buddy Dog 3) and Dog 3 (Fido, no buddy); shelter 2 holds Cat 4.
    /// </summary>
    public static void Seed(AnimalContext context)
    {
        context.Shelters.AddRange(
            new Shelter { Id = 1, Name = "North" },
            new Shelter { Id = 2, Name = "South" });
        context.Animals.Add(new Dog { Id = 3, Name = "Fido", Breed = "Collie", ShelterId = 1 });
        context.SaveChanges();
        context.Animals.Add(new Cat { Id = 2, Name = "Tom", Lives = 9, Indoor = true, ShelterId = 1, BuddyId = 3 });
        context.SaveChanges();
        context.Animals.Add(new Dog { Id = 1, Name = "Rex", Breed = "Beagle", ShelterId = 1, BuddyId = 2 });
        context.Animals.Add(new Cat { Id = 4, Name = "Mia", Lives = 7, Indoor = false, ShelterId = 2 });
        context.SaveChanges();
        context.ChangeTracker.Clear();
    }
}

public sealed class InheritanceTests : IDisposable
{
    private readonly AnimalDatabase _source = new();
    private readonly AnimalDatabase _target = new();

    public InheritanceTests()
    {
        using var context = _source.CreateContext();
        AnimalData.Seed(context);
    }

    public void Dispose()
    {
        _source.Dispose();
        _target.Dispose();
    }

    private async Task<SeedSnapshotDocument> CaptureAsync(SubsetPlan plan)
    {
        await using var context = _source.CreateContext();
        return await SeedSnapshot.CaptureDocumentAsync(context, plan);
    }

    [Fact]
    public async Task Capture_WritesConcreteTypeNamesAndDiscriminator()
    {
        var document = await CaptureAsync(SubsetPlan.Create().Root<Shelter>(q => q.Where(s => s.Id == 1)).MaxDepth(1).Build());

        Assert.Single(document.Rows, r => r.EntityType == typeof(Shelter).FullName);
        Assert.Equal(2, document.Rows.Count(r => r.EntityType == typeof(Dog).FullName));
        Assert.Single(document.Rows, r => r.EntityType == typeof(Cat).FullName);
        Assert.DoesNotContain(document.Rows, r => r.EntityType == typeof(Animal).FullName);

        var animals = document.Rows.Where(r => r.EntityType is var t && (t == typeof(Dog).FullName || t == typeof(Cat).FullName)).ToList();
        Assert.Equal(3, animals.Count);
        foreach (var row in animals)
        {
            var expected = row.EntityType == typeof(Dog).FullName ? "Dog" : "Cat";
            Assert.Equal(expected, row.Values["Discriminator"].GetString());
        }
    }

    [Fact]
    public async Task Walk_RootedAtDerivedEntity_PullsBuddyOfOtherDerivedType()
    {
        var document = await CaptureAsync(SubsetPlan.Create().Root<Dog>(q => q.Where(d => d.Id == 1)).MaxDepth(0).Build());

        var ids = document.Rows.Select(r => (r.EntityType, Id: r.Values["Id"].GetInt32())).ToList();
        Assert.Contains((typeof(Dog).FullName!, 1), ids);
        Assert.Contains((typeof(Cat).FullName!, 2), ids);
        Assert.Contains((typeof(Dog).FullName!, 3), ids);
        Assert.Contains((typeof(Shelter).FullName!, 1), ids);
        Assert.DoesNotContain((typeof(Cat).FullName!, 4), ids);
        Assert.Equal(4, ids.Count);
    }

    [Fact]
    public async Task Apply_Preserve_RestoresTypesPropertiesAndBuddyLinks()
    {
        var document = await CaptureAsync(SubsetPlan.Create().Root<Shelter>(q => q.Where(s => s.Id == 1)).MaxDepth(1).Build());

        await using (var target = _target.CreateContext())
        {
            var result = await SeedSnapshot.ApplyAsync(target, document);
            Assert.Equal(2, result.DeferredUpdates);
        }

        await using var check = _target.CreateContext();
        Assert.Equal(2, await check.Set<Dog>().CountAsync());
        Assert.Equal(1, await check.Set<Cat>().CountAsync());

        var rex = await check.Set<Dog>().SingleAsync(d => d.Id == 1);
        var tom = await check.Set<Cat>().SingleAsync(c => c.Id == 2);
        Assert.Equal(2, rex.BuddyId);
        Assert.Equal(3, tom.BuddyId);
        Assert.Equal(9, tom.Lives);
        Assert.True(tom.Indoor);
        Assert.Equal("Beagle", rex.Breed);
    }

    [Fact]
    public async Task Apply_Remap_IntoPopulatedTarget_RewritesBuddyAndShelterKeys()
    {
        // Both shelters with their animals: the whole seed, so the target ends up with 4 + 4 animals.
        var document = await CaptureAsync(SubsetPlan.Create().Root<Shelter>().MaxDepth(1).Build());

        await using (var seeded = _target.CreateContext())
        {
            AnimalData.Seed(seeded);
        }

        await using (var target = _target.CreateContext())
        {
            await SeedSnapshot.ApplyAsync(target, document, new ApplyOptions { KeyStrategy = KeyStrategy.Remap });
        }

        await using var check = _target.CreateContext();
        Assert.Equal(8, await check.Animals.CountAsync());

        var newRex = await check.Set<Dog>().Include(d => d.Buddy).SingleAsync(d => d.Name == "Rex" && d.Id > 4);
        var buddy = Assert.IsType<Cat>(newRex.Buddy);
        Assert.Equal("Tom", buddy.Name);
        Assert.True(buddy.Id > 4);

        var newAnimals = await check.Animals.Where(a => a.Id > 4).ToListAsync();
        Assert.Equal(4, newAnimals.Count);
        Assert.All(newAnimals, a => Assert.True(a.ShelterId > 2));
    }

    [Fact]
    public async Task Anonymize_RuleOnBaseProperty_AppliesToDerivedRows()
    {
        var document = await CaptureAsync(
            SubsetPlan.Create()
                .Root<Shelter>(q => q.Where(s => s.Id == 1))
                .MaxDepth(1)
                .Anonymize<Animal>(a => a.Name, Rules.Hash)
                .Build());

        var names = document.Rows
            .Where(r => r.EntityType == typeof(Dog).FullName || r.EntityType == typeof(Cat).FullName)
            .Select(r => r.Values["Name"].GetString()!)
            .ToList();
        Assert.Equal(3, names.Count);
        Assert.All(names, n => Assert.Matches("^[0-9a-f]{16}$", n));
    }

    [Fact]
    public void InsertOrder_PlacesShelterBeforeAnimalTypes()
    {
        using var context = _source.CreateContext();
        var plan = InsertOrderPlanner.Build(context.Model);

        var shelter = plan.IndexOf(context.Model.FindEntityType(typeof(Shelter))!);
        Assert.True(shelter < plan.IndexOf(context.Model.FindEntityType(typeof(Dog))!));
        Assert.True(shelter < plan.IndexOf(context.Model.FindEntityType(typeof(Cat))!));
    }
}
