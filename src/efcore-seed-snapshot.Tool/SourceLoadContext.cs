using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using Microsoft.EntityFrameworkCore;

namespace EfCoreSeedSnapshot.Tool;

/// <summary>
/// Collectible load context for the application assembly given to <c>--assembly</c>. The application's own
/// dependencies resolve through its deps.json, so they can differ from the tool's copies.
/// <see cref="ISeedSnapshotSource"/>, <see cref="DbContext"/> and the non-framework assemblies they depend on
/// (EF Core and its Relational and Extensions dependencies) come from the tool instead. They must be a single set
/// of copies: a provider loaded here that calls into a second copy of Relational or Caching.Memory fails with
/// <see cref="MissingMethodException"/>. Each shared assembly the application references must have the same
/// version as the tool's copy.
/// </summary>
internal sealed class SourceLoadContext : AssemblyLoadContext
{
    private readonly AssemblyDependencyResolver _resolver;
    private readonly Dictionary<string, Assembly> _shared;

    /// <exception cref="InvalidOperationException">
    /// The application references a shared assembly at a version other than the one the tool runs with.
    /// </exception>
    public SourceLoadContext(string assemblyPath)
        : base(name: "seed-snapshot:" + Path.GetFileNameWithoutExtension(assemblyPath), isCollectible: true)
    {
        _resolver = new AssemblyDependencyResolver(assemblyPath);
        _shared = ToolSharedAssemblies();
        foreach (var (name, toolAssembly) in _shared)
        {
            var applicationPath = _resolver.ResolveAssemblyToPath(new AssemblyName(name));
            if (applicationPath is null)
            {
                continue;
            }

            var toolVersion = VersionOf(toolAssembly.Location);
            var applicationVersion = VersionOf(applicationPath);
            if (!string.Equals(applicationVersion, toolVersion, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"The application uses {name} {applicationVersion}, but the seed-snapshot tool uses {name} {toolVersion}. " +
                    "Build the application against the same version, or install a seed-snapshot tool that matches it.");
            }
        }
    }

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        if (assemblyName.Name is { } name && _shared.TryGetValue(name, out var shared))
        {
            return shared;
        }

        var path = _resolver.ResolveAssemblyToPath(assemblyName);
        return path is null ? null : LoadFromAssemblyPath(path);
    }

    protected override nint LoadUnmanagedDll(string unmanagedDllName)
    {
        var path = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
        return path is null ? nint.Zero : LoadUnmanagedDllFromPath(path);
    }

    /// <summary>
    /// The tool's copies of <see cref="ISeedSnapshotSource"/>'s assembly and <see cref="DbContext"/>'s assembly,
    /// plus every non-framework assembly they reference, transitively. Framework assemblies are left out: the
    /// runtime resolves those itself, and they never differ between the tool and the application.
    /// </summary>
    private static Dictionary<string, Assembly> ToolSharedAssemblies()
    {
        var frameworkDirectory = Path.GetDirectoryName(typeof(object).Assembly.Location);
        var shared = new Dictionary<string, Assembly>(StringComparer.Ordinal);
        var pending = new Stack<Assembly>([typeof(ISeedSnapshotSource).Assembly, typeof(DbContext).Assembly]);
        while (pending.TryPop(out var assembly))
        {
            var name = assembly.GetName().Name!;
            if (Path.GetDirectoryName(assembly.Location) == frameworkDirectory || !shared.TryAdd(name, assembly))
            {
                continue;
            }

            foreach (var reference in assembly.GetReferencedAssemblies())
            {
                pending.Push(Default.LoadFromAssemblyName(reference));
            }
        }

        return shared;
    }

    private static string VersionOf(string path)
    {
        var info = FileVersionInfo.GetVersionInfo(path);
        var version = info.ProductVersion ?? info.FileVersion ?? "unknown";
        var plus = version.IndexOf('+', StringComparison.Ordinal);
        return plus < 0 ? version : version[..plus];
    }
}

/// <summary>An <see cref="ISeedSnapshotSource"/> together with the context it was loaded in. Disposing unloads that context.</summary>
internal sealed class LoadedSource(ISeedSnapshotSource source, SourceLoadContext context) : IDisposable
{
    private bool _disposed;

    public ISeedSnapshotSource Source { get; } = source;

    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            context.Unload();
        }
    }
}
