using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace EfCoreSeedSnapshot.Tests;

public class SchemaHashTests
{
    [Fact]
    public void Compute_IsStableAcrossContextInstances()
    {
        using var db1 = new SqliteDatabase();
        using var db2 = new SqliteDatabase();
        using var a = db1.CreateContext();
        using var b = db2.CreateContext();

        Assert.Equal(SchemaHash.Compute(a.Model), SchemaHash.Compute(b.Model));
        Assert.Matches("^[0-9a-f]{64}$", SchemaHash.Compute(a.Model));
    }

    [Fact]
    public void Compute_DiffersForDifferentModels()
    {
        using var db = new SqliteDatabase();
        using var shop = db.CreateContext();
        using var connection = new SqliteConnection("DataSource=:memory:");
        using var tags = new TagContext(new DbContextOptionsBuilder<TagContext>().UseSqlite(connection).Options);

        Assert.NotEqual(SchemaHash.Compute(shop.Model), SchemaHash.Compute(tags.Model));
    }

    [Theory]
    [InlineData(typeof(string), "System.String")]
    [InlineData(typeof(int?), "System.Int32")]
    [InlineData(typeof(byte[]), "System.Byte[]")]
    [InlineData(typeof(List<string>), "System.Collections.Generic.List<System.String>")]
    [InlineData(typeof(Dictionary<string, int?>), "System.Collections.Generic.Dictionary<System.String,System.Nullable<System.Int32>>")]
    [InlineData(typeof(List<int>[]), "System.Collections.Generic.List<System.Int32>[]")]
    public void TypeName_IsAssemblyIndependent(Type type, string expected)
    {
        Assert.Equal(expected, SchemaHash.TypeName(type));
    }

    [Theory]
    [InlineData(typeof(string))]
    [InlineData(typeof(int?))]
    [InlineData(typeof(byte[]))]
    [InlineData(typeof(List<string>))]
    [InlineData(typeof(Dictionary<string, int?>))]
    [InlineData(typeof(List<int>[]))]
    public void TypeName_NeverContainsAssemblyVersion(Type type)
    {
        var name = SchemaHash.TypeName(type);

        Assert.DoesNotContain("Version=", name);
        Assert.DoesNotContain("PublicKeyToken", name);
    }

    [Fact]
    public void Compute_ModelWithPrimitiveCollection_IsStable()
    {
        using var first = new ArticleContext(new DbContextOptionsBuilder<ArticleContext>().UseSqlite("DataSource=:memory:").Options);
        using var second = new ArticleContext(new DbContextOptionsBuilder<ArticleContext>().UseSqlite("DataSource=:memory:").Options);

        var hash = SchemaHash.Compute(first.Model);

        Assert.Equal(hash, SchemaHash.Compute(second.Model));
        Assert.Matches("^[0-9a-f]{64}$", hash);
    }
}

public class Article
{
    public int Id { get; set; }

    public List<string> Tags { get; set; } = [];
}

public class ArticleContext(DbContextOptions<ArticleContext> options) : DbContext(options)
{
    public DbSet<Article> Articles => Set<Article>();
}
