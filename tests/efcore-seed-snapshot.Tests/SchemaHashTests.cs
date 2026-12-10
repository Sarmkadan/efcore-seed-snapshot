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
}
