using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace EfCoreSeedSnapshot.Tests;

public class Customer
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string Email { get; set; } = string.Empty;

    public string? Phone { get; set; }

    public Address Address { get; set; } = new();

    public int? FavoriteOrderId { get; set; }

    public Order? FavoriteOrder { get; set; }

    public List<Order> Orders { get; set; } = [];
}

public class Address
{
    public string Street { get; set; } = string.Empty;

    public string City { get; set; } = string.Empty;

    public string Zip { get; set; } = string.Empty;
}

public class Order
{
    public int Id { get; set; }

    public int CustomerId { get; set; }

    public Customer Customer { get; set; } = null!;

    public DateTime PlacedAt { get; set; }

    public decimal Total { get; set; }

    public Address? ShippingAddress { get; set; }

    public List<OrderLine> Lines { get; set; } = [];
}

public class OrderLine
{
    public int Id { get; set; }

    public int OrderId { get; set; }

    public Order Order { get; set; } = null!;

    public int ProductId { get; set; }

    public Product Product { get; set; } = null!;

    public int Quantity { get; set; }
}

public class Product
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string Sku { get; set; } = string.Empty;

    public int CategoryId { get; set; }

    public Category Category { get; set; } = null!;
}

public class Category
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public int? ParentId { get; set; }

    public Category? Parent { get; set; }

    public List<Category> Children { get; set; } = [];
}

public class ShopContext(DbContextOptions<ShopContext> options) : DbContext(options)
{
    public DbSet<Customer> Customers => Set<Customer>();

    public DbSet<Order> Orders => Set<Order>();

    public DbSet<OrderLine> OrderLines => Set<OrderLine>();

    public DbSet<Product> Products => Set<Product>();

    public DbSet<Category> Categories => Set<Category>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Customer>(b =>
        {
            b.OwnsOne(c => c.Address);
            b.HasMany(c => c.Orders).WithOne(o => o.Customer).HasForeignKey(o => o.CustomerId);
            b.HasOne(c => c.FavoriteOrder).WithMany().HasForeignKey(c => c.FavoriteOrderId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<Order>().OwnsOne(o => o.ShippingAddress);
        modelBuilder.Entity<Category>().HasOne(c => c.Parent).WithMany(c => c.Children).HasForeignKey(c => c.ParentId);
    }
}

/// <summary>A minimal unrelated model, used to provoke schema mismatches.</summary>
public class Tag
{
    public int Id { get; set; }

    public string Label { get; set; } = string.Empty;
}

public class TagContext(DbContextOptions<TagContext> options) : DbContext(options)
{
    public DbSet<Tag> Tags => Set<Tag>();
}

/// <summary>
/// A private SQLite in-memory database that lives as long as this object.
/// </summary>
public sealed class SqliteDatabase : IDisposable
{
    private readonly SqliteConnection _connection;

    public SqliteDatabase()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        using var context = CreateContext();
        context.Database.EnsureCreated();
    }

    public ShopContext CreateContext() =>
        new(new DbContextOptionsBuilder<ShopContext>().UseSqlite(_connection).Options);

    public void Dispose() => _connection.Dispose();
}

public static class ShopData
{
    public static readonly DateTime BaseDate = new(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc);

    /// <summary>
    /// 3 categories (Food > Pizza, Drinks), 3 products, 3 customers, 6 orders with lines.
    /// Customer 1 has a favourite order, closing the Customer/Order cycle.
    /// </summary>
    public static void Seed(ShopContext context)
    {
        var food = new Category { Id = 1, Name = "Food" };
        var pizza = new Category { Id = 2, Name = "Pizza", Parent = food };
        var drinks = new Category { Id = 3, Name = "Drinks" };
        context.Categories.AddRange(food, pizza, drinks);

        var margherita = new Product { Id = 1, Name = "Margherita", Sku = "PZ-0001", Category = pizza };
        var diavola = new Product { Id = 2, Name = "Diavola", Sku = "PZ-0002", Category = pizza };
        var water = new Product { Id = 3, Name = "Water", Sku = "DR-0100", Category = drinks };
        context.Products.AddRange(margherita, diavola, water);

        var customers = new[]
        {
            new Customer { Id = 1, Name = "Maria Rossi", Email = "maria@rossi.it", Phone = "+39 333 1234567", Address = new Address { Street = "Via Roma 1", City = "Hamburg", Zip = "20095" } },
            new Customer { Id = 2, Name = "Jan Becker", Email = "jan@becker.de", Address = new Address { Street = "Hafenstrasse 9", City = "Hamburg", Zip = "20359" } },
            new Customer { Id = 3, Name = "Lea Wolf", Email = "lea@wolf.de", Phone = "+49 170 0000000", Address = new Address { Street = "Elbchaussee 3", City = "Hamburg", Zip = "22763" } },
        };
        context.Customers.AddRange(customers);

        for (var i = 1; i <= 6; i++)
        {
            var customer = customers[(i - 1) % 3];
            var order = new Order
            {
                Id = i,
                Customer = customer,
                PlacedAt = BaseDate.AddDays(i),
                Total = 9.5m * i,
                ShippingAddress = i % 2 == 0 ? new Address { Street = "Depot " + i, City = "Altona", Zip = "2276" + i } : null,
            };
            order.Lines.Add(new OrderLine { Id = (i * 10) + 1, Product = i % 2 == 0 ? diavola : margherita, Quantity = i });
            order.Lines.Add(new OrderLine { Id = (i * 10) + 2, Product = water, Quantity = 1 });
            context.Orders.Add(order);
        }

        context.SaveChanges();
        customers[0].FavoriteOrderId = 4;
        context.SaveChanges();
        context.ChangeTracker.Clear();
    }
}
