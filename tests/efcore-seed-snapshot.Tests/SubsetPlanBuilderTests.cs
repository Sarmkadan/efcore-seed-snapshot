namespace EfCoreSeedSnapshot.Tests;

public class SubsetPlanBuilderTests
{
    [Fact]
    public void Build_WithoutRoot_Throws()
    {
        Assert.Throws<InvalidOperationException>(() => SubsetPlan.Create().Build());
    }

    [Fact]
    public void Anonymize_ExtractsPropertyNamesIncludingBoxedValues()
    {
        var plan = SubsetPlan.Create()
            .Root<Order>()
            .Anonymize<Customer>(c => c.Email, Rules.FakeEmail)
            .Anonymize<Order>(o => o.Total, Rules.Constant(1m))
            .Build();

        Assert.Same(Rules.FakeEmail, plan.FindRule(typeof(Customer), "Email"));
        Assert.NotNull(plan.FindRule(typeof(Order), "Total"));
        Assert.Null(plan.FindRule(typeof(Customer), "Name"));
    }

    [Fact]
    public void Anonymize_NestedMemberAccess_IsRejected()
    {
        var builder = SubsetPlan.Create().Root<Customer>();

        Assert.Throws<ArgumentException>(() => builder.Anonymize<Customer>(c => c.Address.Street, Rules.FakeStreet));
    }

    [Fact]
    public void Anonymize_SamePropertyTwice_LastRuleWins()
    {
        var plan = SubsetPlan.Create().Root<Customer>()
            .Anonymize<Customer>(c => c.Email, Rules.Hash)
            .Anonymize<Customer>(c => c.Email, Rules.FakeEmail)
            .Build();

        Assert.Single(plan.Rules);
        Assert.Same(Rules.FakeEmail, plan.FindRule(typeof(Customer), "Email"));
    }

    [Fact]
    public void MaxDepth_Negative_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => SubsetPlan.Create().MaxDepth(-1));
    }

    [Fact]
    public async Task Capture_RuleOnForeignKey_IsRejected()
    {
        using var db = new SqliteDatabase();
        await using var context = db.CreateContext();
        var plan = SubsetPlan.Create().Root<Order>().Anonymize<Order>(o => o.CustomerId, Rules.Constant(1)).Build();

        await Assert.ThrowsAsync<InvalidOperationException>(() => SeedSnapshot.CaptureDocumentAsync(context, plan));
    }
}
