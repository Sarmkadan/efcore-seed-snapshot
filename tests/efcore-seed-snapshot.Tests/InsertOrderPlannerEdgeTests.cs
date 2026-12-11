using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace EfCoreSeedSnapshot.Tests;

public class InsertOrderPlannerEdgeTests
{
    private static DbContextOptions<T> Options<T>() where T : DbContext =>
        new DbContextOptionsBuilder<T>().UseSqlite("DataSource=:memory:").Options;

    private static IModel ModelOf<T>() where T : DbContext
    {
        // Reading Model needs no open connection; the in-memory SQLite string is only a provider setting.
        using var context = (T)Activator.CreateInstance(typeof(T), Options<T>())!;
        return context.Model;
    }

    private static InsertOrderPlan PlanOf<T>() where T : DbContext =>
        InsertOrderPlanner.Build(ModelOf<T>());

    private static IEntityType EntityOf(IModel model, Type type) => model.FindEntityType(type)!;

    [Fact]
    public void Build_NullModel_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => InsertOrderPlanner.Build(null!));
    }

    [Fact]
    public void Build_RequiredTwoTypeCycle_ThrowsNamingBothTypes()
    {
        var model = ModelOf<RequiredCycleContext>();

        var ex = Assert.Throws<InvalidOperationException>(() => InsertOrderPlanner.Build(model));

        Assert.Contains("cannot be broken", ex.Message);
        Assert.Contains(EntityOf(model, typeof(CycleA)).DisplayName(), ex.Message);
        Assert.Contains(EntityOf(model, typeof(CycleB)).DisplayName(), ex.Message);
    }

    [Fact]
    public void Build_RequiredSelfReference_Throws()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => PlanOf<RequiredSelfReferenceContext>());

        Assert.Contains("must be optional", ex.Message);
    }

    [Fact]
    public void Build_ThreeTypeCycleWithOneNullableForeignKey_DefersThatKey()
    {
        var model = ModelOf<ThreeTypeCycleContext>();

        var plan = InsertOrderPlanner.Build(model);

        var deferred = Assert.Single(plan.DeferredForeignKeys);
        Assert.Same(EntityOf(model, typeof(TriangleC)), deferred.DeclaringEntityType);
        Assert.Equal("AId", deferred.Properties[0].Name);

        // C has no principals once C -> A is deferred, so C comes first, then B, then A.
        Assert.Equal([typeof(TriangleC), typeof(TriangleB), typeof(TriangleA)], plan.Order.Select(t => t.ClrType));
        Assert.True(plan.IndexOf(EntityOf(model, typeof(TriangleC))) < plan.IndexOf(EntityOf(model, typeof(TriangleB))));
        Assert.True(plan.IndexOf(EntityOf(model, typeof(TriangleB))) < plan.IndexOf(EntityOf(model, typeof(TriangleA))));
    }

    [Fact]
    public void Build_CycleWithTwoNullableForeignKeys_ChoiceIsDeterministic()
    {
        var first = PlanOf<PairCycleContext>();
        var second = PlanOf<PairCycleContext>();

        var deferred = Assert.Single(first.DeferredForeignKeys);
        Assert.Equal("PairX", deferred.DeclaringEntityType.ClrType.Name);
        Assert.Equal("YId", deferred.Properties[0].Name);

        var secondDeferred = Assert.Single(second.DeferredForeignKeys);
        Assert.Equal(deferred.DeclaringEntityType.Name, secondDeferred.DeclaringEntityType.Name);
        Assert.Equal(deferred.Properties[0].Name, secondDeferred.Properties[0].Name);
        Assert.Equal(first.Order.Select(t => t.Name), second.Order.Select(t => t.Name));
    }

    [Fact]
    public void Build_NullableForeignKeyThatIsPartOfPrimaryKey_IsNotDeferrable()
    {
        // X.YId is a nullable primary key column, so the Deferrable check rejects it and the required Y.XId
        // closes an unbreakable cycle. Mirrors the planner's Deferrable condition, not only the cycle message.
        var ex = Assert.Throws<InvalidOperationException>(() => PlanOf<KeyPartCycleContext>());

        Assert.Contains("cannot be broken", ex.Message);
    }

    [Fact]
    public void Build_ForeignKeyInsideOwnedType_OrdersPrincipalBeforeOwner()
    {
        var model = ModelOf<OwnedForeignKeyContext>();

        var plan = InsertOrderPlanner.Build(model);

        Assert.DoesNotContain(plan.Order, t => t.ClrType == typeof(Destination));
        Assert.Equal(2, plan.Order.Count);
        Assert.True(plan.IndexOf(EntityOf(model, typeof(Country))) < plan.IndexOf(EntityOf(model, typeof(Parcel))));
        Assert.Empty(plan.DeferredForeignKeys);
    }

    [Fact]
    public void Build_IndependentTypes_AreOrderedByName()
    {
        var plan = PlanOf<IndependentContext>();

        Assert.Equal(["Alpha", "Mid", "Zeta"], plan.Order.Select(t => t.ClrType.Name));
        Assert.Empty(plan.DeferredForeignKeys);
    }

    [Fact]
    public void IndexOf_OwnedType_ThrowsArgumentException()
    {
        var shop = ModelOf<ShopContext>();
        var plan = InsertOrderPlanner.Build(shop);
        var owned = shop.GetEntityTypes().First(e => e.ClrType == typeof(Address));

        Assert.Throws<ArgumentException>(() => plan.IndexOf(owned));
    }

    [Fact]
    public void IndexOf_EntityTypeFromAnotherModel_ThrowsArgumentException()
    {
        var plan = PlanOf<IndependentContext>();
        var foreign = ModelOf<TagContext>().FindEntityType(typeof(Tag))!;

        Assert.Throws<ArgumentException>(() => plan.IndexOf(foreign));
    }

    public class CycleA
    {
        public int Id { get; set; }

        public int BId { get; set; }
    }

    public class CycleB
    {
        public int Id { get; set; }

        public int AId { get; set; }
    }

    public class RequiredCycleContext(DbContextOptions<RequiredCycleContext> options) : DbContext(options)
    {
        public DbSet<CycleA> As => Set<CycleA>();

        public DbSet<CycleB> Bs => Set<CycleB>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<CycleA>().HasOne<CycleB>().WithMany().HasForeignKey(a => a.BId).IsRequired().OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<CycleB>().HasOne<CycleA>().WithMany().HasForeignKey(b => b.AId).IsRequired().OnDelete(DeleteBehavior.Restrict);
        }
    }

    public class Node
    {
        public int Id { get; set; }

        public int ParentId { get; set; }
    }

    public class RequiredSelfReferenceContext(DbContextOptions<RequiredSelfReferenceContext> options) : DbContext(options)
    {
        public DbSet<Node> Nodes => Set<Node>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Node>().HasOne<Node>().WithMany().HasForeignKey(n => n.ParentId).IsRequired().OnDelete(DeleteBehavior.Restrict);
        }
    }

    public class TriangleA
    {
        public int Id { get; set; }

        public int BId { get; set; }
    }

    public class TriangleB
    {
        public int Id { get; set; }

        public int CId { get; set; }
    }

    public class TriangleC
    {
        public int Id { get; set; }

        public int? AId { get; set; }
    }

    public class ThreeTypeCycleContext(DbContextOptions<ThreeTypeCycleContext> options) : DbContext(options)
    {
        public DbSet<TriangleA> As => Set<TriangleA>();

        public DbSet<TriangleB> Bs => Set<TriangleB>();

        public DbSet<TriangleC> Cs => Set<TriangleC>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<TriangleA>().HasOne<TriangleB>().WithMany().HasForeignKey(a => a.BId).IsRequired().OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<TriangleB>().HasOne<TriangleC>().WithMany().HasForeignKey(b => b.CId).IsRequired().OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<TriangleC>().HasOne<TriangleA>().WithMany().HasForeignKey(c => c.AId).IsRequired(false).OnDelete(DeleteBehavior.Restrict);
        }
    }

    public class PairX
    {
        public int Id { get; set; }

        public int? YId { get; set; }
    }

    public class PairY
    {
        public int Id { get; set; }

        public int? XId { get; set; }
    }

    public class PairCycleContext(DbContextOptions<PairCycleContext> options) : DbContext(options)
    {
        public DbSet<PairY> Ys => Set<PairY>();

        public DbSet<PairX> Xs => Set<PairX>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<PairX>().HasOne<PairY>().WithMany().HasForeignKey(x => x.YId).IsRequired(false).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<PairY>().HasOne<PairX>().WithMany().HasForeignKey(y => y.XId).IsRequired(false).OnDelete(DeleteBehavior.Restrict);
        }
    }

    public class KeyPartX
    {
        public int Id { get; set; }

        public int? YId { get; set; }
    }

    public class KeyPartY
    {
        public int Id { get; set; }

        public int XId { get; set; }
    }

    public class KeyPartCycleContext(DbContextOptions<KeyPartCycleContext> options) : DbContext(options)
    {
        public DbSet<KeyPartX> Xs => Set<KeyPartX>();

        public DbSet<KeyPartY> Ys => Set<KeyPartY>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            // Y.XId must target a compatible principal, so X also gets an alternate key on Id.
            modelBuilder.Entity<KeyPartX>().HasKey(x => new { x.Id, x.YId });
            modelBuilder.Entity<KeyPartX>().HasAlternateKey(x => x.Id);
            modelBuilder.Entity<KeyPartX>().HasOne<KeyPartY>().WithMany().HasForeignKey(x => x.YId).IsRequired(false).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<KeyPartY>().HasOne<KeyPartX>().WithMany().HasForeignKey(y => y.XId).HasPrincipalKey(x => x.Id).IsRequired().OnDelete(DeleteBehavior.Restrict);
        }
    }

    public class Country
    {
        public int Id { get; set; }
    }

    public class Destination
    {
        public int CountryId { get; set; }
    }

    public class Parcel
    {
        public int Id { get; set; }

        public Destination Destination { get; set; } = new();
    }

    public class OwnedForeignKeyContext(DbContextOptions<OwnedForeignKeyContext> options) : DbContext(options)
    {
        public DbSet<Parcel> Parcels => Set<Parcel>();

        public DbSet<Country> Countries => Set<Country>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Parcel>().OwnsOne(p => p.Destination, d => d.HasOne<Country>().WithMany().HasForeignKey(x => x.CountryId).OnDelete(DeleteBehavior.Restrict));
        }
    }

    public class Zeta
    {
        public int Id { get; set; }
    }

    public class Alpha
    {
        public int Id { get; set; }
    }

    public class Mid
    {
        public int Id { get; set; }
    }

    /// <summary>Unrelated entities, declared in reverse name order.</summary>
    public class IndependentContext(DbContextOptions<IndependentContext> options) : DbContext(options)
    {
        public DbSet<Zeta> Zetas => Set<Zeta>();

        public DbSet<Alpha> Alphas => Set<Alpha>();

        public DbSet<Mid> Mids => Set<Mid>();
    }
}
