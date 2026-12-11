using System.Text.Json;
using EfCoreSeedSnapshot.Tool;
using Microsoft.EntityFrameworkCore;

namespace EfCoreSeedSnapshot.Tests
{
    public sealed class SourceA : ISeedSnapshotSource
    {
        public DbContext CreateContext(IReadOnlyList<string> args) => throw new NotSupportedException();

        public SubsetPlan CreatePlan() => throw new NotSupportedException();
    }

    public sealed class SourceB : ISeedSnapshotSource
    {
        public DbContext CreateContext(IReadOnlyList<string> args) => throw new NotSupportedException();

        public SubsetPlan CreatePlan() => throw new NotSupportedException();
    }

    public abstract class AbstractSource : ISeedSnapshotSource
    {
        public abstract DbContext CreateContext(IReadOnlyList<string> args);

        public abstract SubsetPlan CreatePlan();
    }

    public sealed class NoDefaultCtorSource(string label) : ISeedSnapshotSource
    {
        public string Label { get; } = label;

        public DbContext CreateContext(IReadOnlyList<string> args) => throw new NotSupportedException();

        public SubsetPlan CreatePlan() => throw new NotSupportedException();
    }

    public sealed class PrivateCtorSource : ISeedSnapshotSource
    {
        private PrivateCtorSource()
        {
        }

        public DbContext CreateContext(IReadOnlyList<string> args) => throw new NotSupportedException();

        public SubsetPlan CreatePlan() => throw new NotSupportedException();
    }

    /// <summary>
    /// Fails in <see cref="CreateContext"/> with the received arguments as JSON, so the CLI prints them on the error line.
    /// The assembly is loaded into its own collectible context, so a static field would not be visible to the test.
    /// </summary>
    public sealed class RecordingSource : ISeedSnapshotSource
    {
        public DbContext CreateContext(IReadOnlyList<string> args) =>
            throw new InvalidOperationException(JsonSerializer.Serialize(args.ToArray()));

        public SubsetPlan CreatePlan() => throw new NotSupportedException();
    }

    namespace NamespaceOne
    {
        public sealed class Dup : ISeedSnapshotSource
        {
            public DbContext CreateContext(IReadOnlyList<string> args) => throw new NotSupportedException();

            public SubsetPlan CreatePlan() => throw new NotSupportedException();
        }
    }

    namespace NamespaceTwo
    {
        public sealed class Dup : ISeedSnapshotSource
        {
            public DbContext CreateContext(IReadOnlyList<string> args) => throw new NotSupportedException();

            public SubsetPlan CreatePlan() => throw new NotSupportedException();
        }
    }

    public sealed class CliSourceDiscoveryTests : IDisposable
    {
        private const string SeveralPrefix = "Several ISeedSnapshotSource implementations found; choose one with --source: ";

        private readonly string _directory = Path.Combine(Path.GetTempPath(), "efcore-seed-snapshot-tests", Guid.NewGuid().ToString("N"));
        private readonly string _assembly = typeof(CliSourceDiscoveryTests).Assembly.Location;

        public CliSourceDiscoveryTests()
        {
            Directory.CreateDirectory(_directory);
        }

        public void Dispose()
        {
            Directory.Delete(_directory, recursive: true);
        }

        [Fact]
        public void LoadSource_NoTypeName_ListsAllCandidatesSortedByFullName()
        {
            var message = Assert.Throws<InvalidOperationException>(() => CliApp.LoadSource(_assembly, null)).Message;

            Assert.StartsWith(SeveralPrefix, message, StringComparison.Ordinal);
            var names = message[SeveralPrefix.Length..].Split(", ");
            foreach (var expected in new[]
            {
                typeof(SourceA).FullName!,
                typeof(SourceB).FullName!,
                typeof(FileShopSource).FullName!,
                typeof(RecordingSource).FullName!,
                typeof(NamespaceOne.Dup).FullName!,
                typeof(NamespaceTwo.Dup).FullName!,
            })
            {
                Assert.Contains(expected, names);
            }

            Assert.Equal(names.OrderBy(n => n, StringComparer.Ordinal), names);
        }

        [Fact]
        public void LoadSource_NoTypeName_ExcludesAbstractAndUnconstructableCandidates()
        {
            var message = Assert.Throws<InvalidOperationException>(() => CliApp.LoadSource(_assembly, null)).Message;

            Assert.DoesNotContain(typeof(AbstractSource).FullName!, message, StringComparison.Ordinal);
            Assert.DoesNotContain(typeof(NoDefaultCtorSource).FullName!, message, StringComparison.Ordinal);
            Assert.DoesNotContain(typeof(PrivateCtorSource).FullName!, message, StringComparison.Ordinal);
        }

        [Fact]
        public void LoadSource_ByShortName_ReturnsThatType()
        {
            using var loaded = CliApp.LoadSource(_assembly, nameof(SourceA));

            Assert.Equal(typeof(SourceA).FullName, loaded.Source.GetType().FullName);
        }

        [Fact]
        public void LoadSource_ByFullName_ReturnsThatType()
        {
            using var loaded = CliApp.LoadSource(_assembly, typeof(SourceB).FullName);

            Assert.Equal(typeof(SourceB).FullName, loaded.Source.GetType().FullName);
        }

        [Fact]
        public void LoadSource_UnknownName_ThrowsNamedNoImplementation()
        {
            var ex = Assert.Throws<InvalidOperationException>(() => CliApp.LoadSource(_assembly, "NoSuchSource"));

            Assert.Contains("No ISeedSnapshotSource named NoSuchSource found in", ex.Message, StringComparison.Ordinal);
            Assert.Contains("Available sources: ", ex.Message, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData(nameof(AbstractSource))]
        [InlineData(nameof(NoDefaultCtorSource))]
        [InlineData(nameof(PrivateCtorSource))]
        public void LoadSource_AbstractOrNoDefaultConstructor_AreNotCandidates(string name)
        {
            var ex = Assert.Throws<InvalidOperationException>(() => CliApp.LoadSource(_assembly, name));

            Assert.Contains("No ISeedSnapshotSource named " + name + " found in", ex.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void LoadSource_NameMatchingTwoTypesInDifferentNamespaces_IsAmbiguousByShortNameButResolvableByFullName()
        {
            var ambiguous = Assert.Throws<InvalidOperationException>(() => CliApp.LoadSource(_assembly, "Dup")).Message;

            Assert.StartsWith(SeveralPrefix, ambiguous, StringComparison.Ordinal);
            Assert.Contains(typeof(NamespaceOne.Dup).FullName!, ambiguous, StringComparison.Ordinal);
            Assert.Contains(typeof(NamespaceTwo.Dup).FullName!, ambiguous, StringComparison.Ordinal);

            using var first = CliApp.LoadSource(_assembly, typeof(NamespaceOne.Dup).FullName);
            using var second = CliApp.LoadSource(_assembly, typeof(NamespaceTwo.Dup).FullName);

            Assert.Equal(typeof(NamespaceOne.Dup).FullName, first.Source.GetType().FullName);
            Assert.Equal(typeof(NamespaceTwo.Dup).FullName, second.Source.GetType().FullName);
        }

        [Fact]
        public void LoadSource_MissingFile_Throws()
        {
            var path = Path.Combine(_directory, "missing.dll");

            var ex = Assert.Throws<InvalidOperationException>(() => CliApp.LoadSource(path, null));

            Assert.Contains("does not exist", ex.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task LoadSource_FileThatIsNotAnAssembly_ThrowsBadImageFormatThroughCli()
        {
            var path = Path.Combine(_directory, "x.dll");
            await File.WriteAllTextAsync(path, "this is not a managed assembly");
            using var output = new StringWriter();
            using var error = new StringWriter();

            var code = await CliApp.RunAsync(["capture", "--assembly", path, "--output", Path.Combine(_directory, "x.jsonl")], output, error);

            Assert.Equal(1, code);
            Assert.Contains("error:", error.ToString(), StringComparison.Ordinal);
        }

        [Fact]
        public async Task Cli_Passthrough_ReachesCreateContext()
        {
            using var output = new StringWriter();
            using var error = new StringWriter();

            var code = await CliApp.RunAsync(
                ["capture", "--assembly", _assembly, "--source", nameof(RecordingSource), "--output", Path.Combine(_directory, "x.jsonl"), "--", "a", "b", "c d"],
                output,
                error);

            Assert.Equal(1, code);
            var message = error.ToString().Trim();
            Assert.StartsWith("error: ", message, StringComparison.Ordinal);
            var recorded = JsonSerializer.Deserialize<string[]>(message["error: ".Length..]);
            Assert.Equal(["a", "b", "c d"], recorded!);
        }
    }
}
