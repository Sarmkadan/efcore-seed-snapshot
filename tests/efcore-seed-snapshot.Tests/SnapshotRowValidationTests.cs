using System.Text;
using System.Text.Json.Nodes;

namespace EfCoreSeedSnapshot.Tests;

public class SnapshotRowValidationTests
{
    private const string ValidRow =
        "{\"type\":\"Shop.Customer\",\"values\":{\"Id\":7,\"Name\":\"Ann\"},\"owned\":{" +
        "\"Address\":{\"type\":\"Shop.Customer.Address#Address\",\"values\":{\"City\":\"Hamburg\"}},\"Billing\":null}}";

    private static string HeaderLine(long rows) =>
        $"{{\"format\":\"efcore-seed-snapshot\",\"version\":1,\"schemaHash\":\"abc\",\"root\":\"Shop.Customer\",\"seed\":3,\"rows\":{rows}}}";

    private static string Snapshot(string row) => HeaderLine(1) + "\n" + row + "\n";

    private static async Task<SeedSnapshotDocument> ReadTextAsync(string text)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(text));
        return await SnapshotReader.ReadAsync(stream);
    }

    [Theory]
    [InlineData(@"[1,2]")]
    [InlineData(@"5")]
    [InlineData(@"{""type"":5,""values"":{}}")]
    [InlineData(@"{""type"":""T"",""values"":[]}")]
    [InlineData(@"{""type"":""T"",""values"":{},""owned"":[]}")]
    [InlineData(@"{""type"":""T"",""values"":{},""owned"":{""A"":5}}")]
    public async Task Read_RowWithWrongShape_ThrowsInvalidDataWithLineNumber(string row)
    {
        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => ReadTextAsync(Snapshot(row)));

        Assert.Contains("line 2", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Read_HugeDeclaredRowCount_ReportsTruncation()
    {
        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => ReadTextAsync(HeaderLine(2_000_000_000) + "\n"));

        Assert.Contains("truncated", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Read_BlankLinesBetweenRows_AreIgnored()
    {
        var text = HeaderLine(2) + "\n\n \r\n" + ValidRow + "\n\n \r\n" + ValidRow + "\n";

        var document = await ReadTextAsync(text);

        Assert.Equal(2, document.Rows.Count);
    }

    [Fact]
    public async Task Read_MutatedRows_OnlyThrowInvalidData()
    {
        var random = new Random(777);
        string[] replacements = ["null", "1", "\"x\"", "[]", "{}", "true"];

        for (var i = 0; i < 2000; i++)
        {
            var root = JsonNode.Parse(ValidRow)!.AsObject();
            var replacement = JsonNode.Parse(replacements[random.Next(replacements.Length)]);
            switch (random.Next(4))
            {
                case 0:
                    root["type"] = replacement;
                    break;
                case 1:
                    root["values"] = replacement;
                    break;
                case 2:
                    root["owned"] = replacement;
                    break;
                default:
                    var owned = root["owned"]!.AsObject();
                    var keys = owned.Select(property => property.Key).ToArray();
                    owned[keys[random.Next(keys.Length)]] = replacement;
                    break;
            }

            try
            {
                await ReadTextAsync(Snapshot(root.ToJsonString()));
            }
            catch (InvalidDataException)
            {
                // Expected for malformed shapes; any other exception fails the test.
            }
        }
    }
}
