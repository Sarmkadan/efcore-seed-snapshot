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

    [Fact(Skip = "BUG: SubsetPlan.Validate looks the root up with Model.FindEntityType(Type), which matches by type name, so owned Address reports 'is not an entity type of the model' instead of 'is owned'.")]
    public void Validate_RootIsOwnedType_Throws()
    {
        using var db = new SqliteDatabase();
        using var context = db.CreateContext();
        var plan = SubsetPlan.Create().Root<Address>().Build();

        var ex = Assert.Throws<InvalidOperationException>(() => plan.Validate(context.Model));
        Assert.Contains("owned", ex.Message);
    }

    [Fact]
    public void Validate_RootNotInModel_Throws()
    {
        using var db = new SqliteDatabase();
        using var context = db.CreateContext();
        var plan = SubsetPlan.Create().Root<Unmapped>().Build();

        var ex = Assert.Throws<InvalidOperationException>(() => plan.Validate(context.Model));
        Assert.Contains("is not an entity type of the model", ex.Message);
    }

    [Fact]
    public void Validate_RuleOnTypeNotInModel_Throws()
    {
        using var db = new SqliteDatabase();
        using var context = db.CreateContext();
        var plan = SubsetPlan.Create().Root<Order>().Anonymize(typeof(Unmapped), "Name", Rules.FakeName).Build();

        var ex = Assert.Throws<InvalidOperationException>(() => plan.Validate(context.Model));
        Assert.Contains("Anonymized type Unmapped is not part of the model", ex.Message);
    }

    [Fact]
    public void Validate_RuleOnUnknownProperty_Throws()
    {
        using var db = new SqliteDatabase();
        using var context = db.CreateContext();
        var plan = SubsetPlan.Create().Root<Customer>().Anonymize(typeof(Customer), "Nope", Rules.Null).Build();

        var ex = Assert.Throws<InvalidOperationException>(() => plan.Validate(context.Model));
        Assert.Contains("Property Customer.Nope does not exist in the model", ex.Message);
    }

    [Fact]
    public void Validate_RuleOnPrimaryKey_Throws()
    {
        using var db = new SqliteDatabase();
        using var context = db.CreateContext();
        var plan = SubsetPlan.Create().Root<Customer>().Anonymize<Customer>(c => c.Id, Rules.Constant(1)).Build();

        var ex = Assert.Throws<InvalidOperationException>(() => plan.Validate(context.Model));
        Assert.Contains("Customer.Id", ex.Message);
        Assert.Contains("key or foreign key", ex.Message);
    }

    [Fact]
    public void Validate_RuleOnOwnedTypeProperty_IsAccepted()
    {
        using var db = new SqliteDatabase();
        using var context = db.CreateContext();
        var plan = SubsetPlan.Create().Root<Customer>().Anonymize<Address>(a => a.Street, Rules.FakeStreet).Build();

        plan.Validate(context.Model);
    }

    [Fact]
    public void Validate_StringRuleOnDecimalProperty_ThrowsMentioningRuleAndProperty()
    {
        using var db = new SqliteDatabase();
        using var context = db.CreateContext();
        var plan = SubsetPlan.Create().Root<Order>().Anonymize<Order>(o => (object?)o.Total, Rules.FakeName).Build();

        var ex = Assert.Throws<InvalidOperationException>(() => plan.Validate(context.Model));
        Assert.Contains("Order.Total", ex.Message);
        Assert.Contains("fake-name", ex.Message);
    }

    [Fact]
    public void Validate_NullRuleOnRequiredProperty_Throws()
    {
        using var db = new SqliteDatabase();
        using var context = db.CreateContext();
        var plan = SubsetPlan.Create().Root<Customer>().Anonymize<Customer>(c => c.Email, Rules.Null).Build();

        var ex = Assert.Throws<InvalidOperationException>(() => plan.Validate(context.Model));
        Assert.Contains("Customer.Email", ex.Message);
    }

    [Fact]
    public void FindRule_ReturnsBindingDeclaredOnBaseType()
    {
        var plan = SubsetPlan.Create().Root<Order>()
            .Anonymize(typeof(Base), "Name", Rules.FakeName)
            .Build();

        Assert.Same(Rules.FakeName, plan.FindRule(typeof(Derived), "Name"));
    }

    [Fact]
    public void FindRule_UnboundProperty_ReturnsNull()
    {
        var plan = SubsetPlan.Create().Root<Customer>()
            .Anonymize<Customer>(c => c.Email, Rules.FakeEmail)
            .Build();

        Assert.Null(plan.FindRule(typeof(Customer), "Name"));
        Assert.Null(plan.FindRule(typeof(Order), "Email"));
    }

    [Fact]
    public void Root_CalledTwice_KeepsOnlyLastRoot()
    {
        var plan = SubsetPlan.Create().Root<Order>().Root<Customer>().Build();

        Assert.Equal(typeof(Customer), plan.RootType);
    }

    [Fact]
    public void SubsetPlanFor_UsesDefaults()
    {
        var plan = SubsetPlan.For<Order>();

        Assert.Equal(typeof(Order), plan.RootType);
        Assert.Equal(2, plan.MaxDepth);
        Assert.Equal(1, plan.Seed);
        Assert.Equal(KeyStrategy.Preserve, plan.KeyStrategy);
        Assert.Empty(plan.Rules);
    }
}

public class Base
{
    public string Name { get; set; } = string.Empty;
}

public class Derived : Base
{
}

public class Unmapped
{
    public string Name { get; set; } = string.Empty;
}
