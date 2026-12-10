using System.Text;
using System.Text.Json;

namespace EfCoreSeedSnapshot.Tests;

public class SnapshotFormatTests
{
    private static SeedSnapshotDocument Sample()
    {
        var row = new SnapshotRow("Shop.Customer");
        row.Values["Name"] = JsonSerializer.SerializeToElement("Zoë \"Z\" Ünal");
        row.Values["Id"] = JsonSerializer.SerializeToElement(7);
        row.Values["Phone"] = JsonSerializer.SerializeToElement<string?>(null);
        var address = new SnapshotRow("Shop.Customer.Address#Address");
        address.Values["City"] = JsonSerializer.SerializeToElement("Hamburg");
        row.Owned["Address"] = address;
        row.Owned["Billing"] = null;
        var header = new SnapshotHeader(1, "abc", "Shop.Customer", 3, 1, new Dictionary<string, int> { ["Shop.Customer"] = 1 });
        return new SeedSnapshotDocument(header, [row]);
    }

    private static async Task<string> WriteToStringAsync(SeedSnapshotDocument document)
    {
        using var stream = new MemoryStream();
        await SnapshotWriter.WriteAsync(stream, document);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    [Fact]
    public async Task Write_ProducesHeaderAndOneSortedLinePerRow()
    {
        var text = await WriteToStringAsync(Sample());
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(2, lines.Length);
        Assert.StartsWith("{\"format\":\"efcore-seed-snapshot\",\"version\":1", lines[0], StringComparison.Ordinal);
        Assert.True(lines[1].IndexOf("\"Id\"", StringComparison.Ordinal) < lines[1].IndexOf("\"Name\"", StringComparison.Ordinal));
        Assert.Contains("Zoë", lines[1], StringComparison.Ordinal);
        Assert.EndsWith("\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RoundTrip_PreservesValuesAndOwnedRows()
    {
        using var stream = new MemoryStream();
        await SnapshotWriter.WriteAsync(stream, Sample());
        stream.Position = 0;

        var read = await SnapshotReader.ReadAsync(stream);

        var row = Assert.Single(read.Rows);
        Assert.Equal("Shop.Customer", row.EntityType);
        Assert.Equal(7, row.Values["Id"].GetInt32());
        Assert.Equal("Zoë \"Z\" Ünal", row.Values["Name"].GetString());
        Assert.Equal(JsonValueKind.Null, row.Values["Phone"].ValueKind);
        Assert.Equal("Hamburg", row.Owned["Address"]!.Values["City"].GetString());
        Assert.Null(row.Owned["Billing"]);
        Assert.Equal(3, read.Header.Seed);
        Assert.Equal(1, read.Header.Types["Shop.Customer"]);
    }

    [Fact]
    public async Task Write_SameDocumentTwice_IsByteIdentical()
    {
        Assert.Equal(await WriteToStringAsync(Sample()), await WriteToStringAsync(Sample()));
    }

    [Fact]
    public async Task Read_TruncatedFile_Throws()
    {
        var text = await WriteToStringAsync(Sample());
        var headerOnly = text[..(text.IndexOf('\n', StringComparison.Ordinal) + 1)];
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(headerOnly));

        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => SnapshotReader.ReadAsync(stream));
        Assert.Contains("truncated", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{\"format\":\"something-else\",\"version\":1}")]
    [InlineData("{\"format\":\"efcore-seed-snapshot\",\"version\":99,\"schemaHash\":\"x\",\"root\":\"r\",\"seed\":1,\"rows\":0}")]
    public async Task Read_InvalidHeader_Throws(string content)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(content));

        await Assert.ThrowsAsync<InvalidDataException>(() => SnapshotReader.ReadAsync(stream));
    }
}
