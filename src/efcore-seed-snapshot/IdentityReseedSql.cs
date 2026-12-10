namespace EfCoreSeedSnapshot;

/// <summary>A statement with its bound values: <see cref="Sql"/> holds <c>{0}</c>, <c>{1}</c>... placeholders for <see cref="Arguments"/>.</summary>
/// <param name="Sql">Statement text. Identifiers are quoted into the text; only string values are bound.</param>
/// <param name="Arguments">Values bound to the placeholders, in order.</param>
internal sealed record ReseedStatement(string Sql, IReadOnlyList<string> Arguments);

/// <summary>
/// Builds the statements that move an identity sequence past the largest key already stored in a table.
/// Identifiers come from the EF model and are quoted per provider; no value is interpolated into the text.
/// </summary>
internal static class IdentityReseedSql
{
    /// <summary>
    /// PostgreSQL: <c>setval</c> on the sequence owned by the column, so the next insert yields a key above the table maximum.
    /// On an empty table the maximum is NULL and <c>setval</c> (strict) does nothing.
    /// </summary>
    public static ReseedStatement Npgsql(string table, string? schema, string column)
    {
        var qualified = schema is null ? DoubleQuote(table) : DoubleQuote(schema) + "." + DoubleQuote(table);
        var sql = "SELECT setval(pg_get_serial_sequence({0}, {1}), (SELECT MAX(" + DoubleQuote(column) + ") FROM " + qualified + "))";
        return new ReseedStatement(sql, [qualified, column]);
    }

    /// <summary>
    /// SQL Server: <c>DBCC CHECKIDENT ... RESEED</c> to the table maximum, executed only when the identity is currently
    /// below it. DBCC does not accept variables, so the maximum is turned into text inside the dynamic statement; it is a
    /// <c>bigint</c> read from the server, not user input.
    /// </summary>
    public static ReseedStatement SqlServer(string table, string? schema, string column)
    {
        var qualified = schema is null ? BracketQuote(table) : BracketQuote(schema) + "." + BracketQuote(table);
        var dbcc = "DBCC CHECKIDENT (" + StringLiteral(qualified) + ", RESEED, ";
        var sql = "DECLARE @max bigint = (SELECT MAX(" + BracketQuote(column) + ") FROM " + qualified + ");\n"
            + "IF @max IS NOT NULL AND IDENT_CURRENT(" + StringLiteral(qualified) + ") < @max\n"
            + "    EXEC (N" + StringLiteral(dbcc) + " + CONVERT(nvarchar(20), @max) + N')');";
        return new ReseedStatement(sql, []);
    }

    private static string DoubleQuote(string identifier) => "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    private static string BracketQuote(string identifier) => "[" + identifier.Replace("]", "]]", StringComparison.Ordinal) + "]";

    private static string StringLiteral(string text) => "'" + text.Replace("'", "''", StringComparison.Ordinal) + "'";
}
