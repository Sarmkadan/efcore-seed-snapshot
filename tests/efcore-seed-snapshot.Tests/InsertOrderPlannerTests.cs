namespace EfCoreSeedSnapshot.Tests;

public class InsertOrderPlannerTests
{
    private static InsertOrderPlan BuildPlan()
    {
        using var db = new SqliteDatabase();
        using var context = db.CreateContext();
        return InsertOrderPlanner.Build(context.Model);
    }

    private static int Position(InsertOrderPlan plan, Type type) =>
        plan.Order.Select((t, i) => (t, i)).Single(x => x.t.ClrType == type).i;

    [Fact]
    public void Build_PlacesPrincipalsBeforeDependents()
    {
        var plan = BuildPlan();

        Assert.True(Position(plan, typeof(Category)) < Position(plan, typeof(Product)));
        Assert.True(Position(plan, typeof(Product)) < Position(plan, typeof(OrderLine)));
        Assert.True(Position(plan, typeof(Order)) < Position(plan, typeof(OrderLine)));
        Assert.True(Position(plan, typeof(Customer)) < Position(plan, typeof(Order)));
    }

    [Fact]
    public void Build_ExcludesOwnedTypes()
    {
        var plan = BuildPlan();

        Assert.DoesNotContain(plan.Order, t => t.ClrType == typeof(Address));
        Assert.Equal(5, plan.Order.Count);
    }

    [Fact]
    public void Build_DefersSelfReferenceAndNullableCycleForeignKey()
    {
        var plan = BuildPlan();
        var deferred = plan.DeferredForeignKeys.Select(fk => fk.DeclaringEntityType.ClrType.Name + "." + fk.Properties[0].Name).Order().ToList();

        Assert.Equal(["Category.ParentId", "Customer.FavoriteOrderId"], deferred);
    }
}
