using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;

namespace EfCoreSeedSnapshot;

/// <summary>
/// Walks the foreign key graph of an EF Core model starting from root entities. Principals referenced
/// by a non-null foreign key are always pulled in (otherwise the subset would violate constraints);
/// dependents (children) are pulled in up to <c>maxDepth</c> levels away from the roots.
/// Required parents are looked up with global query filters ignored, so a soft-deleted parent is still captured;
/// dependents are looked up through the filters and stay out of the subset when the application would not see them.
/// </summary>
public sealed class RelationshipWalker
{
    private static readonly MethodInfo QueryMethod =
        typeof(RelationshipWalker).GetMethod(nameof(QueryTypedAsync), BindingFlags.NonPublic | BindingFlags.Static)!;

    private static readonly MethodInfo EfPropertyMethod = typeof(EF).GetMethod(nameof(EF.Property))!;

    private readonly DbContext _context;
    private readonly int _maxDepth;

    /// <summary>Creates a walker over a tracking context.</summary>
    public RelationshipWalker(DbContext context, int maxDepth)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentOutOfRangeException.ThrowIfNegative(maxDepth);
        _context = context;
        _maxDepth = maxDepth;
    }

    /// <summary>
    /// Returns the tracked entries of the roots and every entity reachable under the walk rules,
    /// each exactly once, in discovery order.
    /// </summary>
    public async Task<IReadOnlyList<EntityEntry>> WalkAsync(IEnumerable<object> roots, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(roots);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<EntityEntry>();
        var queue = new Queue<(EntityEntry Entry, int Depth)>();

        void Visit(object entity, int depth)
        {
            var entry = _context.Entry(entity);
            if (entry.Metadata.IsOwned())
            {
                return;
            }

            if (visited.Add(Identity(entry)))
            {
                result.Add(entry);
                queue.Enqueue((entry, depth));
            }
        }

        foreach (var root in roots)
        {
            Visit(root, 0);
        }

        while (queue.Count > 0)
        {
            var (entry, depth) = queue.Dequeue();
            foreach (var owner in SelfAndOwned(entry))
            {
                foreach (var fk in owner.Metadata.GetForeignKeys())
                {
                    if (fk.IsOwnership)
                    {
                        continue;
                    }

                    var values = fk.Properties.Select(p => owner.Property(p.Name).CurrentValue).ToArray();
                    if (values.Any(v => v is null))
                    {
                        continue;
                    }

                    if (fk.PrincipalKey.IsPrimaryKey()
                        && visited.Contains(Identity(fk.PrincipalEntityType, values)))
                    {
                        continue;
                    }

                    var parents = await QueryAsync(fk.PrincipalEntityType, fk.PrincipalKey.Properties, values, ignoreQueryFilters: true, cancellationToken).ConfigureAwait(false);
                    if (parents.Count == 0)
                    {
                        throw new InvalidOperationException(
                            $"{entry.Metadata.DisplayName()} references a missing {fk.PrincipalEntityType.DisplayName()}; the source data violates {InsertOrderPlanner.Describe(fk)}.");
                    }

                    foreach (var parent in parents)
                    {
                        Visit(parent, depth + 1);
                    }
                }
            }

            if (depth >= _maxDepth)
            {
                continue;
            }

            foreach (var fk in ChildForeignKeys(entry.Metadata))
            {
                var keyValues = fk.PrincipalKey.Properties.Select(p => entry.Property(p.Name).CurrentValue).ToArray();
                if (keyValues.Any(v => v is null))
                {
                    continue;
                }

                var children = await QueryAsync(fk.DeclaringEntityType, fk.Properties, keyValues, ignoreQueryFilters: false, cancellationToken).ConfigureAwait(false);
                foreach (var child in children)
                {
                    Visit(child, depth + 1);
                }
            }
        }

        return result;
    }

    internal static string Identity(EntityEntry entry)
    {
        var key = entry.Metadata.FindPrimaryKey()
            ?? throw new InvalidOperationException($"Keyless entity type {entry.Metadata.DisplayName()} cannot be captured.");
        return Identity(entry.Metadata, key.Properties.Select(p => entry.Property(p.Name).CurrentValue).ToArray());
    }

    private static string Identity(IEntityType entityType, object?[] keyValues) =>
        entityType.GetRootType().Name + "|" + string.Join("|", keyValues.Select(v => v is null ? "null" : JsonSerializer.Serialize(v, v.GetType())));

    private static IEnumerable<EntityEntry> SelfAndOwned(EntityEntry entry)
    {
        yield return entry;
        foreach (var navigation in ModelGraph.OwnedReferences(entry.Metadata))
        {
            var target = entry.Reference(navigation.Name).TargetEntry;
            if (target is null)
            {
                continue;
            }

            foreach (var nested in SelfAndOwned(target))
            {
                yield return nested;
            }
        }
    }

    private IEnumerable<IForeignKey> ChildForeignKeys(IEntityType entityType) =>
        _context.Model.GetEntityTypes()
            .Where(e => !e.IsOwned())
            .SelectMany(e => e.GetDeclaredForeignKeys())
            .Where(fk => !fk.IsOwnership && fk.PrincipalEntityType.IsAssignableFrom(entityType))
            .OrderBy(fk => InsertOrderPlanner.Describe(fk), StringComparer.Ordinal);

    private Task<List<object>> QueryAsync(IEntityType entityType, IReadOnlyList<IProperty> properties, object?[] values, bool ignoreQueryFilters, CancellationToken cancellationToken) =>
        (Task<List<object>>)QueryMethod.MakeGenericMethod(entityType.ClrType).Invoke(null, [_context, properties, values, ignoreQueryFilters, cancellationToken])!;

    private static async Task<List<object>> QueryTypedAsync<T>(DbContext context, IReadOnlyList<IProperty> properties, object?[] values, bool ignoreQueryFilters, CancellationToken cancellationToken)
        where T : class
    {
        var parameter = Expression.Parameter(typeof(T), "e");
        Expression? body = null;
        for (var i = 0; i < properties.Count; i++)
        {
            var property = properties[i];
            var access = Expression.Call(EfPropertyMethod.MakeGenericMethod(property.ClrType), parameter, Expression.Constant(property.Name));
            var equal = Expression.Equal(access, Expression.Constant(values[i], property.ClrType));
            body = body is null ? equal : Expression.AndAlso(body, equal);
        }

        var predicate = Expression.Lambda<Func<T, bool>>(body!, parameter);
        var set = ignoreQueryFilters ? context.Set<T>().IgnoreQueryFilters() : context.Set<T>();
        var list = await set.Where(predicate).ToListAsync(cancellationToken).ConfigureAwait(false);
        return list.Cast<object>().ToList();
    }
}
