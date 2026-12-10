using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore.Metadata;

namespace EfCoreSeedSnapshot;

/// <summary>
/// Computes a provider-independent fingerprint of an EF model: entity types, properties,
/// CLR types, nullability, keys and foreign keys. Table names and column types are ignored.
/// </summary>
public static class SchemaHash
{
    /// <summary>Returns the lowercase hex SHA-256 of the canonical model description.</summary>
    public static string Compute(IModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var sb = new StringBuilder();
        foreach (var entityType in model.GetEntityTypes().OrderBy(e => e.Name, StringComparer.Ordinal))
        {
            sb.Append("E ").Append(entityType.Name);
            if (entityType.IsOwned())
            {
                sb.Append(" owned");
            }

            sb.Append('\n');
            foreach (var property in entityType.GetProperties().OrderBy(p => p.Name, StringComparer.Ordinal))
            {
                sb.Append(" P ").Append(property.Name).Append(':').Append(TypeName(property.ClrType))
                    .Append(property.IsNullable ? "?" : string.Empty).Append('\n');
            }

            var pk = entityType.FindPrimaryKey();
            if (pk is not null)
            {
                sb.Append(" K ").AppendJoin(',', pk.Properties.Select(p => p.Name)).Append('\n');
            }

            foreach (var fk in entityType.GetForeignKeys()
                .Select(f => string.Concat(
                    string.Join(',', f.Properties.Select(p => p.Name)), "->", f.PrincipalEntityType.Name,
                    "(", string.Join(',', f.PrincipalKey.Properties.Select(p => p.Name)), ")",
                    f.IsRequired ? " required" : string.Empty, f.IsOwnership ? " ownership" : string.Empty))
                .OrderBy(s => s, StringComparer.Ordinal))
            {
                sb.Append(" F ").Append(fk).Append('\n');
            }
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexStringLower(hash);
    }

    /// <summary>
    /// Formats a CLR type without assembly identity, so the fingerprint survives framework and
    /// user-assembly version bumps. Top-level <c>Nullable&lt;T&gt;</c> is unwrapped; nested
    /// nullable type arguments are kept as <c>System.Nullable&lt;T&gt;</c>. Hashes of models with
    /// generic-typed properties (for example <c>List&lt;string&gt;</c>) change once with this fix.
    /// </summary>
    internal static string TypeName(Type type)
    {
        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        return FormatType(underlying);
    }

    private static string FormatType(Type type)
    {
        if (type.IsArray)
        {
            var commas = new string(',', type.GetArrayRank() - 1);
            return FormatType(type.GetElementType()!) + "[" + commas + "]";
        }

        if (type.IsGenericType)
        {
            var definition = type.GetGenericTypeDefinition();
            var name = ArityMarker.Replace(definition.FullName ?? definition.Name, string.Empty);
            var arguments = type.GetGenericArguments().Select(FormatType);
            return name + "<" + string.Join(',', arguments) + ">";
        }

        return type.FullName ?? type.Name;
    }

    private static readonly Regex ArityMarker = new("`[0-9]+", RegexOptions.CultureInvariant);
}
