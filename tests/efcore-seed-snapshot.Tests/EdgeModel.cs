using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace EfCoreSeedSnapshot.Tests;

/// <summary>Composite primary key, referenced through a composite foreign key.</summary>
public class EdgeInvoice
{
    public int TenantId { get; set; }

    public int Number { get; set; }

    public string Title { get; set; } = string.Empty;
}

public class EdgeInvoiceLine
{
    public int Id { get; set; }

    public int TenantId { get; set; }

    public int InvoiceNumber { get; set; }

    public int Quantity { get; set; }

    public EdgeInvoice? Invoice { get; set; }
}

/// <summary>String primary key.</summary>
public class EdgeSite
{
    public string Code { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;
}

/// <summary>Guid primary key, referencing a string key.</summary>
public class EdgeDevice
{
    public Guid Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string SiteCode { get; set; } = string.Empty;

    public EdgeSite? Site { get; set; }
}

/// <summary>Integer key, referencing a Guid key.</summary>
public class EdgeReading
{
    public int Id { get; set; }

    public Guid DeviceId { get; set; }

    public decimal Value { get; set; }

    public EdgeDevice? Device { get; set; }
}

public class EdgeArticle
{
    public int Id { get; set; }

    public string Title { get; set; } = string.Empty;
}

/// <summary>Its foreign key to <see cref="EdgeArticle"/> exists only as the shadow property <c>ArticleId</c>.</summary>
public class EdgeComment
{
    public int Id { get; set; }

    public string Body { get; set; } = string.Empty;
}

/// <summary>Base type of a table-per-hierarchy hierarchy.</summary>
public class EdgeVehicle
{
    public int Id { get; set; }

    public string Plate { get; set; } = string.Empty;
}

/// <summary>A derived type that declares its own foreign key inside the shared table.</summary>
public class EdgeCar : EdgeVehicle
{
    public int? GarageId { get; set; }

    public EdgeGarage? Garage { get; set; }
}

public class EdgeBike : EdgeVehicle
{
}

public class EdgeGarage
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;
}

/// <summary>A → B → C → A cycle made of nullable foreign keys.</summary>
public class EdgeCycleA
{
    public int Id { get; set; }

    public int? BId { get; set; }

    public EdgeCycleB? B { get; set; }
}

public class EdgeCycleB
{
    public int Id { get; set; }

    public int? CId { get; set; }

    public EdgeCycleC? C { get; set; }
}

public class EdgeCycleC
{
    public int Id { get; set; }

    public int? AId { get; set; }

    public EdgeCycleA? A { get; set; }
}

public class EdgeContext(DbContextOptions<EdgeContext> options) : DbContext(options)
{
    public DbSet<EdgeInvoice> Invoices => Set<EdgeInvoice>();

    public DbSet<EdgeInvoiceLine> InvoiceLines => Set<EdgeInvoiceLine>();

    public DbSet<EdgeSite> Sites => Set<EdgeSite>();

    public DbSet<EdgeDevice> Devices => Set<EdgeDevice>();

    public DbSet<EdgeReading> Readings => Set<EdgeReading>();

    public DbSet<EdgeArticle> Articles => Set<EdgeArticle>();

    public DbSet<EdgeComment> Comments => Set<EdgeComment>();

    public DbSet<EdgeVehicle> Vehicles => Set<EdgeVehicle>();

    public DbSet<EdgeGarage> Garages => Set<EdgeGarage>();

    public DbSet<EdgeCycleA> CycleAs => Set<EdgeCycleA>();

    public DbSet<EdgeCycleB> CycleBs => Set<EdgeCycleB>();

    public DbSet<EdgeCycleC> CycleCs => Set<EdgeCycleC>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<EdgeInvoice>().HasKey(i => new { i.TenantId, i.Number });
        modelBuilder.Entity<EdgeSite>().HasKey(s => s.Code);
        modelBuilder.Entity<EdgeInvoiceLine>()
            .HasOne(l => l.Invoice).WithMany().HasForeignKey(l => new { l.TenantId, l.InvoiceNumber });
        modelBuilder.Entity<EdgeDevice>()
            .HasOne(d => d.Site).WithMany().HasForeignKey(d => d.SiteCode);
        modelBuilder.Entity<EdgeReading>()
            .HasOne(r => r.Device).WithMany().HasForeignKey(r => r.DeviceId);
        modelBuilder.Entity<EdgeComment>().Property<int?>("ArticleId");
        modelBuilder.Entity<EdgeComment>()
            .HasOne<EdgeArticle>().WithMany().HasForeignKey("ArticleId");
        modelBuilder.Entity<EdgeBike>();
        modelBuilder.Entity<EdgeCar>()
            .HasOne(c => c.Garage).WithMany().HasForeignKey(c => c.GarageId);
        modelBuilder.Entity<EdgeCycleA>()
            .HasOne(a => a.B).WithMany().HasForeignKey(a => a.BId);
        modelBuilder.Entity<EdgeCycleB>()
            .HasOne(b => b.C).WithMany().HasForeignKey(b => b.CId);
        modelBuilder.Entity<EdgeCycleC>()
            .HasOne(c => c.A).WithMany().HasForeignKey(c => c.AId);
    }
}

/// <summary>
/// A private SQLite in-memory database for <see cref="EdgeContext"/> that lives as long as this object.
/// </summary>
public sealed class EdgeDatabase : IDisposable
{
    private readonly SqliteConnection _connection;

    public EdgeDatabase()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        using var context = CreateContext();
        context.Database.EnsureCreated();
    }

    public EdgeContext CreateContext() =>
        new(new DbContextOptionsBuilder<EdgeContext>().UseSqlite(_connection).Options);

    public void Dispose() => _connection.Dispose();
}

public static class EdgeData
{
    public static readonly Guid NorthDeviceId = Guid.Parse("6f1c9a52-3b0e-4c1d-8f27-0a9d3e5b7c11");

    public static readonly Guid SouthDeviceId = Guid.Parse("c2d4e6f8-1a3b-4c5d-9e7f-b0a1c2d3e4f5");

    public static readonly Guid WestDeviceId = Guid.Parse("0e1f2a3b-4c5d-4e6f-8a9b-c0d1e2f3a4b5");

    /// <summary>
    /// Connected data for every type: two invoices of tenant 1 and one of tenant 2, two sites with devices and readings,
    /// one article with two comments (shadow FK), a garage with cars and a bike, and a closed three-table cycle.
    /// </summary>
    public static void Seed(EdgeContext context)
    {
        context.Sites.AddRange(
            new EdgeSite { Code = "north", Name = "North" },
            new EdgeSite { Code = "south", Name = "South" });
        context.Devices.AddRange(
            new EdgeDevice { Id = NorthDeviceId, Name = "Sensor", SiteCode = "north" },
            new EdgeDevice { Id = SouthDeviceId, Name = "Pump", SiteCode = "south" });
        context.Readings.AddRange(
            new EdgeReading { Id = 1, DeviceId = NorthDeviceId, Value = 21.5m },
            new EdgeReading { Id = 2, DeviceId = SouthDeviceId, Value = 3m });

        context.Invoices.AddRange(
            new EdgeInvoice { TenantId = 1, Number = 100, Title = "Alpha" },
            new EdgeInvoice { TenantId = 1, Number = 101, Title = "Beta" },
            new EdgeInvoice { TenantId = 2, Number = 100, Title = "Gamma" });
        context.InvoiceLines.AddRange(
            new EdgeInvoiceLine { Id = 1, TenantId = 1, InvoiceNumber = 100, Quantity = 2 },
            new EdgeInvoiceLine { Id = 2, TenantId = 1, InvoiceNumber = 101, Quantity = 1 },
            new EdgeInvoiceLine { Id = 3, TenantId = 2, InvoiceNumber = 100, Quantity = 5 });

        context.Garages.Add(new EdgeGarage { Id = 1, Name = "Main" });
        context.Vehicles.AddRange(
            new EdgeCar { Id = 1, Plate = "AB-1", GarageId = 1 },
            new EdgeBike { Id = 2, Plate = "BK-2" },
            new EdgeCar { Id = 3, Plate = "CD-3" });

        context.Articles.Add(new EdgeArticle { Id = 1, Title = "Hello" });
        var first = new EdgeComment { Id = 1, Body = "first" };
        var second = new EdgeComment { Id = 2, Body = "second" };
        context.Comments.AddRange(first, second);
        context.Entry(first).Property<int?>("ArticleId").CurrentValue = 1;
        context.Entry(second).Property<int?>("ArticleId").CurrentValue = 1;

        context.SaveChanges();

        // The cycle is inserted with null keys and closed afterwards, like the snapshot's deferred updates do.
        var a = new EdgeCycleA { Id = 1 };
        var b = new EdgeCycleB { Id = 1 };
        var c = new EdgeCycleC { Id = 1 };
        context.AddRange(a, b, c);
        context.SaveChanges();
        a.BId = 1;
        b.CId = 1;
        c.AId = 1;
        context.SaveChanges();
        context.ChangeTracker.Clear();
    }

    /// <summary>
    /// Rows that share no Guid or string key with <see cref="Seed"/>, and integer keys that collide with it.
    /// Used as a target that already holds data when a snapshot is applied with <see cref="EfCoreSeedSnapshot.KeyStrategy.Remap"/>.
    /// </summary>
    public static void SeedUnrelated(EdgeContext context)
    {
        context.Sites.Add(new EdgeSite { Code = "west", Name = "West" });
        context.Devices.Add(new EdgeDevice { Id = WestDeviceId, Name = "Meter", SiteCode = "west" });
        context.Readings.Add(new EdgeReading { Id = 1, DeviceId = WestDeviceId, Value = 7m });
        context.Invoices.Add(new EdgeInvoice { TenantId = 9, Number = 999, Title = "Unrelated" });
        context.InvoiceLines.Add(new EdgeInvoiceLine { Id = 1, TenantId = 9, InvoiceNumber = 999, Quantity = 1 });
        context.SaveChanges();
        context.ChangeTracker.Clear();
    }
}
