namespace EfCoreSeedSnapshot.Tool;

/// <summary>
/// Parsed command line of the <c>seed-snapshot</c> tool.
/// </summary>
internal sealed record CliArguments(
    string Command,
    string? AssemblyPath,
    string? SnapshotPath,
    string? SourceType,
    KeyStrategy KeyStrategy,
    bool VerifySchema,
    IReadOnlyList<string> Passthrough,
    bool Verify)
{
    public const string Usage = """
        Usage:
          seed-snapshot capture --assembly <app.dll> --output <file.jsonl> [--source <type>] [-- <args>]
          seed-snapshot apply   --assembly <app.dll> --input <file.jsonl> [--source <type>] [--remap-keys] [--no-verify] [-- <args>]
          seed-snapshot inspect <file.jsonl> [--verify]

        The assembly must contain a public class implementing EfCoreSeedSnapshot.ISeedSnapshotSource.
        Arguments after -- are passed to ISeedSnapshotSource.CreateContext.
        """;

    public static CliArguments Parse(IReadOnlyList<string> args)
    {
        if (args.Count == 0)
        {
            throw new CliUsageException("No command given.");
        }

        var command = args[0];
        if (command is not ("capture" or "apply" or "inspect"))
        {
            throw new CliUsageException($"Unknown command '{command}'.");
        }

        string? assembly = null;
        string? path = null;
        string? source = null;
        var strategy = KeyStrategy.Preserve;
        var verify = true;
        var fullCheck = false;
        var passthrough = new List<string>();
        for (var i = 1; i < args.Count; i++)
        {
            var arg = args[i];
            switch (arg)
            {
                case "--":
                    passthrough.AddRange(args.Skip(i + 1));
                    i = args.Count;
                    break;
                case "--assembly" or "-a":
                    assembly = Value(args, ref i, arg);
                    break;
                case "--output" or "-o" when command == "capture":
                    path = Value(args, ref i, arg);
                    break;
                case "--input" or "-i" when command == "apply":
                    path = Value(args, ref i, arg);
                    break;
                case "--source" or "-s":
                    source = Value(args, ref i, arg);
                    break;
                case "--remap-keys" when command == "apply":
                    strategy = KeyStrategy.Remap;
                    break;
                case "--no-verify" when command == "apply":
                    verify = false;
                    break;
                case "--verify" when command == "inspect":
                    fullCheck = true;
                    break;
                default:
                    if (command == "inspect" && path is null && !arg.StartsWith('-'))
                    {
                        path = arg;
                        break;
                    }

                    throw new CliUsageException($"Unexpected argument '{arg}' for '{command}'.");
            }
        }

        if (path is null)
        {
            throw new CliUsageException($"'{command}' requires a snapshot path.");
        }

        if (command != "inspect" && assembly is null)
        {
            throw new CliUsageException($"'{command}' requires --assembly.");
        }

        return new CliArguments(command, assembly, path, source, strategy, verify, passthrough, fullCheck);
    }

    private static string Value(IReadOnlyList<string> args, ref int i, string name)
    {
        if (i + 1 >= args.Count || args[i + 1].StartsWith("--", StringComparison.Ordinal))
        {
            throw new CliUsageException($"Option {name} requires a value.");
        }

        i++;
        return args[i];
    }
}

/// <summary>Invalid command line.</summary>
internal sealed class CliUsageException(string message) : Exception(message);
