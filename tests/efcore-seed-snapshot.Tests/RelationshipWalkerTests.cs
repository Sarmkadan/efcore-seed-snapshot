using Microsoft.EntityFrameworkCore;

namespace EfCoreSeedSnapshot.Tests;

public class RelationshipWalkerTests
{
    private static Task<List<string>> WalkAsync(int orderId, int depth) =>
        WalkAsync(depth, async context => [await context.Orders.SingleAsync(o => o.Id == orderId)]);

    private static async Task<List<string>> WalkAsync(int depth, Func<ShopContext, Task<object[]>> selectRoots)
    {
        using var db = new SqliteDatabase();
        await using (var seed = db.CreateContext())
        {
            ShopData.Seed(seed);
        }

        await using var context = db.CreateContext();
        var entries = await new RelationshipWalker(context, depth).WalkAsync(await selectRoots(context));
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

    [Fact]
    public async Task Walk_ParentOfRoot_DoesNotPullSiblingOrders()
    {
        // Customer 2 has orders 2 and 5; order 2 is the root, so order 5 is a sibling reached only by going up.
        var items = await WalkAsync(2, depth: 2);

        Assert.Contains("Customer:2", items);
        Assert.Contains("Order:2", items);
        Assert.Contains("OrderLine:21", items);
        Assert.Contains("OrderLine:22", items);
        Assert.DoesNotContain("Order:5", items);
        Assert.DoesNotContain("OrderLine:51", items);
    }

    [Fact]
    public async Task Walk_ChildrenOfChildren_StillFollowedByDepth()
    {
        var items = await WalkAsync(depth: 2, selectRoots: async context => [await context.Customers.SingleAsync(c => c.Id == 2)]);

        Assert.Contains("Order:2", items);
        Assert.Contains("Order:5", items);
        Assert.Contains("OrderLine:21", items);
        Assert.Contains("OrderLine:52", items);
    }

    [Fact]
    public async Task Walk_EntityReachedAsParentThenAsChild_IsExpandedOnce()
    {
        // Order 4 is first reached as the favourite order of customer 1 (a parent of the line root's order, walked up),
        // then as a child of customer 1 (walked down), and must then expand into its own lines exactly once.
        var items = await WalkAsync(depth: 2, selectRoots: async context =>
        [
            await context.OrderLines.SingleAsync(l => l.Id == 41),
            await context.Customers.SingleAsync(c => c.Id == 1),
        ]);

        Assert.Equal(items.Distinct(StringComparer.Ordinal).Count(), items.Count);
        Assert.Contains("Order:4", items);
        Assert.Contains("OrderLine:41", items);
        Assert.Contains("OrderLine:42", items);
    }
}
