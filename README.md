# efcore-seed-snapshot

Capture a realistic, referentially consistent subset of a production database into deterministic
seed files, anonymize PII on the way, and replay it into EF Core test databases.

## Why

Integration tests that rely on hand-written fixtures drift away from reality: real data has nulls
where the fixture author never expected them, long tails of child rows, self-referencing hierarchies
and cycles between tables. Copying a production dump is not an option either - it is huge and full
of personal data.

`efcore-seed-snapshot` takes a small, representative slice instead: "50 orders from last month,
plus everything they need to be valid". It walks your EF Core model to pull in every required parent
and the children you ask for, scrubs PII with deterministic rules, and writes a JSON-lines file that
diffs cleanly in git. Tests then apply that file to SQLite, SQL Server or any other EF provider.

## Features

- `SubsetPlan`: root entity plus any LINQ filter (`q => q.Where(...).Take(50)`)
- `RelationshipWalker`: follows the EF `IModel` foreign key graph in both directions - required
  parents always, children up to a configurable depth
- Anonymization per property through a fluent API: `Fake*`, `Hash`, `Null`, `KeepFormat`, `Constant`
  and custom fakes; deterministic for a given seed, and the same input value maps to the same output
  everywhere, so duplicated data stays consistent
- Owned types (reference navigations), shadow properties and composite keys
- Ordered JSON-lines format with a model schema hash; stable row and property ordering, no timestamps
- Apply in topological order, with key preservation (IDENTITY_INSERT on SQL Server) or key remapping
  for store-generated integer keys
- Self references and table cycles via a two-phase insert-then-update on nullable foreign keys
- `services.AddSeedSnapshot<TContext>(...)` for DI, plus a `seed-snapshot` command-line tool

## Install

```bash
dotnet add package EfCoreSeedSnapshot
dotnet tool install --local EfCoreSeedSnapshot.Tool   # optional CLI
```

Targets .NET 10 and EF Core 10.

## Quick start

Capture:

```csharp
using EfCoreSeedSnapshot;

var since = DateTime.UtcNow.AddMonths(-1);
var plan = SubsetPlan.Create()
    .Root<Order>(q => q.Where(o => o.PlacedAt >= since).OrderBy(o => o.Id).Take(50))
    .MaxDepth(1)                                        // order lines, but not every order of every customer
    .Anonymize<Customer>(c => c.Email, Rules.FakeEmail)
    .Anonymize<Customer>(c => c.Name, Rules.FakeName)
    .Anonymize<Customer>(c => c.Phone, Rules.Null)
    .Anonymize<Address>(a => a.Street, Rules.FakeStreet) // owned type
    .Anonymize<Payment>(p => p.Iban, Rules.KeepFormat)
    .WithSeed(2026)
    .Build();

await using var production = new ShopContext(productionOptions);
var result = await SeedSnapshot.CaptureAsync(production, plan, "tests/seed/orders.jsonl");
Console.WriteLine($"{result.RowCount} rows");
```

Apply in a test:

```csharp
await using var connection = new SqliteConnection("DataSource=:memory:");
await connection.OpenAsync();
await using var context = new ShopContext(new DbContextOptionsBuilder<ShopContext>().UseSqlite(connection).Options);
await context.Database.EnsureCreatedAsync();

await SeedSnapshot.ApplyAsync(context, "tests/seed/orders.jsonl");

// or, into a database that already has rows:
await SeedSnapshot.ApplyAsync(context, "tests/seed/orders.jsonl", new ApplyOptions { KeyStrategy = KeyStrategy.Remap });
```

With dependency injection:

```csharp
services.AddDbContext<ShopContext>(...);
services.AddSeedSnapshot<ShopContext>(o => o
    .Root<Order>(q => q.Take(50))
    .Anonymize<Customer>(c => c.Email, Rules.FakeEmail));

var runner = scope.ServiceProvider.GetRequiredService<SeedSnapshotRunner<ShopContext>>();
await runner.CaptureAsync("orders.jsonl");
```

## Command line

Add a class with a parameterless constructor to your application (or a small companion project):

```csharp
public sealed class ShopSnapshotSource : ISeedSnapshotSource
{
    public DbContext CreateContext(IReadOnlyList<string> args) =>
        new ShopContext(new DbContextOptionsBuilder<ShopContext>().UseSqlServer(args[0]).Options);

    public SubsetPlan CreatePlan() => SubsetPlan.Create().Root<Order>(q => q.Take(50)).Build();
}
```

```bash
dotnet seed-snapshot capture --assembly bin/Release/net10.0/Shop.dll --output seed/orders.jsonl -- "Server=...;"
dotnet seed-snapshot inspect seed/orders.jsonl
dotnet seed-snapshot apply --assembly bin/Release/net10.0/Shop.dll --input seed/orders.jsonl --remap-keys -- "Server=..."
```

Exit codes: 0 success, 1 failure, 2 usage error, 130 cancelled (Ctrl+C). Failures print a single `error:` line naming the exception type; set `SEED_SNAPSHOT_TRACE=1` to also print the stack trace.

## How it works

1. The root query runs on a tracking context.
2. `RelationshipWalker` visits each entity once. For every non-null foreign key the principal is
   loaded (regardless of depth, otherwise the subset would violate constraints). Dependents are loaded
   while the entity is closer than `MaxDepth` to a root.
3. Each entity becomes a row: scalar values, shadow properties and owned references. Rules replace
   values before serialization.
4. `InsertOrderPlanner` sorts entity types topologically. Self references are deferred; other cycles
   are broken on a nullable foreign key. Rows are written in that order and by primary key.
5. Apply inserts type by type. Deferred foreign keys are inserted as `null` and set in a final
   update pass. With `KeyStrategy.Remap`, generated keys are recorded and foreign keys rewritten.

## Snapshot format

```
{"format":"efcore-seed-snapshot","version":1,"schemaHash":"…","root":"Shop.Order","seed":2026,"rows":3,"types":{…}}
{"type":"Shop.Customer","values":{"Email":"lena.vogel042@example.com","FavoriteOrderId":4,"Id":1,…},"owned":{"Address":{…}}}
{"type":"Shop.Order","values":{"CustomerId":1,"Id":4,"PlacedAt":"2026-11-05T12:00:00Z","Total":38.0},"owned":{"ShippingAddress":null}}
```

The schema hash covers entity types, properties, CLR types, nullability, keys and foreign keys.
Applying a snapshot to a different model fails with `SchemaMismatchException` unless
`ApplyOptions.VerifySchemaHash` is turned off.

## Limitations (v0.1)

- Owned collections, many-to-many skip navigations without a CLR join type, keyless entities and
  table-sharing beyond owned types are not captured
- Value conversion between providers is limited to what `System.Text.Json` round-trips for the
  common scalars; `ScalarTypeMatrixTests` verifies SQLite round-trips of `bool`, `byte`, `short`, `long`,
  `float`, `double`, `decimal`, `char`, `string`, `DateTime`, `DateTimeOffset`, `DateOnly`, `TimeOnly`,
  `TimeSpan`, `Guid`, `byte[]`, enums and nullable `int`, `DateTime`, `Guid`, enum, `byte[]` and `string`,
  and `Guid`, `long` and `string` primary keys, while `NaN` and infinities are not captured (skipped test).
- No temporal tables, no incremental or delta snapshots, no raw SQL sources without an EF model
- Key remapping covers single-column integer keys generated on add

## Roadmap

- Owned collections and many-to-many join entities
- Batched `IN (...)` loading in the walker for large subsets
- Multiple roots per plan and per-relationship depth / exclusion rules
- Streaming apply for snapshots that do not fit in memory
- Sequence/identity reseeding after `Preserve` on SQL Server and PostgreSQL
- `seed-snapshot diff` to compare two snapshots by entity and key

## License

MIT - see [LICENSE](LICENSE).
