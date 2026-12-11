using System.Text;
using System.Text.Json;

namespace EfCoreSeedSnapshot.Tests;

public class SnapshotFormatPropertyTests
{
    private const string Letters = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ";

    private static readonly string[] EntityTypes = ["Shop.Customer", "Shop.Order", "Shop.Order#Line", "Shop.Café"];

    private static readonly string[] StringPieces =
    [
        "",
        "plain text",
        "line one\nline two",
        "crlf\r\nend",
        "tab\tseparated",
        "nul\u0000inside",
        "control\u0001\u001F",
        "next line\u0085end",
        "line\u2028separator\u2029paragraph",
        "back\\slash",
        "quote \"quoted\"",
        "<b>&amp;</b>",
        "emoji 😀 and 👨‍👩‍👧",
        "漢字かな한국어",
        "Zoë Ünal",
    ];

    private static readonly object?[] NumericValues =
    [
        null,
        true,
        false,
        int.MinValue,
        int.MaxValue,
        long.MinValue,
        long.MaxValue,
        79228162514264337593543950335m,
        0.000000001m,
        1e-300,
        double.MaxValue,
    ];

    /// <summary>Runs one seeded case; a failure is rethrown with the seed so it can be reproduced.</summary>
    private static void ForEachSeed(int first, int last, Action<int> check)
    {
        for (var seed = first; seed <= last; seed++)
        {
            try
            {
                check(seed);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                throw new InvalidOperationException($"Property case failed for seed {seed}: {ex.Message}", ex);
            }
        }
    }

    private static SeedSnapshotDocument RandomDocument(Random random)
    {
        var rows = new List<SnapshotRow>();
        var rowCount = random.Next(0, 41);
        for (var i = 0; i < rowCount; i++)
        {
            rows.Add(RandomRow(random, depth: 0));
        }

        var types = rows
            .GroupBy(row => row.EntityType, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        var root = rows.Count > 0 ? rows[0].EntityType : EntityTypes[0];
        var header = new SnapshotHeader(
            SnapshotHeader.CurrentVersion,
            random.Next().ToString("x", System.Globalization.CultureInfo.InvariantCulture),
            root,
            random.Next(),
            rows.Count,
            types);
        return new SeedSnapshotDocument(header, rows);
    }

    private static SnapshotRow RandomRow(Random random, int depth)
    {
        var row = new SnapshotRow(EntityTypes[random.Next(EntityTypes.Length)]);
        var valueCount = random.Next(0, 9);
        for (var i = 0; i < valueCount; i++)
        {
            row.Values[RandomPropertyName(random)] = RandomValue(random);
        }

        if (depth < 3)
        {
            var ownedCount = random.Next(0, 3);
            for (var i = 0; i < ownedCount; i++)
            {
                row.Owned[RandomPropertyName(random)] = random.Next(5) == 0 ? null : RandomRow(random, depth + 1);
            }
        }

        return row;
    }

    private static string RandomPropertyName(Random random)
    {
        var builder = new StringBuilder();
        var length = random.Next(1, 7);
        for (var i = 0; i < length; i++)
        {
            var roll = random.Next(20);
            builder.Append(roll switch
            {
                0 => 'é',
                1 => '"',
                2 => ' ',
                _ => Letters[random.Next(Letters.Length)],
            });
        }

        return builder.ToString();
    }

    private static JsonElement RandomValue(Random random)
    {
        if (random.Next(2) == 0)
        {
            return JsonSerializer.SerializeToElement(NumericValues[random.Next(NumericValues.Length)]);
        }

        var builder = new StringBuilder();
        var pieces = random.Next(0, 5);
        for (var i = 0; i < pieces; i++)
        {
            builder.Append(StringPieces[random.Next(StringPieces.Length)]);
        }

        return JsonSerializer.SerializeToElement(builder.ToString());
    }

    private static byte[] WriteToBytes(SeedSnapshotDocument document)
    {
        using var stream = new MemoryStream();
        SnapshotWriter.WriteAsync(stream, document).GetAwaiter().GetResult();
        return stream.ToArray();
    }

    private static SeedSnapshotDocument ReadFromBytes(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        return SnapshotReader.ReadAsync(stream).GetAwaiter().GetResult();
    }

    private static void AssertSameRows(IReadOnlyList<SnapshotRow> expected, IReadOnlyList<SnapshotRow> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        for (var i = 0; i < expected.Count; i++)
        {
            AssertSameRow(expected[i], actual[i]);
        }
    }

    private static void AssertSameRow(SnapshotRow? expected, SnapshotRow? actual)
    {
        if (expected is null)
        {
            Assert.Null(actual);
            return;
        }

        Assert.NotNull(actual);
        Assert.Equal(expected.EntityType, actual.EntityType);
        Assert.Equal(expected.Values.Keys, actual.Values.Keys);
        foreach (var pair in expected.Values)
        {
            Assert.True(JsonElement.DeepEquals(pair.Value, actual.Values[pair.Key]), $"Value '{pair.Key}' changed in round trip.");
        }

        Assert.Equal(expected.Owned.Keys, actual.Owned.Keys);
        foreach (var pair in expected.Owned)
        {
            AssertSameRow(pair.Value, actual.Owned[pair.Key]);
        }
    }

    [Fact]
    public void RoundTrip_RandomDocuments_PreserveEverything()
    {
        ForEachSeed(1, 300, seed =>
        {
            var document = RandomDocument(new Random(seed));

            var read = ReadFromBytes(WriteToBytes(document));

            Assert.Equal(document.Header.RowCount, read.Header.RowCount);
            Assert.Equal(
                document.Header.Types.OrderBy(pair => pair.Key, StringComparer.Ordinal),
                read.Header.Types.OrderBy(pair => pair.Key, StringComparer.Ordinal));
            AssertSameRows(document.Rows, read.Rows);
        });
    }

    [Fact]
    public void Write_RandomDocuments_OneLinePerRowAndTrailingNewline()
    {
        ForEachSeed(1, 300, seed =>
        {
            var document = RandomDocument(new Random(seed));

            var bytes = WriteToBytes(document);

            Assert.Equal((byte)'\n', bytes[^1]);
            Assert.DoesNotContain((byte)'\r', bytes);
            Assert.False(bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }), "Output starts with a UTF-8 BOM.");

            var lines = Encoding.UTF8.GetString(bytes).Split('\n');
            Assert.Equal(string.Empty, lines[^1]);
            var content = lines[..^1];
            Assert.Equal(document.Rows.Count + 1, content.Length);
            Assert.All(content, line => Assert.NotEmpty(line));
            Assert.All(content, line => JsonDocument.Parse(line).Dispose());
        });
    }

    [Fact]
    public void Write_IsIndependentOfInsertionOrder()
    {
        var pairs = new[] { ("Zeta", 1), ("Alpha", 2), ("Mid", 3), ("beta", 4), ("Ärger", 5) };
        var header = new SnapshotHeader(SnapshotHeader.CurrentVersion, "h", "Shop.Customer", 1, 2,
            new Dictionary<string, int> { ["Shop.Customer"] = 2 });

        var first = WriteToBytes(new SeedSnapshotDocument(header, [BuildRow(pairs), BuildRow(pairs)]));
        var second = WriteToBytes(new SeedSnapshotDocument(header, [BuildRow(pairs.Reverse()), BuildRow(pairs.Reverse())]));

        Assert.Equal(first, second);
    }

    private static SnapshotRow BuildRow(IEnumerable<(string Name, int Value)> pairs)
    {
        var row = new SnapshotRow("Shop.Customer");
        foreach (var (name, value) in pairs)
        {
            row.Values[name] = JsonSerializer.SerializeToElement(value);
        }

        return row;
    }

    [Fact]
    public void WriteReadWrite_IsByteStable()
    {
        ForEachSeed(1, 100, seed =>
        {
            var document = RandomDocument(new Random(seed));
            var first = WriteToBytes(document);

            var second = WriteToBytes(ReadFromBytes(first));

            Assert.Equal(first, second);
        });
    }

    [Fact]
    public void RoundTrip_LargeDocument_CrossesFlushThreshold()
    {
        const int rowCount = 2000;
        var rows = new List<SnapshotRow>(rowCount);
        for (var i = 0; i < rowCount; i++)
        {
            var row = new SnapshotRow("Shop.Customer");
            row.Values["Note"] = JsonSerializer.SerializeToElement($"{i:D5}" + new string('x', 195));
            rows.Add(row);
        }

        var header = new SnapshotHeader(SnapshotHeader.CurrentVersion, "h", "Shop.Customer", 1, rowCount,
            new Dictionary<string, int> { ["Shop.Customer"] = rowCount });

        var read = ReadFromBytes(WriteToBytes(new SeedSnapshotDocument(header, rows)));

        Assert.Equal(rowCount, read.Rows.Count);
        Assert.Equal($"{rowCount - 1:D5}" + new string('x', 195), read.Rows[^1].Values["Note"].GetString());
        AssertSameRows(rows, read.Rows);
    }
}
