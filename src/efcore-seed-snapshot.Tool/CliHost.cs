using System.Reflection;

namespace EfCoreSeedSnapshot.Tool;

/// <summary>
/// Turns exceptions that escape <see cref="CliApp.RunAsync"/> into an exit code and an <c>error:</c> line.
/// </summary>
internal static class CliHost
{
    /// <summary>Set to <c>1</c> to also write the full exception, including its stack trace, to the error writer.</summary>
    internal const string TraceVariable = "SEED_SNAPSHOT_TRACE";

    /// <summary>
    /// Runs the command. Cancellation writes <c>cancelled</c> and returns 130; any other unhandled exception is
    /// written as <c>error: {type}: {message}</c> with <c>TargetInvocationException</c> and single-exception
    /// <c>AggregateException</c> wrappers removed, and returns 1.
    /// </summary>
    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        try
        {
            return await CliApp.RunAsync(args, output, error, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await error.WriteLineAsync("cancelled").ConfigureAwait(false);
            return 130;
        }
        catch (Exception ex)
        {
            var root = Unwrap(ex);
            await error.WriteLineAsync($"error: {root.GetType().Name}: {root.Message}").ConfigureAwait(false);
            if (Environment.GetEnvironmentVariable(TraceVariable) == "1")
            {
                await error.WriteLineAsync(ex.ToString()).ConfigureAwait(false);
            }

            return 1;
        }
    }

    private static Exception Unwrap(Exception ex)
    {
        var current = ex;
        while (true)
        {
            if (current is TargetInvocationException { InnerException: { } inner })
            {
                current = inner;
            }
            else if (current is AggregateException { InnerExceptions.Count: 1 } aggregate)
            {
                current = aggregate.InnerExceptions[0];
            }
            else
            {
                return current;
            }
        }
    }
}
