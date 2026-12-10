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
    public static IServiceCollection AddSeedSnapshot<TContext>(this IServiceCollection services, Action<SubsetPlanBuilder> configure)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);
        var builder = new SubsetPlanBuilder();
        configure(builder);
        services.AddSingleton(new SeedSnapshotRegistration<TContext>(builder.Build()));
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

    /// <summary>Applies a snapshot file using the plan's key strategy.</summary>
    public Task<ApplyResult> ApplyAsync(string path, CancellationToken cancellationToken = default) =>
        SeedSnapshot.ApplyAsync(_context, path, new ApplyOptions { KeyStrategy = Plan.KeyStrategy }, cancellationToken);
}
