using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace EfCoreSeedSnapshot.Tests;

public interface IHasEmail
{
    string Email { get; set; }
}

public class Member : IHasEmail
{
    public int Id { get; set; }

    public string Email { get; set; } = string.Empty;
}

public class Supplier : IHasEmail
{
    public int Id { get; set; }

    public string Email { get; set; } = string.Empty;
}

public abstract class Person
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;
}

public class Employee : Person
{
}

public class InterfaceRuleContext(DbContextOptions<InterfaceRuleContext> options) : DbContext(options)
{
    public DbSet<Member> Members => Set<Member>();

    public DbSet<Supplier> Suppliers => Set<Supplier>();

    public DbSet<Employee> Employees => Set<Employee>();
}

/// <summary>
/// A private SQLite in-memory database for <see cref="InterfaceRuleContext"/> that lives as long as this object.
/// </summary>
public sealed class InterfaceRuleDatabase : IDisposable
{
    private readonly SqliteConnection _connection;

    public InterfaceRuleDatabase()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        using var context = CreateContext();
        context.Database.EnsureCreated();
    }

    public InterfaceRuleContext CreateContext() =>
        new(new DbContextOptionsBuilder<InterfaceRuleContext>().UseSqlite(_connection).Options);

    public void Dispose() => _connection.Dispose();
}

public class InterfaceRuleTests
{
    [Fact]
    public void FindRule_InterfaceBinding_MatchesImplementingType()
    {
        var plan = SubsetPlan.Create().Root<Member>()
            .Anonymize<IHasEmail>(x => x.Email, Rules.FakeEmail)
            .Build();

        Assert.Same(Rules.FakeEmail, plan.FindRule(typeof(Member), "Email"));
        Assert.Null(plan.FindRule(typeof(Employee), "Email"));
    }

    [Fact]
    public void FindRule_ClassBindingWinsOverInterface()
    {
        var plan = SubsetPlan.Create().Root<Member>()
            .Anonymize<IHasEmail>(x => x.Email, Rules.FakeEmail)
            .Anonymize<Member>(m => m.Email, Rules.Hash)
            .Build();

        Assert.Same(Rules.Hash, plan.FindRule(typeof(Member), "Email"));
        Assert.Same(Rules.FakeEmail, plan.FindRule(typeof(Supplier), "Email"));
    }

    [Fact]
    public void FindRule_BaseClassBinding_StillApplies()
    {
        var plan = SubsetPlan.Create().Root<Employee>()
            .Anonymize<Person>(p => p.Name, Rules.FakeName)
            .Build();

        Assert.Same(Rules.FakeName, plan.FindRule(typeof(Employee), "Name"));
    }

    [Fact]
    public async Task Capture_InterfaceRule_AnonymizesAllImplementations()
    {
        using var db = new InterfaceRuleDatabase();
        await using (var seed = db.CreateContext())
        {
            seed.Members.Add(new Member { Id = 1, Email = "a@real.org" });
            seed.Suppliers.Add(new Supplier { Id = 1, Email = "b@real.org" });
            await seed.SaveChangesAsync();
        }

        var memberPlan = SubsetPlan.Create().Root<Member>()
            .Anonymize<IHasEmail>(x => x.Email, Rules.FakeEmail)
            .Build();
        var supplierPlan = SubsetPlan.Create().Root<Supplier>()
            .Anonymize<IHasEmail>(x => x.Email, Rules.FakeEmail)
            .Build();

        await using var context = db.CreateContext();
        var documents = new[]
        {
            await SeedSnapshot.CaptureDocumentAsync(context, memberPlan),
            await SeedSnapshot.CaptureDocumentAsync(context, supplierPlan),
        };

        var emails = documents
            .SelectMany(d => d.Rows)
            .Where(r => r.Values.ContainsKey("Email"))
            .Select(r => r.Values["Email"].GetString())
            .ToList();
        Assert.Equal(2, emails.Count);
        Assert.All(emails, e => Assert.EndsWith("@example.com", e, StringComparison.Ordinal));

        foreach (var document in documents)
        {
            using var stream = new MemoryStream();
            await SnapshotWriter.WriteAsync(stream, document);
            Assert.DoesNotContain("real.org", Encoding.UTF8.GetString(stream.ToArray()), StringComparison.Ordinal);
        }
    }
}
