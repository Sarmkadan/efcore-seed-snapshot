using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace EfCoreSeedSnapshot;

/// <summary>
/// Insert order for the non-owned entity types of a model, plus the foreign keys that must be
/// written in a second phase (insert with <c>null</c>, update afterwards) to break cycles.
/// </summary>
public sealed class InsertOrderPlan
{
    private readonly Dictionary<IEntityType, int> _index;

    internal InsertOrderPlan(IReadOnlyList<IEntityType> order, IReadOnlySet<IForeignKey> deferred)
    {
        Order = order;
        DeferredForeignKeys = deferred;
        _index = order.Select((type, i) => (type, i)).ToDictionary(x => x.type, x => x.i);
    }

    /// <summary>Gets entity types, principals before dependents.</summary>
    public IReadOnlyList<IEntityType> Order { get; }

    /// <summary>Gets nullable foreign keys whose values are applied after all rows are inserted.</summary>
    public IReadOnlySet<IForeignKey> DeferredForeignKeys { get; }

    /// <summary>Returns the position of a non-owned entity type in <see cref="Order"/>.</summary>
    public int IndexOf(IEntityType entityType) =>
        _index.TryGetValue(entityType, out var i)
            ? i
            : throw new ArgumentException($"Entity type {entityType?.DisplayName()} is not part of the insert plan.", nameof(entityType));
}

/// <summary>
/// Orders entity types topologically by their foreign keys. Self references are always deferred;
/// other cycles are broken by deferring a nullable foreign key that lies on the cycle.
/// </summary>
public static class InsertOrderPlanner
{
    /// <summary>Builds the plan for a model.</summary>
    public static InsertOrderPlan Build(IModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var nodes = model.GetEntityTypes().Where(e => !e.IsOwned()).OrderBy(e => e.Name, StringComparer.Ordinal).ToList();
        var deferred = new HashSet<IForeignKey>();
        var edges = new List<Edge>();
        foreach (var node in nodes)
        {
            foreach (var (declaring, fk) in ModelGraph.DependencyForeignKeys(node))
            {
                var principal = ModelGraph.OwnerRoot(fk.PrincipalEntityType);
                if (principal == node)
                {
                    if (fk.IsRequired || declaring != node)
                    {
                        throw new InvalidOperationException(
                            $"Self-referencing foreign key {Describe(fk)} must be optional (nullable) and declared on the entity itself to be applied.");
                    }

                    deferred.Add(fk);
                    continue;
                }

                edges.Add(new Edge(principal, node, fk, declaring == node && !fk.IsRequired && !fk.Properties.Any(p => p.IsPrimaryKey())));
            }
        }

        var remaining = new HashSet<IEntityType>(nodes);
        var order = new List<IEntityType>(nodes.Count);
        while (remaining.Count > 0)
        {
            var ready = nodes.FirstOrDefault(n => remaining.Contains(n)
                && !edges.Any(e => e.Dependent == n && remaining.Contains(e.Principal)));
            if (ready is not null)
            {
                order.Add(ready);
                remaining.Remove(ready);
                continue;
            }

            var breakable = edges
                .Where(e => e.Deferrable && remaining.Contains(e.Principal) && remaining.Contains(e.Dependent)
                    && Reaches(edges, remaining, e.Dependent, e.Principal))
                .OrderBy(e => e.Dependent.Name, StringComparer.Ordinal)
                .ThenBy(e => Describe(e.ForeignKey), StringComparer.Ordinal)
                .FirstOrDefault()
                ?? throw new InvalidOperationException(
                    "Foreign key cycle between " + string.Join(", ", remaining.Select(r => r.DisplayName()).Order(StringComparer.Ordinal))
                    + " cannot be broken because every foreign key on the cycle is required.");
            deferred.Add(breakable.ForeignKey);
            edges.Remove(breakable);
        }

        return new InsertOrderPlan(order, deferred);
    }

    private static bool Reaches(List<Edge> edges, HashSet<IEntityType> remaining, IEntityType from, IEntityType to)
    {
        var seen = new HashSet<IEntityType> { from };
        var stack = new Stack<IEntityType>();
        stack.Push(from);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if (current == to)
            {
                return true;
            }

            foreach (var edge in edges)
            {
                if (edge.Principal == current && remaining.Contains(edge.Dependent) && seen.Add(edge.Dependent))
                {
                    stack.Push(edge.Dependent);
                }
            }
        }

        return false;
    }

    internal static string Describe(IReadOnlyForeignKey fk) =>
        fk.DeclaringEntityType.DisplayName() + "(" + string.Join(",", fk.Properties.Select(p => p.Name)) + ")->" + fk.PrincipalEntityType.DisplayName();

    private sealed record Edge(IEntityType Principal, IEntityType Dependent, IForeignKey ForeignKey, bool Deferrable);
}

/// <summary>
/// Helpers for walking owned types and their foreign keys.
/// </summary>
internal static class ModelGraph
{
    public static IEnumerable<INavigation> OwnedReferences(IEntityType entityType)
    {
        foreach (var navigation in entityType.GetNavigations())
        {
            if (!navigation.ForeignKey.IsOwnership || navigation.IsOnDependent)
            {
                continue;
            }

            if (navigation.IsCollection)
            {
                throw new NotSupportedException(
                    $"Owned collection {entityType.DisplayName()}.{navigation.Name} is not supported by snapshot format version 1.");
            }

            yield return navigation;
        }
    }

    public static IEnumerable<(IEntityType Declaring, IForeignKey ForeignKey)> DependencyForeignKeys(IEntityType entityType)
    {
        foreach (var fk in entityType.GetForeignKeys())
        {
            if (!fk.IsOwnership)
            {
                yield return (entityType, fk);
            }
        }

        foreach (var navigation in OwnedReferences(entityType))
        {
            foreach (var nested in DependencyForeignKeys(navigation.TargetEntityType))
            {
                yield return nested;
            }
        }
    }

    public static IEntityType OwnerRoot(IEntityType entityType)
    {
        var current = entityType;
        while (current.IsOwned())
        {
            current = current.FindOwnership()!.PrincipalEntityType;
        }

        return current;
    }

    public static bool IsOwnershipProperty(IEntityType entityType, IProperty property) =>
        entityType.IsOwned() && entityType.FindOwnership()!.Properties.Contains(property);

    /// <summary>
    /// True for columns the store fills in: SQL computed columns, and non-key properties regenerated on update
    /// (such as <c>[Timestamp]</c> / <c>IsRowVersion()</c>). Such values are not part of snapshot rows.
    /// </summary>
    internal static bool IsStoreComputed(IProperty property) =>
        property.GetComputedColumnSql() is not null
        || ((property.ValueGenerated & ValueGenerated.OnUpdate) != 0 && !property.IsKey());
}
