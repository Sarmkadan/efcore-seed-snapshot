using System.Globalization;
using System.Text.Json;

namespace EfCoreSeedSnapshot;

/// <summary>
/// Replaces a captured property value before it is written to a snapshot.
/// </summary>
public interface IAnonymizationRule
{
    /// <summary>
    /// Gets a short identifier of the rule, also used as a discriminator for deterministic randomness.
    /// </summary>
    string Name { get; }

    /// <summary>
    /// Throws when the rule cannot be applied to a property of the given CLR type and nullability.
    /// </summary>
    void Validate(Type clrType, bool isNullable, string propertyDisplayName);

    /// <summary>
    /// Produces the replacement value for <paramref name="value"/>.
    /// </summary>
    object? Apply(object? value, AnonymizationContext context);
}

/// <summary>
/// Information passed to an <see cref="IAnonymizationRule"/> for one property value.
/// </summary>
/// <param name="Seed">Snapshot-wide seed from the <see cref="SubsetPlan"/>.</param>
/// <param name="EntityType">Name of the EF entity type that owns the property.</param>
/// <param name="Property">Name of the property being anonymized.</param>
public sealed record AnonymizationContext(int Seed, string EntityType, string Property)
{
    /// <summary>
    /// Creates a generator seeded by the snapshot seed, a discriminator and the original value only.
    /// The same original value therefore maps to the same replacement wherever it appears,
    /// which keeps duplicated data (an e-mail stored in two tables) consistent.
    /// </summary>
    public DeterministicRandom CreateRandom(string discriminator, object? originalValue)
    {
        var text = originalValue switch
        {
            null => null,
            string s => s,
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => JsonSerializer.Serialize(originalValue, originalValue.GetType()),
        };
        return DeterministicRandom.For(Seed, discriminator, text);
    }
}

/// <summary>
/// Binds an anonymization rule to a property of a CLR entity (or owned) type.
/// </summary>
/// <param name="EntityClrType">CLR type that declares the property; derived types inherit the binding.</param>
/// <param name="PropertyName">EF property name.</param>
/// <param name="Rule">Rule to apply.</param>
public sealed record AnonymizationRuleBinding(Type EntityClrType, string PropertyName, IAnonymizationRule Rule);
