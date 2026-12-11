using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;

namespace EfCoreSeedSnapshot;

/// <summary>
/// Turns walked entries into anonymized, deterministically ordered snapshot rows.
/// </summary>
internal static class SnapshotCapture
{
    public static async Task<SeedSnapshotDocument> CaptureAsync(DbContext context, SubsetPlan plan, CancellationToken cancellationToken)
    {
        var model = context.Model;
        plan.Validate(model);
        var insertPlan = InsertOrderPlanner.Build(model);
        // Shadow properties are only populated on tracked entities, so force tracking for the capture.
        var previousTracking = context.ChangeTracker.QueryTrackingBehavior;
        context.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.TrackAll;
        try
        {
            var roots = await plan.LoadRootsAsync(context, cancellationToken).ConfigureAwait(false);
            if (roots.Any(root => context.Entry(root).State == EntityState.Detached))
            {
                throw new InvalidOperationException(
                    $"Root query for {plan.RootType.Name} returned untracked entities; remove AsNoTracking() from the root filter - capture needs tracked entities to read shadow properties.");
            }

            var walker = new RelationshipWalker(context, plan.MaxDepth);
            var entries = await walker.WalkAsync(roots, cancellationToken).ConfigureAwait(false);

            var rows = entries
                .Select(entry => (Entry: entry, Row: BuildRow(entry, plan)))
                .OrderBy(x => insertPlan.IndexOf(x.Entry.Metadata))
                .ThenBy(x => x.Row, new RowKeyComparer(model))
                .Select(x => x.Row)
                .ToList();

            var types = new SortedDictionary<string, int>(StringComparer.Ordinal);
            foreach (var row in rows)
            {
                types[row.EntityType] = types.GetValueOrDefault(row.EntityType) + 1;
            }

            var header = new SnapshotHeader(
                SnapshotHeader.CurrentVersion,
                SchemaHash.Compute(model),
                model.FindEntityType(plan.RootType)!.Name,
                plan.Seed,
                rows.Count,
                types);
            return new SeedSnapshotDocument(header, rows);
        }
        finally
        {
            context.ChangeTracker.QueryTrackingBehavior = previousTracking;
        }
    }

    private static SnapshotRow BuildRow(EntityEntry entry, SubsetPlan plan)
    {
        var entityType = entry.Metadata;
        var row = new SnapshotRow(entityType.Name);
        foreach (var property in entityType.GetProperties())
        {
            if (ModelGraph.IsOwnershipProperty(entityType, property) || ModelGraph.IsStoreComputed(property))
            {
                continue;
            }

            var value = entry.Property(property.Name).CurrentValue;
            var rule = plan.FindRule(entityType.ClrType, property.Name);
            if (rule is not null)
            {
                value = rule.Apply(value, new AnonymizationContext(plan.Seed, entityType.DisplayName(), property.Name));
                EnsureRuleOutputFits(rule, entityType, property, value);
            }

            row.Values[property.Name] = JsonSerializer.SerializeToElement(value, property.ClrType);
        }

        foreach (var navigation in ModelGraph.OwnedReferences(entityType))
        {
            var target = entry.Reference(navigation.Name).TargetEntry;
            row.Owned[navigation.Name] = target is null ? null : BuildRow(target, plan);
        }

        return row;
    }

    /// <summary>
    /// Rejects a rule result that the column cannot store, so the error surfaces at capture time
    /// instead of as a database error when the snapshot is applied. Messages never include the value itself.
    /// </summary>
    private static void EnsureRuleOutputFits(IAnonymizationRule rule, IEntityType entityType, IProperty property, object? value)
    {
        var location = $"{entityType.DisplayName()}.{property.Name}";
        if (value is null)
        {
            if (!property.IsNullable)
            {
                throw new InvalidOperationException($"Anonymization rule '{rule.Name}' produced null for {location} (property is required).");
            }

            return;
        }

        var expectedType = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
        if (!expectedType.IsInstanceOfType(value))
        {
            throw new InvalidOperationException(
                $"Anonymization rule '{rule.Name}' produced a {value.GetType().Name} value for {location} (expected {expectedType.Name}).");
        }

        if (value is string text && property.GetMaxLength() is { } maxLength && text.Length > maxLength)
        {
            throw new InvalidOperationException(
                $"Anonymization rule '{rule.Name}' produced {text.Length} characters for {location} (maximum length is {maxLength}).");
        }
    }

    /// <summary>
    /// Orders rows of the same entity type by primary key: numbers numerically, everything else ordinally.
    /// </summary>
    private sealed class RowKeyComparer(IModel model) : IComparer<SnapshotRow>
    {
        public int Compare(SnapshotRow? x, SnapshotRow? y)
        {
            if (ReferenceEquals(x, y))
            {
                return 0;
            }

            if (x is null || y is null)
            {
                return x is null ? -1 : 1;
            }

            var byType = string.CompareOrdinal(x.EntityType, y.EntityType);
            if (byType != 0)
            {
                return byType;
            }

            var key = model.FindEntityType(x.EntityType)?.FindPrimaryKey();
            if (key is null)
            {
                return 0;
            }

            foreach (var property in key.Properties)
            {
                var result = CompareElements(x.Values[property.Name], y.Values[property.Name]);
                if (result != 0)
                {
                    return result;
                }
            }

            return 0;
        }

        private static int CompareElements(JsonElement a, JsonElement b)
        {
            if (a.ValueKind == JsonValueKind.Number && b.ValueKind == JsonValueKind.Number
                && a.TryGetDecimal(out var da) && b.TryGetDecimal(out var db))
            {
                return da.CompareTo(db);
            }

            return string.CompareOrdinal(a.GetRawText(), b.GetRawText());
        }
    }
}
