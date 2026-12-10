using System.Text;
using System.Text.Json.Nodes;

namespace EfCoreSeedSnapshot.Tests;

public class SnapshotHeaderValidationTests
{
    private const string ValidHeader = "{\"format\":\"efcore-seed-snapshot\",\"version\":1,\"schemaHash\":\"x\",\"root\":\"r\",\"seed\":1,\"rows\":0,\"types\":{}}";

    private static MemoryStream StreamOf(string content) => new(Encoding.UTF8.GetBytes(content));

    [Theory]
    [InlineData("{\"format\":5,\"version\":1,\"schemaHash\":\"x\",\"root\":\"r\",\"seed\":1,\"rows\":0,\"types\":{}}")]
    [InlineData("{\"format\":\"efcore-seed-snapshot\",\"version\":\"1\",\"schemaHash\":\"x\",\"root\":\"r\",\"seed\":1,\"rows\":0,\"types\":{}}")]
    [InlineData("{\"format\":\"efcore-seed-snapshot\",\"version\":1,\"schemaHash\":\"x\",\"root\":\"r\",\"seed\":1,\"rows\":1.5,\"types\":{}}")]
    [InlineData("{\"format\":\"efcore-seed-snapshot\",\"version\":1,\"schemaHash\":\"x\",\"root\":\"r\",\"seed\":1,\"rows\":99999999999,\"types\":{}}")]
    [InlineData("{\"format\":\"efcore-seed-snapshot\",\"version\":1,\"schemaHash\":\"x\",\"root\":\"r\",\"seed\":1,\"rows\":0,\"types\":[]}")]
    [InlineData("{\"format\":\"efcore-seed-snapshot\",\"version\":1,\"schemaHash\":7,\"root\":\"r\",\"seed\":1,\"rows\":0,\"types\":{}}")]
    [InlineData("{\"format\":\"efcore-seed-snapshot\",\"version\":1,\"schemaHash\":\"x\",\"root\":\"r\",\"seed\":null,\"rows\":0,\"types\":{}}")]
    [InlineData("{\"format\":\"efcore-seed-snapshot\",\"version\":1,\"schemaHash\":\"x\",\"root\":\"r\",\"seed\":1,\"rows\":-1,\"types\":{}}")]
    [InlineData("{\"format\":\"efcore-seed-snapshot\",\"version\":1,\"schemaHash\":\"x\",\"root\":\"r\",\"seed\":1,\"rows\":0,\"types\":{\"A\":\"x\"}}")]
    [InlineData("{\"format\":\"efcore-seed-snapshot\",\"version\":1,\"schemaHash\":\"x\",\"root\":\"r\",\"seed\":1,\"rows\":1,\"types\":{\"A\":2}}")]
    [InlineData("[1]")]
    public async Task Read_HeaderWithWrongFieldKinds_ThrowsInvalidData(string header)
    {
        using var stream = StreamOf(header + "\n");

        await Assert.ThrowsAsync<InvalidDataException>(() => SnapshotReader.ReadAsync(stream));
    }

    [Fact]
    public async Task Read_ValidHeaderWithZeroRows_Succeeds()
    {
        using var stream = StreamOf(ValidHeader + "\n");

        var document = await SnapshotReader.ReadAsync(stream);

        Assert.Equal(0, document.Header.RowCount);
        Assert.Empty(document.Rows);
    }

    [Fact]
    public async Task Read_MutatedHeaders_OnlyThrowInvalidData()
    {
        string[] fields = ["format", "version", "schemaHash", "root", "seed", "rows", "types"];
        // A null entry deletes the field instead of replacing it.
        string?[] tokens = ["null", "true", "\"s\"", "-1", "1.5", "1e99", "[]", "{}", "99999999999", null];
        var random = new Random(12345);

        for (var i = 0; i < 2000; i++)
        {
            var header = JsonNode.Parse(ValidHeader)!.AsObject();
            var field = fields[random.Next(fields.Length)];
            var token = tokens[random.Next(tokens.Length)];
            if (token is null)
            {
                header.Remove(field);
            }
            else
            {
                header[field] = JsonNode.Parse(token);
            }

            var text = header.ToJsonString() + "\n";
            using var stream = StreamOf(text);

            var exception = await Record.ExceptionAsync(() => SnapshotReader.ReadAsync(stream));

            Assert.True(exception is null or InvalidDataException, $"Mutated header {text} threw {exception}");
        }
    }
}
