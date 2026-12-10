using Microsoft.EntityFrameworkCore;

namespace EfCoreSeedSnapshot;

/// <summary>
/// Implemented in an application assembly so the <c>seed-snapshot</c> command-line tool can create
/// a context and a plan without knowing the application. The class needs a public parameterless constructor.
/// </summary>
public interface ISeedSnapshotSource
{
    /// <summary>Creates a context; <paramref name="args"/> are the arguments after <c>--</c> on the command line.</summary>
    DbContext CreateContext(IReadOnlyList<string> args);

    /// <summary>Creates the plan used by <c>seed-snapshot capture</c>.</summary>
    SubsetPlan CreatePlan();
}
