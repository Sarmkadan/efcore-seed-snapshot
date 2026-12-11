using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace EfCoreSeedSnapshot;

/// <summary>
/// Dependency injection registration for seed snapshots.
/// </summary>
public static class SeedSnapshotServiceCollectionExtensions
{
    /// <summary>
    /// Registers a <see cref="SubsetPlan"/> for <typeparamref name="TContext"/> and a scoped
    /// <see cref="SeedSnapshotRunner{TContext}"/> that captures and applies with it.
    /// </summary>
    /// <remarks>
    /// Calling this again for the same <typeparamref name="TContext"/> replaces the earlier plan, so only the
    /// last registration resolves. The earlier plan is discarded without an error.
    /// </remarks>
    public static IServiceCollection AddSeedSnapshot<TContext>(this IServiceCollection services, Action<SubsetPlanBuilder> configure)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);
        var builder = new SubsetPlanBuilder();
        configure(builder);
        services.Replace(ServiceDescriptor.Singleton(new SeedSnapshotRegistration<TContext>(builder.Build())));
        services.TryAddScoped<SeedSnapshotRunner<TContext>>();
        return services;
    }
}

/// <summary>Holds the plan registered for a context type.</summary>
/// <typeparam name="TContext">Context type.</typeparam>
public sealed class SeedSnapshotRegistration<TContext>
    where TContext : DbContext
{
    /// <summary>Creates the registration.</summary>
    public SeedSnapshotRegistration(SubsetPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        Plan = plan;
    }

    /// <summary>Gets the registered plan.</summary>
    public SubsetPlan Plan { get; }
}

/// <summary>
/// Captures and applies snapshots for a DI-registered context with the registered plan.
/// </summary>
/// <typeparam name="TContext">Context type.</typeparam>
public sealed class SeedSnapshotRunner<TContext>
    where TContext : DbContext
{
    private readonly TContext _context;

    /// <summary>Creates the runner.</summary>
    public SeedSnapshotRunner(TContext context, SeedSnapshotRegistration<TContext> registration)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(registration);
        _context = context;
        Plan = registration.Plan;
    }

    /// <summary>Gets the plan used by this runner.</summary>
    public SubsetPlan Plan { get; }

    /// <summary>Captures the registered subset to a file.</summary>
    public Task<CaptureResult> CaptureAsync(string path, CancellationToken cancellationToken = default) =>
        SeedSnapshot.CaptureAsync(_context, Plan, path, cancellationToken);

    /// <summary>Captures the registered subset to a stream. The stream is left open.</summary>
    public Task<CaptureResult> CaptureAsync(Stream stream, CancellationToken cancellationToken = default) =>
        SeedSnapshot.CaptureAsync(_context, Plan, stream, cancellationToken);

    /// <summary>Applies a snapshot file using the plan's key strategy.</summary>
    public Task<ApplyResult> ApplyAsync(string path, CancellationToken cancellationToken = default) =>
        SeedSnapshot.ApplyAsync(_context, path, new ApplyOptions { KeyStrategy = Plan.KeyStrategy }, cancellationToken);

    /// <summary>
    /// Applies a snapshot file. <paramref name="configure"/> runs before the apply and starts from the plan's key
    /// strategy with all other <see cref="ApplyOptions"/> at their defaults.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="configure"/> is <c>null</c>.</exception>
    public Task<ApplyResult> ApplyAsync(string path, Action<ApplyOptions> configure, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var options = new ApplyOptions { KeyStrategy = Plan.KeyStrategy };
        configure(options);
        return SeedSnapshot.ApplyAsync(_context, path, options, cancellationToken);
    }
}
