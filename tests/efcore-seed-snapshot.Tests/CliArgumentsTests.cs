using EfCoreSeedSnapshot.Tool;

namespace EfCoreSeedSnapshot.Tests;

public class CliArgumentsTests
{
    private const int FuzzIterations = 5000;

    private static readonly string[] FuzzVocabulary =
    [
        "capture", "apply", "inspect", "--", "-a", "--assembly", "-o", "--output", "-i", "--input",
        "-s", "--source", "--remap-keys", "--no-verify", "x.dll", "s.jsonl", "-", "--x", "", "Ünï cödé",
    ];

    public static TheoryData<string[], string> InvalidArguments => new()
    {
        { [], "No command given" },
        { ["export"], "Unknown command 'export'" },
        { ["capture", "--output"], "Option --output requires a value" },
        { ["capture", "-a", "--output", "x"], "Option -a requires a value" },
        { ["capture", "-a", "x.dll"], "'capture' requires a snapshot path" },
        { ["apply", "-i", "s.jsonl"], "'apply' requires --assembly" },
        { ["capture", "-a", "x.dll", "-i", "s.jsonl"], "Unexpected argument '-i' for 'capture'" },
        { ["apply", "-a", "x.dll", "-o", "s.jsonl"], "Unexpected argument '-o' for 'apply'" },
        { ["capture", "-a", "x.dll", "-o", "o.jsonl", "--remap-keys"], "Unexpected argument '--remap-keys'" },
        { ["inspect", "a.jsonl", "b.jsonl"], "Unexpected argument 'b.jsonl'" },
        { ["inspect"], "requires a snapshot path" },
    };

    [Fact]
    public void Parse_Capture_AllOptions()
    {
        var parsed = CliArguments.Parse(["capture", "-a", "app.dll", "-o", "out.jsonl", "-s", "My.Source"]);

        Assert.Equal("capture", parsed.Command);
        Assert.Equal("app.dll", parsed.AssemblyPath);
        Assert.Equal("out.jsonl", parsed.SnapshotPath);
        Assert.Equal("My.Source", parsed.SourceType);
        Assert.Equal(KeyStrategy.Preserve, parsed.KeyStrategy);
        Assert.True(parsed.VerifySchema);
        Assert.False(parsed.Verify);
        Assert.Empty(parsed.Passthrough);
    }

    [Fact]
    public void Parse_Inspect_PositionalPath()
    {
        var parsed = CliArguments.Parse(["inspect", "a.jsonl"]);

        Assert.Equal("inspect", parsed.Command);
        Assert.Equal("a.jsonl", parsed.SnapshotPath);
        Assert.Null(parsed.AssemblyPath);
        Assert.False(parsed.Verify);
    }

    [Fact]
    public void Parse_Passthrough_IsVerbatimIncludingOptionsAndEmptyStrings()
    {
        var parsed = CliArguments.Parse(["apply", "-a", "x.dll", "-i", "s.jsonl", "--", "--remap-keys", "", "--", "Server=.;Database=x"]);

        string[] expected = ["--remap-keys", "", "--", "Server=.;Database=x"];
        Assert.Equal(expected, parsed.Passthrough);
        Assert.Equal(KeyStrategy.Preserve, parsed.KeyStrategy);
    }

    [Fact]
    public void Parse_ValueMayStartWithSingleDash()
    {
        var parsed = CliArguments.Parse(["capture", "-a", "-weird.dll", "-o", "o.jsonl"]);

        Assert.Equal("-weird.dll", parsed.AssemblyPath);
        Assert.Equal("o.jsonl", parsed.SnapshotPath);
    }

    [Theory]
    [MemberData(nameof(InvalidArguments))]
    public void Parse_Invalid_ThrowsUsageWithMessage(string[] args, string expectedFragment)
    {
        var ex = Assert.Throws<CliUsageException>(() => CliArguments.Parse(args));

        Assert.Contains(expectedFragment, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_DuplicateOption_LastValueWins()
    {
        var parsed = CliArguments.Parse(["capture", "-a", "x.dll", "-o", "one", "-o", "two"]);

        Assert.Equal("two", parsed.SnapshotPath);
    }

    [Fact]
    public void Parse_RandomTokenSequences_OnlyThrowUsageException()
    {
        var random = new Random(4242);
        for (var iteration = 0; iteration < FuzzIterations; iteration++)
        {
            var length = random.Next(0, 9);
            var args = new string[length];
            for (var j = 0; j < length; j++)
            {
                args[j] = FuzzVocabulary[random.Next(FuzzVocabulary.Length)];
            }

            var description = "[" + string.Join(", ", args.Select(a => "\"" + a + "\"")) + "]";
            CliArguments parsed;
            try
            {
                parsed = CliArguments.Parse(args);
            }
            catch (CliUsageException)
            {
                continue;
            }
            catch (Exception ex)
            {
                Assert.Fail($"Parse threw {ex.GetType().FullName} for {description}: {ex.Message}");
                return;
            }

            Assert.True(
                parsed.Command is "capture" or "apply" or "inspect",
                $"Unexpected command '{parsed.Command}' for {description}.");
            Assert.True(parsed.SnapshotPath is not null, $"SnapshotPath is null for {description}.");
            Assert.True(
                parsed.Command == "inspect" || parsed.AssemblyPath is not null,
                $"AssemblyPath is null for {description}.");
        }
    }
}
