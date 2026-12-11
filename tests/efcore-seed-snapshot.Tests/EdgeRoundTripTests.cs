using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace EfCoreSeedSnapshot.Tests;

public sealed class EdgeRoundTripTests : IDisposable
{
    private readonly EdgeDatabase _source = new();
    private readonly EdgeDatabase _target = new();

    public EdgeRoundTripTests()
    {
        using var context = _source.CreateContext();
        EdgeData.Seed(context);
    }

    public void Dispose()
    {
        _source.Dispose();
        _target.Dispose();
    }

    private static SubsetPlan Plan<T>(Func<IQueryable<T>, IQueryable<T>>? filter = null) where T : class =>
        SubsetPlan.Create().Root<T>(filter).MaxDepth(10).Build();

    /// <summary>Captures from the source and reads the snapshot back through the file format.</summary>
    private async Task<SeedSnapshotDocument> CaptureSourceAsync(SubsetPlan plan)
    {
        await using var context = _source.CreateContext();
        using var stream = new MemoryStream();
        await SeedSnapshot.CaptureAsync(context, plan, stream);
        stream.Position = 0;
        return await SnapshotReader.ReadAsync(stream);
    }

    private async Task<ApplyResult> ApplyToTargetAsync(SeedSnapshotDocument document, KeyStrategy strategy)
    {
        await using var context = _target.CreateContext();
        return await SeedSnapshot.ApplyAsync(context, document, new ApplyOptions { KeyStrategy = strategy });
    }

    private async Task<SeedSnapshotDocument> CaptureTargetAsync(SubsetPlan plan)
    {
        await using var context = _target.CreateContext();
        return await SeedSnapshot.CaptureDocumentAsync(context, plan);
    }

    private static List<string> RowText(SeedSnapshotDocument document) =>
        document.Rows.Select(row => JsonSerializer.Serialize(row)).ToList();

    /// <summary>Applies the source snapshot with Preserve into an empty target and asserts the target captures the same rows.</summary>
    private async Task<ApplyResult> AssertPreservedRoundTripAsync<T>(Func<IQueryable<T>, IQueryable<T>>? filter = null) where T : class
    {
        var plan = Plan(filter);
        var source = await CaptureSourceAsync(plan);
        var result = await ApplyToTargetAsync(source, KeyStrategy.Preserve);
        var copy = await CaptureTargetAsync(plan);

        Assert.Equal(RowText(source), RowText(copy));
        Assert.Equal(source.Header.RowCount, result.RowCount);
        return result;
    }

    [Fact]
    public async Task Preserve_CompositeKeys_RoundTripsThroughCompositeForeignKey()
    {
        await AssertPreservedRoundTripAsync<EdgeInvoice>(q => q.Where(i => i.TenantId == 1));

        await using var check = _target.CreateContext();
        var invoices = await check.Invoices.OrderBy(i => i.Number).ToListAsync();
        Assert.Equal([(1, 100), (1, 101)], invoices.Select(i => (i.TenantId, i.Number)));
        var lines = await check.InvoiceLines.Include(l => l.Invoice).OrderBy(l => l.Id).ToListAsync();
        Assert.Equal([1, 2], lines.Select(l => l.Id));
        Assert.Equal(["Alpha", "Beta"], lines.Select(l => l.Invoice!.Title));
    }

    [Fact]
    public async Task Preserve_GuidAndStringKeys_RoundTrip()
    {
        await AssertPreservedRoundTripAsync<EdgeSite>(q => q.Where(s => s.Code == "north"));

        await using var check = _target.CreateContext();
        var device = await check.Devices.Include(d => d.Site).SingleAsync();
        Assert.Equal(EdgeData.NorthDeviceId, device.Id);
        Assert.Equal("north", device.Site!.Code);
        var reading = await check.Readings.SingleAsync();
        Assert.Equal(EdgeData.NorthDeviceId, reading.DeviceId);
        Assert.Equal(21.5m, reading.Value);
    }

    [Fact]
    public async Task Preserve_ShadowForeignKey_RoundTripsAndKeepsComments()
    {
        await AssertPreservedRoundTripAsync<EdgeArticle>();

        await using var check = _target.CreateContext();
        var comments = await check.Comments.OrderBy(c => c.Id).ToListAsync();
        Assert.Equal(["first", "second"], comments.Select(c => c.Body));
        Assert.All(comments, c => Assert.Equal(1, check.Entry(c).Property<int?>("ArticleId").CurrentValue));
    }

    [Fact]
    public async Task Preserve_TphDerivedForeignKey_RoundTripsWithDiscriminatedTypes()
    {
        await AssertPreservedRoundTripAsync<EdgeVehicle>();

        await using var check = _target.CreateContext();
        var car = await check.Vehicles.OfType<EdgeCar>().Include(c => c.Garage).SingleAsync(c => c.Id == 1);
        Assert.Equal(1, car.GarageId);
        Assert.Equal("Main", car.Garage!.Name);
        Assert.Null((await check.Vehicles.OfType<EdgeCar>().SingleAsync(c => c.Id == 3)).GarageId);
        Assert.Equal("BK-2", (await check.Vehicles.OfType<EdgeBike>().SingleAsync()).Plate);
    }

    [Fact]
    public async Task Preserve_NullableThreeTableCycle_ClosedByDeferredUpdate()
    {
        var result = await AssertPreservedRoundTripAsync<EdgeCycleA>();

        Assert.Equal(1, result.DeferredUpdates);
        await using var check = _target.CreateContext();
        var a = await check.CycleAs.SingleAsync();
        var b = await check.CycleBs.SingleAsync();
        var c = await check.CycleCs.SingleAsync();
        Assert.Equal(b.Id, a.BId);
        Assert.Equal(c.Id, b.CId);
        Assert.Equal(a.Id, c.AId);
    }

    [Fact]
    public async Task Remap_NonIntegerKeysAreLeftUntouched()
    {
        await using (var existing = _target.CreateContext())
        {
            EdgeData.SeedUnrelated(existing);
        }

        var plan = Plan<EdgeSite>(q => q.Where(s => s.Code == "north"));
        var source = await CaptureSourceAsync(plan);
        await ApplyToTargetAsync(source, KeyStrategy.Remap);

        var copy = await CaptureTargetAsync(Plan<EdgeSite>(q => q.Where(s => s.Code == "north")));
        var sourceKeyed = source.Rows.Where(r => r.EntityType is nameof(EdgeSite) or nameof(EdgeDevice)).Select(r => JsonSerializer.Serialize(r));
        var copyKeyed = copy.Rows.Where(r => r.EntityType is nameof(EdgeSite) or nameof(EdgeDevice)).Select(r => JsonSerializer.Serialize(r));
        Assert.Equal(sourceKeyed, copyKeyed);

        await using var check = _target.CreateContext();
        Assert.Equal(2, await check.Devices.CountAsync());
        var northReading = await check.Readings.SingleAsync(r => r.DeviceId == EdgeData.NorthDeviceId);
        Assert.NotEqual(1, northReading.Id);
        Assert.Equal(21.5m, northReading.Value);
        Assert.Equal(EdgeData.WestDeviceId, (await check.Readings.SingleAsync(r => r.Value == 7m)).DeviceId);
    }

    [Fact]
    public async Task Remap_CompositeKeysAreKeptAndDependentIntegerKeysRemapped()
    {
        await using (var existing = _target.CreateContext())
        {
            EdgeData.SeedUnrelated(existing);
        }

        var source = await CaptureSourceAsync(Plan<EdgeInvoice>(q => q.Where(i => i.TenantId == 1)));
        await ApplyToTargetAsync(source, KeyStrategy.Remap);

        await using var check = _target.CreateContext();
        var invoices = await check.Invoices.OrderBy(i => i.TenantId).ThenBy(i => i.Number).ToListAsync();
        Assert.Equal([(1, 100), (1, 101), (9, 999)], invoices.Select(i => (i.TenantId, i.Number)));
        Assert.Equal(["Alpha", "Beta", "Unrelated"], invoices.Select(i => i.Title));

        var copies = await check.InvoiceLines.Include(l => l.Invoice).Where(l => l.TenantId == 1).OrderBy(l => l.Id).ToListAsync();
        Assert.Equal(2, copies.Count);
        Assert.All(copies, l => Assert.True(l.Id > 1));
        Assert.Equal([(1, 100, 2), (1, 101, 1)], copies.Select(l => (l.TenantId, l.InvoiceNumber, l.Quantity)));
        Assert.Equal(["Alpha", "Beta"], copies.Select(l => l.Invoice!.Title));
    }

    [Fact]
    public async Task Remap_ShadowForeignKeyFollowsRemappedParent()
    {
        await using (var existing = _target.CreateContext())
        {
            EdgeData.Seed(existing);
        }

        var source = await CaptureSourceAsync(Plan<EdgeArticle>());
        await ApplyToTargetAsync(source, KeyStrategy.Remap);

        await using var check = _target.CreateContext();
        var articles = await check.Articles.OrderBy(a => a.Id).ToListAsync();
        Assert.Equal(2, articles.Count);
        var copy = articles[1];
        Assert.True(copy.Id > 1);
        Assert.Equal("Hello", copy.Title);
        var copies = await check.Comments.Where(c => c.Id > 2).OrderBy(c => c.Id).ToListAsync();
        Assert.Equal(["first", "second"], copies.Select(c => c.Body));
        Assert.All(copies, c => Assert.Equal(copy.Id, check.Entry(c).Property<int?>("ArticleId").CurrentValue));
    }

    [Fact]
    public async Task Remap_TphDerivedForeignKeyFollowsRemappedGarage()
    {
        await using (var existing = _target.CreateContext())
        {
            EdgeData.Seed(existing);
        }

        var source = await CaptureSourceAsync(Plan<EdgeVehicle>(q => q.Where(v => v.Id == 1)));
        await ApplyToTargetAsync(source, KeyStrategy.Remap);

        await using var check = _target.CreateContext();
        var copy = await check.Vehicles.OfType<EdgeCar>().Include(c => c.Garage)
            .SingleAsync(c => c.Id > 3);
        Assert.Equal("AB-1", copy.Plate);
        Assert.Equal(copy.Garage!.Id, copy.GarageId);
        Assert.True(copy.GarageId > 1);
        Assert.Equal("Main", copy.Garage.Name);
        Assert.Equal(1, (await check.Vehicles.OfType<EdgeCar>().SingleAsync(c => c.Id == 1)).GarageId);
    }

    [Fact]
    public async Task Remap_NullableThreeTableCycle_DeferredUpdatesCloseTheCopiedCycle()
    {
        await using (var existing = _target.CreateContext())
        {
            EdgeData.Seed(existing);
        }

        var source = await CaptureSourceAsync(Plan<EdgeCycleA>());
        var result = await ApplyToTargetAsync(source, KeyStrategy.Remap);

        Assert.Equal(1, result.DeferredUpdates);
        await using var check = _target.CreateContext();
        var a = await check.CycleAs.SingleAsync(x => x.Id > 1);
        var b = await check.CycleBs.SingleAsync(x => x.Id > 1);
        var c = await check.CycleCs.SingleAsync(x => x.Id > 1);
        Assert.Equal(b.Id, a.BId);
        Assert.Equal(c.Id, b.CId);
        Assert.Equal(a.Id, c.AId);

        var original = await check.CycleAs.SingleAsync(x => x.Id == 1);
        Assert.Equal(1, original.BId);
    }
}
