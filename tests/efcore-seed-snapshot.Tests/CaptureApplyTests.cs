using Microsoft.EntityFrameworkCore;

namespace EfCoreSeedSnapshot.Tests;

public sealed class CaptureApplyTests : IDisposable
{
    private readonly SqliteDatabase _source = new();
    private readonly SqliteDatabase _target = new();
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "efcore-seed-snapshot-tests", Guid.NewGuid().ToString("N"));

    public CaptureApplyTests()
    {
        using var context = _source.CreateContext();
        ShopData.Seed(context);
    }

    public void Dispose()
    {
        _source.Dispose();
        _target.Dispose();
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private string PathFor(string name) => Path.Combine(_directory, name);

    private async Task<string> CaptureAsync(SubsetPlan plan, string name = "snapshot.jsonl")
    {
        var path = PathFor(name);
        await using var context = _source.CreateContext();
        await SeedSnapshot.CaptureAsync(context, plan, path);
        return path;
    }

    [Fact]
    public async Task CaptureThenApply_Preserve_RecreatesSubsetWithSameKeys()
    {
        var path = await CaptureAsync(SubsetPlan.Create().Root<Order>(q => q.Where(o => o.Id <= 2)).MaxDepth(1).Build());

        await using (var target = _target.CreateContext())
        {
            var result = await SeedSnapshot.ApplyAsync(target, path);
            // Order 4 is pulled in as the favourite order of customer 1 (a required parent via the cycle).
            Assert.Equal(3, result.RowsPerType[typeof(Order).FullName!]);
        }

        await using var check = _target.CreateContext();
        var orders = await check.Orders.Include(o => o.Lines).Include(o => o.Customer).OrderBy(o => o.Id).ToListAsync();
        Assert.Equal([1, 2, 4], orders.Select(o => o.Id));
        Assert.Equal(19m, orders[1].Total);
        Assert.Equal(ShopData.BaseDate.AddDays(2), orders[1].PlacedAt);
        Assert.Equal("Jan Becker", orders[1].Customer.Name);
        Assert.Equal([21, 22], orders[1].Lines.Select(l => l.Id).Order());
    }

    [Fact]
    public async Task Apply_RestoresSelfReferencingHierarchy()
    {
        var path = await CaptureAsync(SubsetPlan.Create().Root<Product>(q => q.Where(p => p.Id == 1)).MaxDepth(0).Build());

        await using (var target = _target.CreateContext())
        {
            var result = await SeedSnapshot.ApplyAsync(target, path);
            Assert.True(result.DeferredUpdates >= 1);
        }

        await using var check = _target.CreateContext();
        var pizza = await check.Categories.Include(c => c.Parent).SingleAsync(c => c.Id == 2);
        Assert.Equal("Food", pizza.Parent!.Name);
        Assert.Null((await check.Categories.SingleAsync(c => c.Id == 1)).ParentId);
    }

    [Fact]
    public async Task Apply_ClosesCustomerOrderCycleInSecondPhase()
    {
        var path = await CaptureAsync(SubsetPlan.Create().Root<Customer>(q => q.Where(c => c.Id == 1)).MaxDepth(1).Build());

        await using (var target = _target.CreateContext())
        {
            await SeedSnapshot.ApplyAsync(target, path);
        }

        await using var check = _target.CreateContext();
        var customer = await check.Customers.Include(c => c.FavoriteOrder).SingleAsync(c => c.Id == 1);
        Assert.Equal(4, customer.FavoriteOrderId);
        Assert.Equal(1, customer.FavoriteOrder!.CustomerId);
        Assert.Equal(2, await check.Orders.CountAsync());
    }

    [Fact]
    public async Task Apply_RestoresOwnedTypesIncludingAbsentOptionalOwned()
    {
        var path = await CaptureAsync(SubsetPlan.Create().Root<Order>(q => q.Where(o => o.Id == 1 || o.Id == 2)).MaxDepth(0).Build());

        await using (var target = _target.CreateContext())
        {
            await SeedSnapshot.ApplyAsync(target, path);
        }

        await using var check = _target.CreateContext();
        var orders = await check.Orders.Include(o => o.Customer).OrderBy(o => o.Id).ToListAsync();
        Assert.Null(orders[0].ShippingAddress);
        Assert.Equal("Depot 2", orders[1].ShippingAddress!.Street);
        Assert.Equal("22762", orders[1].ShippingAddress!.Zip);
        Assert.Equal("Via Roma 1", orders[0].Customer.Address.Street);
    }

    [Fact]
    public async Task Apply_Remap_InsertsAlongsideExistingRowsAndRewritesForeignKeys()
    {
        await using (var existing = _target.CreateContext())
        {
            ShopData.Seed(existing);
        }

        var path = await CaptureAsync(SubsetPlan.Create().Root<Order>(q => q.Where(o => o.Id == 4)).MaxDepth(1).Build());

        await using (var target = _target.CreateContext())
        {
            await SeedSnapshot.ApplyAsync(target, path, new ApplyOptions { KeyStrategy = KeyStrategy.Remap });
        }

        await using var check = _target.CreateContext();
        Assert.Equal(7, await check.Orders.CountAsync());
        var copy = await check.Orders.Include(o => o.Lines).ThenInclude(l => l.Product).ThenInclude(p => p.Category)
            .Include(o => o.Customer).ThenInclude(c => c.FavoriteOrder)
            .SingleAsync(o => o.Id > 6);
        Assert.Equal(38m, copy.Total);
        Assert.True(copy.CustomerId > 3);
        Assert.Equal("Maria Rossi", copy.Customer.Name);
        Assert.Equal(copy.Id, copy.Customer.FavoriteOrderId);
        Assert.All(copy.Lines, l => Assert.True(l.Id > 62));
        Assert.Contains(copy.Lines, l => l.Product.Name == "Diavola" && l.Product.Id > 3 && l.Product.Category.Id > 3);
    }

    [Fact]
    public async Task Capture_AnonymizesConsistentlyAndLeavesOtherColumnsIntact()
    {
        var plan = SubsetPlan.Create()
            .Root<Customer>()
            .MaxDepth(0)
            .Anonymize<Customer>(c => c.Email, Rules.FakeEmail)
            .Anonymize<Customer>(c => c.Phone, Rules.Null)
            .Anonymize<Address>(a => a.Street, Rules.FakeStreet)
            .Anonymize<Address>(a => a.Zip, Rules.KeepFormat)
            .Build();
        var path = await CaptureAsync(plan);
        var text = await File.ReadAllTextAsync(path);

        Assert.DoesNotContain("maria@rossi.it", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Via Roma", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Depot", text, StringComparison.Ordinal);

        await using (var target = _target.CreateContext())
        {
            await SeedSnapshot.ApplyAsync(target, path);
        }

        await using var check = _target.CreateContext();
        var customers = await check.Customers.OrderBy(c => c.Id).ToListAsync();
        Assert.Equal(3, customers.Count);
        Assert.All(customers, c => Assert.EndsWith("@example.com", c.Email, StringComparison.Ordinal));
        Assert.All(customers, c => Assert.Null(c.Phone));
        Assert.All(customers, c => Assert.Equal(5, c.Address.Zip.Length));
        Assert.Equal("Maria Rossi", customers[0].Name);
        Assert.Equal("Hamburg", customers[0].Address.City);
    }

    [Fact]
    public async Task Capture_IsDeterministicAcrossRunsAndQueryOrder()
    {
        var plan = SubsetPlan.Create().Root<Order>(q => q.OrderBy(o => o.Id)).Anonymize<Customer>(c => c.Email, Rules.FakeEmail).Build();
        var reversed = SubsetPlan.Create().Root<Order>(q => q.OrderByDescending(o => o.Id)).Anonymize<Customer>(c => c.Email, Rules.FakeEmail).Build();

        var a = await File.ReadAllBytesAsync(await CaptureAsync(plan, "a.jsonl"));
        var b = await File.ReadAllBytesAsync(await CaptureAsync(reversed, "b.jsonl"));

        Assert.Equal(a, b);
    }

    [Fact]
    public async Task Capture_WritesParentsBeforeChildren()
    {
        var document = await CaptureDocumentAsync(SubsetPlan.Create().Root<Order>().MaxDepth(1).Build());
        var types = document.Rows.Select(r => r.EntityType).ToList();

        Assert.True(types.LastIndexOf(typeof(Category).FullName!) < types.IndexOf(typeof(Product).FullName!));
        Assert.True(types.LastIndexOf(typeof(Order).FullName!) < types.IndexOf(typeof(OrderLine).FullName!));
        Assert.Equal(document.Header.RowCount, document.Rows.Count);
    }

    [Fact]
    public async Task Apply_SnapshotFromDifferentModel_ThrowsSchemaMismatch()
    {
        var document = await CaptureDocumentAsync(SubsetPlan.For<Category>());
        var tampered = document with { Header = document.Header with { SchemaHash = "0000" } };
        await using var target = _target.CreateContext();

        await Assert.ThrowsAsync<SchemaMismatchException>(() => SeedSnapshot.ApplyAsync(target, tampered));
        Assert.Equal(0, await target.Categories.CountAsync());
    }

    [Fact]
    public async Task Apply_Preserve_ThenInsert_NewRowGetsKeyAboveSnapshotMaximum()
    {
        var document = await CaptureDocumentAsync(SubsetPlan.For<Category>());
        var snapshotMax = document.Rows
            .Where(r => r.EntityType == typeof(Category).FullName)
            .Max(r => r.Values["Id"].GetInt32());

        await using (var target = _target.CreateContext())
        {
            await SeedSnapshot.ApplyAsync(target, document);
            target.Categories.Add(new Category { Name = "Desserts" });
            await target.SaveChangesAsync();
        }

        await using var check = _target.CreateContext();
        var added = await check.Categories.SingleAsync(c => c.Name == "Desserts");
        Assert.True(added.Id > snapshotMax);
    }

    [Fact]
    public async Task Apply_Preserve_IntoPopulatedDatabase_FailsOnKeyConflict()
    {
        // Category 3 is not in the target, so it is inserted before the Product 3 key conflict is hit.
        await using (var existing = _target.CreateContext())
        {
            existing.Categories.Add(new Category { Id = 99, Name = "Other" });
            existing.Products.Add(new Product { Id = 3, Name = "Foo", Sku = "XX-0001", CategoryId = 99 });
            await existing.SaveChangesAsync();
        }

        var document = await CaptureDocumentAsync(SubsetPlan.Create().Root<Product>(q => q.Where(p => p.Id == 3)).MaxDepth(0).Build());
        await using (var target = _target.CreateContext())
        {
            await Assert.ThrowsAsync<SnapshotApplyException>(() => SeedSnapshot.ApplyAsync(target, document));
        }

        await using var check = _target.CreateContext();
        Assert.Equal([99], await check.Categories.Select(c => c.Id).ToListAsync());
        Assert.Equal("Foo", (await check.Products.SingleAsync(p => p.Id == 3)).Name);
    }

    [Fact]
    public async Task Apply_RolledBackCallerTransaction_LeavesNoRows()
    {
        var document = await CaptureDocumentAsync(SubsetPlan.For<Category>());

        await using (var target = _target.CreateContext())
        await using (var transaction = await target.Database.BeginTransactionAsync())
        {
            var result = await SeedSnapshot.ApplyAsync(target, document);
            Assert.Equal(document.Header.RowCount, result.RowCount);
            await transaction.RollbackAsync();
        }

        await using var check = _target.CreateContext();
        Assert.Equal(0, await check.Categories.CountAsync());
    }

    [Fact]
    public async Task Apply_WithPendingAddedEntity_ThrowsAndKeepsEntityTracked()
    {
        var path = await CaptureAsync(SubsetPlan.For<Category>());

        await using var target = _target.CreateContext();
        var category = new Category { Name = "Desserts" };
        target.Categories.Add(category);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => SeedSnapshot.ApplyAsync(target, path));
        Assert.Contains("unsaved", ex.Message, StringComparison.Ordinal);
        Assert.Equal(EntityState.Added, target.Entry(category).State);
        Assert.Equal(0, await _target.CreateContext().Categories.CountAsync());
    }

    [Fact]
    public async Task Apply_WithOnlyUnchangedTrackedEntities_Succeeds()
    {
        using (var existing = _target.CreateContext())
        {
            ShopData.Seed(existing);
        }

        var path = await CaptureAsync(SubsetPlan.For<Category>());

        await using var target = _target.CreateContext();
        var customers = await target.Customers.ToListAsync();
        Assert.NotEmpty(customers);

        await SeedSnapshot.ApplyAsync(target, path, new ApplyOptions { KeyStrategy = KeyStrategy.Remap });

        Assert.Empty(target.ChangeTracker.Entries());
    }

    [Fact]
    public async Task Apply_AfterSaveChanges_Succeeds()
    {
        var path = await CaptureAsync(SubsetPlan.For<Category>());

        await using var target = _target.CreateContext();
        target.Categories.Add(new Category { Name = "Desserts" });
        await target.SaveChangesAsync();

        var result = await SeedSnapshot.ApplyAsync(target, path, new ApplyOptions { KeyStrategy = KeyStrategy.Remap });

        Assert.Equal(result.RowsPerType[typeof(Category).FullName!] + 1, await target.Categories.CountAsync());
    }

    [Fact]
    public async Task Apply_HeaderCountMismatch_ThrowsBeforeInserting()
    {
        var document = await CaptureDocumentAsync(SubsetPlan.For<Category>());
        var tampered = document with { Header = document.Header with { RowCount = 99 } };

        await using var target = _target.CreateContext();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => SeedSnapshot.ApplyAsync(target, tampered));

        Assert.Equal($"Snapshot header declares 99 rows but the document contains {document.Rows.Count}.", ex.Message);
        Assert.Equal(0, await target.Categories.CountAsync());
    }

    [Fact]
    public async Task Apply_HeaderTypesMismatch_NamesTheType()
    {
        var document = await CaptureDocumentAsync(SubsetPlan.For<Category>());
        var name = typeof(Category).FullName!;
        var actual = document.Rows.Count(r => r.EntityType == name);
        var tampered = document with { Header = document.Header with { Types = new Dictionary<string, int> { [name] = actual + 1 } } };

        await using var target = _target.CreateContext();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => SeedSnapshot.ApplyAsync(target, tampered));

        Assert.Equal($"Snapshot header declares {actual + 1} rows of {name} but {actual} were found.", ex.Message);
        Assert.Equal(0, await target.Categories.CountAsync());
    }

    [Fact]
    public async Task Apply_UnknownRootType_Throws()
    {
        var document = await CaptureDocumentAsync(SubsetPlan.For<Category>());
        var tampered = document with { Header = document.Header with { RootType = "Shop.Nope" } };

        await using var target = _target.CreateContext();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => SeedSnapshot.ApplyAsync(target, tampered));

        Assert.Equal("Snapshot root type Shop.Nope does not exist in the target model.", ex.Message);
        Assert.Equal(0, await target.Categories.CountAsync());
    }

    [Fact]
    public async Task Apply_EmptyDocument_Succeeds()
    {
        var document = await CaptureDocumentAsync(SubsetPlan.For<Category>());
        var empty = document with
        {
            Header = document.Header with { RowCount = 0, Types = new Dictionary<string, int>() },
            Rows = [],
        };

        await using var target = _target.CreateContext();
        var result = await SeedSnapshot.ApplyAsync(target, empty);

        Assert.Equal(0, result.RowCount);
        Assert.Equal(0, await target.Categories.CountAsync());
    }

    [Fact]
    public async Task Apply_VerifyHeaderDisabled_SkipsChecks()
    {
        var document = await CaptureDocumentAsync(SubsetPlan.For<Category>());
        var tampered = document with { Header = document.Header with { RowCount = 99, RootType = "Shop.Nope" } };

        await using var target = _target.CreateContext();
        var result = await SeedSnapshot.ApplyAsync(target, tampered, new ApplyOptions { VerifyHeader = false });

        Assert.Equal(document.Rows.Count, result.RowCount);
        Assert.Equal(document.Rows.Count(r => r.EntityType == typeof(Category).FullName), await target.Categories.CountAsync());
    }

    [Fact]
    public async Task Apply_FreshlyCapturedDocument_PassesVerification()
    {
        var document = await CaptureDocumentAsync(SubsetPlan.Create().Root<Order>(q => q.Where(o => o.Id <= 2)).MaxDepth(1).Build());

        await using var target = _target.CreateContext();
        var result = await SeedSnapshot.ApplyAsync(target, document);

        Assert.Equal(document.Rows.Count, result.RowCount);
    }

    private async Task<SeedSnapshotDocument> CaptureDocumentAsync(SubsetPlan plan)
    {
        await using var context = _source.CreateContext();
        return await SeedSnapshot.CaptureDocumentAsync(context, plan);
    }
}
