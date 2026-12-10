using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;

namespace EfCoreSeedSnapshot.Tool;

/// <summary>
/// Implementation of the <c>seed-snapshot</c> commands, callable in-process.
/// </summary>
public static class CliApp
{
    /// <summary>Runs a command and returns the process exit code (0 success, 1 failure, 2 usage error).</summary>
    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        CliArguments parsed;
        try
        {
            parsed = CliArguments.Parse(args);
        }
        catch (CliUsageException ex)
        {
            await error.WriteLineAsync(ex.Message).ConfigureAwait(false);
            await error.WriteLineAsync(CliArguments.Usage).ConfigureAwait(false);
            return 2;
        }

        try
        {
            switch (parsed.Command)
            {
                case "inspect":
                    await InspectAsync(parsed.SnapshotPath!, output, cancellationToken).ConfigureAwait(false);
                    break;
                case "capture":
                    {
                        var source = LoadSource(parsed.AssemblyPath!, parsed.SourceType);
                        await using var context = source.CreateContext(parsed.Passthrough);
                        var result = await SeedSnapshot.CaptureAsync(context, source.CreatePlan(), parsed.SnapshotPath!, cancellationToken).ConfigureAwait(false);
                        await output.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"Captured {result.RowCount} rows to {parsed.SnapshotPath}")).ConfigureAwait(false);
                        await WriteCountsAsync(output, result.RowsPerType).ConfigureAwait(false);
                        break;
                    }

                default:
                    {
                        var source = LoadSource(parsed.AssemblyPath!, parsed.SourceType);
                        await using var context = source.CreateContext(parsed.Passthrough);
                        var options = new ApplyOptions { KeyStrategy = parsed.KeyStrategy, VerifySchemaHash = parsed.VerifySchema };
                        var result = await SeedSnapshot.ApplyAsync(context, parsed.SnapshotPath!, options, cancellationToken).ConfigureAwait(false);
                        await output.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"Applied {result.RowCount} rows ({result.DeferredUpdates} deferred updates)")).ConfigureAwait(false);
                        await WriteCountsAsync(output, result.RowsPerType).ConfigureAwait(false);
                        break;
                    }
            }

            return 0;
        }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or IOException or BadImageFormatException or NotSupportedException or Microsoft.EntityFrameworkCore.DbUpdateException)
        {
            await error.WriteLineAsync("error: " + ex.Message).ConfigureAwait(false);
            return 1;
        }
    }

    private static async Task InspectAsync(string path, TextWriter output, CancellationToken cancellationToken)
    {
        var document = await SnapshotReader.ReadAsync(path, cancellationToken).ConfigureAwait(false);
        var header = document.Header;
        await output.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"version: {header.Version}")).ConfigureAwait(false);
        await output.WriteLineAsync("schema:  " + header.SchemaHash).ConfigureAwait(false);
        await output.WriteLineAsync("root:    " + header.RootType).ConfigureAwait(false);
        await output.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"seed:    {header.Seed}")).ConfigureAwait(false);
        await output.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"rows:    {header.RowCount}")).ConfigureAwait(false);
        await WriteCountsAsync(output, header.Types).ConfigureAwait(false);
    }

    private static async Task WriteCountsAsync(TextWriter output, IReadOnlyDictionary<string, int> counts)
    {
        foreach (var pair in counts.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            await output.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"  {pair.Key}: {pair.Value}")).ConfigureAwait(false);
        }
    }

    internal static ISeedSnapshotSource LoadSource(string assemblyPath, string? typeName)
    {
        var fullPath = Path.GetFullPath(assemblyPath);
        if (!File.Exists(fullPath))
        {
            throw new InvalidOperationException($"Assembly {fullPath} does not exist.");
        }

        var resolver = new AssemblyDependencyResolver(fullPath);
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            var resolved = resolver.ResolveAssemblyToPath(name);
            return resolved is null ? null : context.LoadFromAssemblyPath(resolved);
        };

        var assembly = AssemblyLoadContext.Default.Assemblies
            .FirstOrDefault(a => !a.IsDynamic && string.Equals(a.Location, fullPath, StringComparison.Ordinal))
            ?? AssemblyLoadContext.Default.LoadFromAssemblyPath(fullPath);

        Type[] types;
        try
        {
            types = assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            types = ex.Types.Where(t => t is not null).ToArray()!;
        }

        var candidates = types
            .Where(t => typeof(ISeedSnapshotSource).IsAssignableFrom(t) && t is { IsAbstract: false, IsInterface: false }
                && t.GetConstructor(Type.EmptyTypes) is not null)
            .Where(t => typeName is null || t.FullName == typeName || t.Name == typeName)
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .ToList();

        return candidates.Count switch
        {
            1 => (ISeedSnapshotSource)Activator.CreateInstance(candidates[0])!,
            0 => throw new InvalidOperationException(
                $"No public ISeedSnapshotSource implementation{(typeName is null ? string.Empty : " named " + typeName)} with a parameterless constructor found in {assembly.GetName().Name}."),
            _ => throw new InvalidOperationException(
                "Several ISeedSnapshotSource implementations found; choose one with --source: " + string.Join(", ", candidates.Select(c => c.FullName))),
        };
    }
}
