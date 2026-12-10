using System.Security.Cryptography;
using System.Text;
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

    private static string TypeName(Type type)
    {
        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        return underlying.FullName ?? underlying.Name;
    }
}
