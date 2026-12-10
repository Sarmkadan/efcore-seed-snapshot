namespace EfCoreSeedSnapshot.Tests;

public class IdentityReseedSqlTests
{
    [Fact]
    public void Npgsql_QualifiesSequenceAndTableAndBindsSequenceName()
    {
        var statement = IdentityReseedSql.Npgsql("Order", "public", "Id");

        Assert.Equal("SELECT setval(pg_get_serial_sequence({0}, {1}), (SELECT MAX(\"Id\") FROM \"public\".\"Order\"))", statement.Sql);
        Assert.Equal(["\"public\".\"Order\"", "Id"], statement.Arguments);
    }

    [Fact]
    public void Npgsql_WithoutSchema_UsesSearchPath()
    {
        var statement = IdentityReseedSql.Npgsql("Order", null, "Id");

        Assert.Equal("SELECT setval(pg_get_serial_sequence({0}, {1}), (SELECT MAX(\"Id\") FROM \"Order\"))", statement.Sql);
        Assert.Equal(["\"Order\"", "Id"], statement.Arguments);
    }

    [Fact]
    public void Npgsql_DoublesQuotesInIdentifiers()
    {
        var statement = IdentityReseedSql.Npgsql("we\"ird", "sch\"ema", "co\"l");

        Assert.Equal("SELECT setval(pg_get_serial_sequence({0}, {1}), (SELECT MAX(\"co\"\"l\") FROM \"sch\"\"ema\".\"we\"\"ird\"))", statement.Sql);
        Assert.Equal(["\"sch\"\"ema\".\"we\"\"ird\"", "co\"l"], statement.Arguments);
    }

    [Fact]
    public void SqlServer_ReseedsOnlyWhenIdentityIsBehindMaximum()
    {
        var statement = IdentityReseedSql.SqlServer("Order", "dbo", "Id");

        Assert.Equal(
            "DECLARE @max bigint = (SELECT MAX([Id]) FROM [dbo].[Order]);\n"
            + "IF @max IS NOT NULL AND IDENT_CURRENT('[dbo].[Order]') < @max\n"
            + "    EXEC (N'DBCC CHECKIDENT (''[dbo].[Order]'', RESEED, ' + CONVERT(nvarchar(20), @max) + N')');",
            statement.Sql);
        Assert.Empty(statement.Arguments);
    }

    [Fact]
    public void SqlServer_WithoutSchema_UsesBareBracketedName()
    {
        var statement = IdentityReseedSql.SqlServer("Order", null, "Id");

        Assert.Contains("SELECT MAX([Id]) FROM [Order])", statement.Sql, StringComparison.Ordinal);
        Assert.Contains("IDENT_CURRENT('[Order]')", statement.Sql, StringComparison.Ordinal);
        Assert.Contains("N'DBCC CHECKIDENT (''[Order]'', RESEED, '", statement.Sql, StringComparison.Ordinal);
    }

    [Fact]
    public void SqlServer_EscapesQuotesForBothStringLevels()
    {
        var statement = IdentityReseedSql.SqlServer("o'brien", "dbo", "I]d");

        Assert.Contains("SELECT MAX([I]]d]) FROM [dbo].[o'brien])", statement.Sql, StringComparison.Ordinal);
        Assert.Contains("IDENT_CURRENT('[dbo].[o''brien]')", statement.Sql, StringComparison.Ordinal);
        Assert.Contains("N'DBCC CHECKIDENT (''[dbo].[o''''brien]'', RESEED, '", statement.Sql, StringComparison.Ordinal);
    }
}
