using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace EfCoreSeedSnapshot;

/// <summary>
/// How primary keys are handled when a snapshot is applied.
/// </summary>
public enum KeyStrategy
{
    /// <summary>Insert the captured key values as-is (uses IDENTITY_INSERT on SQL Server).</summary>
    Preserve,

    /// <summary>Let the database generate integer keys and rewrite foreign keys to the new values.</summary>
    Remap,
}

/// <summary>
/// Describes which subset of a database to capture: a root entity with a query filter,
/// how far to walk into child relationships, and how to anonymize properties.
/// </summary>
public sealed class SubsetPlan
{
    private readonly Func<DbContext, CancellationToken, Task<IReadOnlyList<object>>> _rootLoader;

    internal SubsetPlan(
        Type rootType,
        Func<DbContext, CancellationToken, Task<IReadOnlyList<object>>> rootLoader,
        int maxDepth,
        int seed,
        KeyStrategy keyStrategy,
        IReadOnlyList<AnonymizationRuleBinding> rules)
    {
        RootType = rootType;
        _rootLoader = rootLoader;
        MaxDepth = maxDepth;
        Seed = seed;
        KeyStrategy = keyStrategy;
        Rules = rules;
    }

    /// <summary>Gets the CLR type of the root entity.</summary>
    public Type RootType { get; }

    /// <summary>Gets how many levels of child (dependent) relationships are followed from the roots.</summary>
    public int MaxDepth { get; }

    /// <summary>Gets the seed that drives all anonymization randomness.</summary>
    public int Seed { get; }

    /// <summary>Gets the default key strategy used when this plan's snapshot is applied through DI.</summary>
    public KeyStrategy KeyStrategy { get; }

    /// <summary>Gets the configured anonymization rules.</summary>
    public IReadOnlyList<AnonymizationRuleBinding> Rules { get; }

    /// <summary>Starts building a plan.</summary>
    public static SubsetPlanBuilder Create() => new();

    /// <summary>Shortcut for a plan with a single root query and default settings.</summary>
    public static SubsetPlan For<T>(Func<IQueryable<T>, IQueryable<T>>? filter = null)
        where T : class => Create().Root(filter).Build();

    /// <summary>
    /// Finds the rule bound to a property of the given CLR type. Base classes are searched from the most derived
    /// outwards; if none matches, a rule bound to an implemented interface applies, and the last registered one wins.
    /// </summary>
    public IAnonymizationRule? FindRule(Type clrType, string propertyName)
    {
        ArgumentNullException.ThrowIfNull(clrType);
        for (var type = clrType; type is not null; type = type.BaseType)
        {
            foreach (var binding in Rules)
            {
                if (binding.EntityClrType == type && binding.PropertyName == propertyName)
                {
                    return binding.Rule;
                }
            }
        }

        for (var i = Rules.Count - 1; i >= 0; i--)
        {
            var binding = Rules[i];
            if (binding.EntityClrType.IsInterface
                && binding.PropertyName == propertyName
                && binding.EntityClrType.IsAssignableFrom(clrType))
            {
                return binding.Rule;
            }
        }

        return null;
    }

    internal Task<IReadOnlyList<object>> LoadRootsAsync(DbContext context, CancellationToken cancellationToken) =>
        _rootLoader(context, cancellationToken);

    internal void Validate(IModel model)
    {
        var root = model.FindEntityType(RootType)
            ?? throw new InvalidOperationException($"Root type {RootType.Name} is not an entity type of the model.");
        if (root.IsOwned())
        {
            throw new InvalidOperationException($"Root type {RootType.Name} is owned and cannot be captured on its own.");
        }

        foreach (var binding in Rules)
        {
            var matches = model.GetEntityTypes().Where(e => binding.EntityClrType.IsAssignableFrom(e.ClrType)).ToList();
            if (matches.Count == 0)
            {
                throw new InvalidOperationException($"Anonymized type {binding.EntityClrType.Name} is not part of the model.");
            }

            foreach (var entityType in matches)
            {
                var display = entityType.DisplayName() + "." + binding.PropertyName;
                var property = entityType.FindProperty(binding.PropertyName)
                    ?? throw new InvalidOperationException($"Property {display} does not exist in the model.");
                if (property.IsKey() || property.IsForeignKey())
                {
                    throw new InvalidOperationException($"Property {display} is part of a key or foreign key and cannot be anonymized.");
                }

                binding.Rule.Validate(property.ClrType, property.IsNullable, display);
            }
        }
    }
}

/// <summary>
/// Fluent builder for <see cref="SubsetPlan"/>.
/// </summary>
public sealed class SubsetPlanBuilder
{
    private readonly List<AnonymizationRuleBinding> _rules = [];
    private Type? _rootType;
    private Func<DbContext, CancellationToken, Task<IReadOnlyList<object>>>? _rootLoader;
    private int _maxDepth = 2;
    private int _seed = 1;
    private KeyStrategy _keyStrategy = KeyStrategy.Preserve;

    /// <summary>
    /// Sets the root entity and an optional query filter, for example <c>q =&gt; q.Where(o =&gt; o.PlacedAt &gt;= since).Take(50)</c>.
    /// </summary>
    public SubsetPlanBuilder Root<T>(Func<IQueryable<T>, IQueryable<T>>? filter = null)
        where T : class
    {
        _rootType = typeof(T);
        _rootLoader = async (context, ct) =>
        {
            IQueryable<T> query = context.Set<T>();
            if (filter is not null)
            {
                query = filter(query);
            }

            var list = await query.ToListAsync(ct).ConfigureAwait(false);
            return list.Cast<object>().ToList();
        };
        return this;
    }

    /// <summary>
    /// Binds an anonymization rule to a scalar property, e.g. <c>Anonymize&lt;Customer&gt;(c =&gt; c.Email, Rules.FakeEmail)</c>.
    /// Works for owned types as well (<c>Anonymize&lt;Address&gt;(a =&gt; a.Street, Rules.FakeStreet)</c>).
    /// T may be an entity, a base class of entities or an interface implemented by entities.
    /// </summary>
    public SubsetPlanBuilder Anonymize<T>(Expression<Func<T, object?>> property, IAnonymizationRule rule)
    {
        ArgumentNullException.ThrowIfNull(property);
        return Anonymize(typeof(T), GetMemberName(property), rule);
    }

    /// <summary>
    /// Binds an anonymization rule to a property by name, which also covers shadow properties.
    /// </summary>
    public SubsetPlanBuilder Anonymize(Type entityClrType, string propertyName, IAnonymizationRule rule)
    {
        ArgumentNullException.ThrowIfNull(entityClrType);
        ArgumentException.ThrowIfNullOrWhiteSpace(propertyName);
        ArgumentNullException.ThrowIfNull(rule);
        _rules.RemoveAll(r => r.EntityClrType == entityClrType && r.PropertyName == propertyName);
        _rules.Add(new AnonymizationRuleBinding(entityClrType, propertyName, rule));
        return this;
    }

    /// <summary>Sets how many levels of child relationships are walked from the roots (default 2).</summary>
    public SubsetPlanBuilder MaxDepth(int depth)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(depth);
        _maxDepth = depth;
        return this;
    }

    /// <summary>Sets the anonymization seed (default 1). Changing it changes every fake value.</summary>
    public SubsetPlanBuilder WithSeed(int seed)
    {
        _seed = seed;
        return this;
    }

    /// <summary>Sets the key strategy used when applying through <see cref="SeedSnapshotRunner{TContext}"/>.</summary>
    public SubsetPlanBuilder UseKeyStrategy(KeyStrategy strategy)
    {
        _keyStrategy = strategy;
        return this;
    }

    /// <summary>Builds the immutable plan.</summary>
    public SubsetPlan Build()
    {
        if (_rootType is null || _rootLoader is null)
        {
            throw new InvalidOperationException("A root entity must be configured with Root<T>() before building the plan.");
        }

        return new SubsetPlan(_rootType, _rootLoader, _maxDepth, _seed, _keyStrategy, _rules.ToList());
    }

    private static string GetMemberName<T>(Expression<Func<T, object?>> expression)
    {
        var body = expression.Body;
        while (body is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } unary)
        {
            body = unary.Operand;
        }

        if (body is MemberExpression member && member.Expression == expression.Parameters[0])
        {
            return member.Member.Name;
        }

        throw new ArgumentException(
            $"Expression '{expression}' must be a direct property access such as x => x.Email.", nameof(expression));
    }
}
