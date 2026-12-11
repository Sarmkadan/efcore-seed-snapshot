using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;

namespace EfCoreSeedSnapshot;

/// <summary>
/// Inserts snapshot rows into a context: type by type in topological order, remapping generated keys
/// when requested, and closing foreign key cycles with a second update phase.
/// </summary>
internal sealed class SnapshotApplier
{
    private readonly DbContext _context;
    private readonly ApplyOptions _options;
    private readonly InsertOrderPlan _plan;
    private readonly Dictionary<string, Dictionary<string, object>> _keyMap = new(StringComparer.Ordinal);
    private readonly HashSet<IEntityType> _remapped = [];

    public SnapshotApplier(DbContext context, ApplyOptions options)
    {
        _context = context;
        _options = options;
        _plan = InsertOrderPlanner.Build(context.Model);
    }

    public async Task<ApplyResult> ApplyAsync(SeedSnapshotDocument document, CancellationToken cancellationToken)
    {
        if (_context.ChangeTracker.HasChanges())
        {
            var pendingCount = _context.ChangeTracker.Entries().Count(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted);
            throw new InvalidOperationException(
                $"The context has unsaved changes ({pendingCount} entries Added/Modified/Deleted). Save or discard them before applying a snapshot; applying clears the change tracker.");
        }

        var model = _context.Model;
        if (_options.VerifySchemaHash)
        {
            var actual = SchemaHash.Compute(model);
            if (!string.Equals(actual, document.Header.SchemaHash, StringComparison.Ordinal))
            {
                throw new SchemaMismatchException(document.Header.SchemaHash, actual);
            }
        }

        if (_options.VerifyHeader)
        {
            VerifyHeader(document);
        }

        var groups = document.Rows
            .GroupBy(r => model.FindEntityType(r.EntityType)
                ?? throw new InvalidOperationException($"Snapshot entity type {r.EntityType} does not exist in the target model."))
            .OrderBy(g => _plan.IndexOf(g.Key))
            .ToList();

        foreach (var group in groups)
        {
            if (_options.KeyStrategy == KeyStrategy.Remap && IsRemappable(group.Key))
            {
                _remapped.Add(group.Key.GetRootType());
            }
        }

        _context.ChangeTracker.Clear();
        var autoDetect = _context.ChangeTracker.AutoDetectChangesEnabled;
        _context.ChangeTracker.AutoDetectChangesEnabled = true;
        var pending = new List<PendingUpdate>();
        var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var total = 0;
        await using var ownTransaction = await BeginOwnTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            foreach (var group in groups)
            {
                var inserted = new List<(object Entity, SnapshotRow Row)>();
                foreach (var row in group)
                {
                    var entity = Materialize(group.Key, row, pending);
                    inserted.Add((entity, row));
                }

                try
                {
                    await SaveTypeAsync(group.Key, cancellationToken).ConfigureAwait(false);
                }
                catch (DbUpdateException ex)
                {
                    throw new SnapshotApplyException(group.Key.Name, "insert", inserted.Count, ex);
                }

                RecordKeys(group.Key, inserted);
                counts[group.Key.Name] = inserted.Count;
                total += inserted.Count;
            }

            foreach (var update in pending)
            {
                var entry = _context.Entry(update.Entity);
                for (var i = 0; i < update.ForeignKey.Properties.Count; i++)
                {
                    var property = update.ForeignKey.Properties[i];
                    entry.Property(property.Name).CurrentValue = ResolveForeignKeyValue(update.ForeignKey, property, update.Values[i]);
                }
            }

            if (pending.Count > 0)
            {
                try
                {
                    await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (DbUpdateException ex)
                {
                    throw new SnapshotApplyException(null, "deferred-update", pending.Select(p => p.Entity).Distinct().Count(), ex);
                }
            }

            if (_options.KeyStrategy == KeyStrategy.Preserve && _options.ReseedIdentities)
            {
                await ReseedIdentitiesAsync(groups.Select(g => g.Key), cancellationToken).ConfigureAwait(false);
            }

            if (ownTransaction is not null)
            {
                await ownTransaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch
        {
            if (ownTransaction is not null)
            {
                await ownTransaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            }

            throw;
        }
        finally
        {
            _context.ChangeTracker.Clear();
            _context.ChangeTracker.AutoDetectChangesEnabled = autoDetect;
        }

        return new ApplyResult(total, pending.Select(p => p.Entity).Distinct().Count(), counts);
    }

    private void VerifyHeader(SeedSnapshotDocument document)
    {
        var header = document.Header;
        var actualTypes = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var row in document.Rows)
        {
            actualTypes[row.EntityType] = actualTypes.GetValueOrDefault(row.EntityType) + 1;
        }

        if (header.Types.Count > 0)
        {
            var names = header.Types.Keys.Concat(actualTypes.Keys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
            foreach (var name in names)
            {
                var declared = header.Types.GetValueOrDefault(name);
                var actual = actualTypes.GetValueOrDefault(name);
                if (declared != actual)
                {
                    throw new InvalidOperationException($"Snapshot header declares {declared} rows of {name} but {actual} were found.");
                }
            }
        }

        if (header.RowCount != document.Rows.Count)
        {
            throw new InvalidOperationException($"Snapshot header declares {header.RowCount} rows but the document contains {document.Rows.Count}.");
        }

        if (string.IsNullOrEmpty(header.RootType))
        {
            return;
        }

        var root = _context.Model.FindEntityType(header.RootType);
        if (root is null || root.IsOwned())
        {
            throw new InvalidOperationException($"Snapshot root type {header.RootType} does not exist in the target model.");
        }

        // Rows carry their concrete type, so a root that is a base of a table-per-hierarchy type has rows of its derived types only.
        var rootHasRows = document.Rows.Any(row =>
            _context.Model.FindEntityType(row.EntityType) is { } rowType && root.IsAssignableFrom(rowType));
        if (document.Rows.Count > 0 && !rootHasRows)
        {
            throw new InvalidOperationException($"Snapshot root type {header.RootType} has no rows in a snapshot that contains {document.Rows.Count} rows.");
        }
    }

    private async Task<IDbContextTransaction?> BeginOwnTransactionAsync(CancellationToken cancellationToken)
    {
        if (!_options.UseTransaction || _context.Database.CurrentTransaction is not null)
        {
            return null;
        }

        return await _context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
    }

    private static bool IsRemappable(IEntityType entityType)
    {
        var key = entityType.FindPrimaryKey();
        if (key is null || key.Properties.Count != 1)
        {
            return false;
        }

        var property = key.Properties[0];
        var type = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
        return property.ValueGenerated.HasFlag(ValueGenerated.OnAdd)
            && (type == typeof(int) || type == typeof(long) || type == typeof(short));
    }

    private object Materialize(IEntityType entityType, SnapshotRow row, List<PendingUpdate> pending)
    {
        var entity = CreateInstance(entityType, row, isRoot: true, pending, out var shadows);
        var entry = _context.Add(entity);
        ApplyShadows(entry, shadows);
        return entity;
    }

    private object CreateInstance(IEntityType entityType, SnapshotRow row, bool isRoot, List<PendingUpdate> pending, out ShadowValues shadows)
    {
        var entity = Instantiate(entityType);
        shadows = new ShadowValues();
        var remapKey = _remapped.Contains(entityType.GetRootType()) && isRoot;

        foreach (var property in entityType.GetProperties())
        {
            if (ModelGraph.IsOwnershipProperty(entityType, property) || ModelGraph.IsStoreComputed(property))
            {
                continue;
            }

            if (remapKey && property.IsPrimaryKey())
            {
                continue;
            }

            if (!row.Values.TryGetValue(property.Name, out var element))
            {
                continue;
            }

            var value = Resolve(entityType, property, row, element, entity, isRoot, pending);
            if (property.IsShadowProperty())
            {
                shadows.Values[property.Name] = value;
            }
            else
            {
                SetMember(property, entity, value);
            }
        }

        foreach (var navigation in ModelGraph.OwnedReferences(entityType))
        {
            if (!row.Owned.TryGetValue(navigation.Name, out var ownedRow) || ownedRow is null)
            {
                continue;
            }

            var ownedType = navigation.TargetEntityType;
            var owned = CreateInstance(ownedType, ownedRow, isRoot: false, pending, out var ownedShadows);
            SetMember(navigation, entity, owned);
            shadows.Owned[navigation.Name] = ownedShadows;
        }

        return entity;
    }

    /// <summary>
    /// Creates an empty instance for a row. Types without a parameterless constructor are created without running any
    /// constructor, so the members are filled afterwards from the row, as they are for types with one.
    /// </summary>
    private static object Instantiate(IEntityType entityType)
    {
        var clrType = entityType.ClrType;
        if (clrType.IsAbstract || clrType.IsInterface)
        {
            throw new InvalidOperationException($"Snapshot row has entity type {entityType.DisplayName()}, which is abstract and cannot be instantiated.");
        }

        var hasParameterlessConstructor = clrType.GetConstructor(
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic,
            binder: null,
            Type.EmptyTypes,
            modifiers: null) is not null;
        if (!hasParameterlessConstructor)
        {
            return System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(clrType);
        }

        try
        {
            return Activator.CreateInstance(clrType, nonPublic: true)
                ?? throw new InvalidOperationException($"Cannot create an instance of {clrType.Name}.");
        }
        catch (System.Reflection.TargetInvocationException ex)
        {
            throw new InvalidOperationException($"The constructor of {entityType.DisplayName()} threw an exception while the snapshot was applied.", ex.InnerException ?? ex);
        }
    }

    private object? Resolve(IEntityType entityType, IProperty property, SnapshotRow row, JsonElement element, object entity, bool isRoot, List<PendingUpdate> pending)
    {
        var value = element.Deserialize(property.ClrType);
        foreach (var fk in property.GetContainingForeignKeys())
        {
            if (fk.IsOwnership || !fk.DeclaringEntityType.IsAssignableFrom(entityType))
            {
                continue;
            }

            if (_plan.DeferredForeignKeys.Contains(fk))
            {
                if (isRoot && value is not null)
                {
                    var raw = fk.Properties.Select(p => row.Values.TryGetValue(p.Name, out var v) ? (object?)v : null).ToArray();
                    if (!pending.Any(p => ReferenceEquals(p.Entity, entity) && p.ForeignKey == fk))
                    {
                        pending.Add(new PendingUpdate(entity, fk, raw));
                    }
                }

                return null;
            }

            return ResolveForeignKeyValue(fk, property, element);
        }

        return value;
    }

    private object? ResolveForeignKeyValue(IForeignKey fk, IProperty property, object? raw)
    {
        var element = raw is JsonElement e ? e : JsonSerializer.SerializeToElement(raw, property.ClrType);
        if (element.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        var principalRoot = fk.PrincipalEntityType.GetRootType();
        if (!fk.PrincipalKey.IsPrimaryKey() || !_remapped.Contains(principalRoot))
        {
            return element.Deserialize(property.ClrType);
        }

        if (_keyMap.TryGetValue(principalRoot.Name, out var map) && map.TryGetValue(element.GetRawText(), out var mapped))
        {
            return Convert.ChangeType(mapped, Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType, System.Globalization.CultureInfo.InvariantCulture);
        }

        throw new InvalidOperationException(
            $"Snapshot references {principalRoot.DisplayName()} with key {element.GetRawText()} via {InsertOrderPlanner.Describe(fk)}, but that row is not part of the snapshot.");
    }

    private void RecordKeys(IEntityType entityType, List<(object Entity, SnapshotRow Row)> inserted)
    {
        var root = entityType.GetRootType();
        if (!_remapped.Contains(root))
        {
            return;
        }

        var keyProperty = entityType.FindPrimaryKey()!.Properties[0];
        if (!_keyMap.TryGetValue(root.Name, out var map))
        {
            map = new Dictionary<string, object>(StringComparer.Ordinal);
            _keyMap[root.Name] = map;
        }

        foreach (var (entity, row) in inserted)
        {
            var newKey = _context.Entry(entity).Property(keyProperty.Name).CurrentValue!;
            map[row.Values[keyProperty.Name].GetRawText()] = newKey;
        }
    }

    private async Task SaveTypeAsync(IEntityType entityType, CancellationToken cancellationToken)
    {
        var identityTable = IdentityInsertTable(entityType);
        if (identityTable is null)
        {
            await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        // A connection that is already open (for example by the apply's transaction) belongs to its owner and stays open.
        var openedHere = _context.Database.GetDbConnection().State != ConnectionState.Open;
        if (openedHere)
        {
            await _context.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        }

        try
        {
            await _context.Database.ExecuteSqlRawAsync(string.Concat("SET IDENTITY_INSERT ", identityTable, " ON"), cancellationToken).ConfigureAwait(false);
            try
            {
                await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                await _context.Database.ExecuteSqlRawAsync(string.Concat("SET IDENTITY_INSERT ", identityTable, " OFF"), cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            if (openedHere)
            {
                await _context.Database.CloseConnectionAsync().ConfigureAwait(false);
            }
        }
    }

    private string? IdentityInsertTable(IEntityType entityType)
    {
        if (_options.KeyStrategy != KeyStrategy.Preserve
            || _context.Database.ProviderName?.Contains("SqlServer", StringComparison.Ordinal) != true
            || !IsRemappable(entityType))
        {
            return null;
        }

        var table = entityType.GetTableName();
        if (table is null)
        {
            return null;
        }

        var schema = entityType.GetSchema();
        return schema is null ? Quote(table) : Quote(schema) + "." + Quote(table);
    }

    private async Task ReseedIdentitiesAsync(IEnumerable<IEntityType> entityTypes, CancellationToken cancellationToken)
    {
        var providerName = _context.Database.ProviderName ?? string.Empty;
        var isNpgsql = providerName.Contains("Npgsql", StringComparison.Ordinal);
        var isSqlServer = providerName.Contains("SqlServer", StringComparison.Ordinal);
        if (!isNpgsql && !isSqlServer)
        {
            return;
        }

        var seen = new HashSet<(string? Schema, string Table, string Column)>();
        foreach (var entityType in entityTypes)
        {
            var table = entityType.GetTableName();
            if (table is null || !IsRemappable(entityType))
            {
                continue;
            }

            var schema = entityType.GetSchema();
            var column = entityType.FindPrimaryKey()!.Properties[0].GetColumnName(StoreObjectIdentifier.Table(table, schema));
            if (column is null || !seen.Add((schema, table, column)))
            {
                continue;
            }

            var statement = isNpgsql
                ? IdentityReseedSql.Npgsql(table, schema, column)
                : IdentityReseedSql.SqlServer(table, schema, column);
            await _context.Database.ExecuteSqlRawAsync(statement.Sql, statement.Arguments, cancellationToken).ConfigureAwait(false);
        }
    }

    private static string Quote(string identifier) => "[" + identifier.Replace("]", "]]", StringComparison.Ordinal) + "]";

    private static void SetMember(IPropertyBase member, object target, object? value)
    {
        if (member.PropertyInfo is { } property && property.SetMethod is not null)
        {
            property.SetValue(target, value);
            return;
        }

        if (member.FieldInfo is { } field)
        {
            field.SetValue(target, value);
            return;
        }

        throw new InvalidOperationException($"{member.DeclaringType.DisplayName()}.{member.Name} has neither a setter nor a backing field.");
    }

    private static void ApplyShadows(EntityEntry entry, ShadowValues shadows)
    {
        foreach (var pair in shadows.Values)
        {
            entry.Property(pair.Key).CurrentValue = pair.Value;
        }

        foreach (var pair in shadows.Owned)
        {
            var target = entry.Reference(pair.Key).TargetEntry;
            if (target is not null)
            {
                ApplyShadows(target, pair.Value);
            }
        }
    }

    private sealed class ShadowValues
    {
        public Dictionary<string, object?> Values { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, ShadowValues> Owned { get; } = new(StringComparer.Ordinal);
    }

    private sealed record PendingUpdate(object Entity, IForeignKey ForeignKey, object?[] Values);
}
