using Microsoft.EntityFrameworkCore;

namespace EfCoreSeedSnapshot.Tests;

public class RelationshipWalkerTests
{
    private static async Task<List<string>> WalkAsync(int orderId, int depth)
    {
        using var db = new SqliteDatabase();
        await using (var seed = db.CreateContext())
        {
            ShopData.Seed(seed);
        }

        await using var context = db.CreateContext();
        var root = await context.Orders.SingleAsync(o => o.Id == orderId);
        var entries = await new RelationshipWalker(context, depth).WalkAsync([root]);
        return entries.Select(e => e.Metadata.ClrType.Name + ":" + e.Property("Id").CurrentValue).Order(StringComparer.Ordinal).ToList();
    }

    [Fact]
    public async Task Walk_DepthZero_PullsRequiredParentsOnly()
    {
        var items = await WalkAsync(2, depth: 0);

        Assert.Equal(["Customer:2", "Order:2"], items);
    }

    [Fact]
    public async Task Walk_DepthOne_PullsChildrenAndTheirParentsTransitively()
    {
        var items = await WalkAsync(2, depth: 1);

        Assert.Contains("OrderLine:21", items);
        Assert.Contains("OrderLine:22", items);
        Assert.Contains("Product:2", items);
        Assert.Contains("Product:3", items);
        Assert.Contains("Category:2", items);
        Assert.Contains("Category:1", items);
        Assert.Contains("Category:3", items);
        Assert.DoesNotContain("Order:5", items);
    }

    [Fact]
    public async Task Walk_FollowsNullableCycleForeignKeyToParent()
    {
        var items = await WalkAsync(1, depth: 0);

        Assert.Contains("Customer:1", items);
        Assert.Contains("Order:4", items);
    }
}
