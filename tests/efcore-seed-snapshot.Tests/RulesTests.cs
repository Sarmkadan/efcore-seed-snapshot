namespace EfCoreSeedSnapshot.Tests;

public class RulesTests
{
    private static readonly AnonymizationContext Context = new(1, "Customer", "Email");

    [Fact]
    public void FakeEmail_IsDeterministicAndUsesReservedDomain()
    {
        var first = (string)Rules.FakeEmail.Apply("maria@rossi.it", Context)!;
        var second = (string)Rules.FakeEmail.Apply("maria@rossi.it", Context with { EntityType = "Other", Property = "Mail" })!;

        Assert.Equal(first, second);
        Assert.EndsWith("@example.com", first, StringComparison.Ordinal);
        Assert.DoesNotContain("rossi.it", first, StringComparison.Ordinal);
    }

    [Fact]
    public void FakeEmail_DependsOnSeed()
    {
        var values = Enumerable.Range(1, 20).Select(seed => (string)Rules.FakeEmail.Apply("maria@rossi.it", Context with { Seed = seed })!).Distinct().Count();

        Assert.True(values > 10);
    }

    [Fact]
    public void Rules_PreserveNull()
    {
        Assert.Null(Rules.FakeName.Apply(null, Context));
        Assert.Null(Rules.Hash.Apply(null, Context));
        Assert.Null(Rules.KeepFormat.Apply(null, Context));
    }

    [Fact]
    public void Hash_IsStableHexAndSeedKeyed()
    {
        var a = (string)Rules.Hash.Apply("secret", Context)!;

        Assert.Equal(a, Rules.Hash.Apply("secret", Context));
        Assert.Matches("^[0-9a-f]{16}$", a);
        Assert.NotEqual(a, Rules.Hash.Apply("secret", Context with { Seed = 2 }));
    }

    [Fact]
    public void KeepFormat_KeepsShapeButChangesCharacters()
    {
        const string iban = "DE89 3704-0044 0532 0130 00";
        var result = (string)Rules.KeepFormat.Apply(iban, Context)!;

        Assert.Equal(iban.Length, result.Length);
        Assert.NotEqual(iban, result);
        for (var i = 0; i < iban.Length; i++)
        {
            Assert.Equal(char.IsDigit(iban[i]), char.IsDigit(result[i]));
            Assert.Equal(char.IsUpper(iban[i]), char.IsUpper(result[i]));
            if (!char.IsLetterOrDigit(iban[i]))
            {
                Assert.Equal(iban[i], result[i]);
            }
        }
    }

    [Fact]
    public void KeepFormat_ScramblesNonAsciiDigits()
    {
        const string input = "١٢٣-１２";
        var result = (string)Rules.KeepFormat.Apply(input, Context)!;

        Assert.Equal(input.Length, result.Length);
        Assert.Equal('-', result[3]);
        for (var i = 0; i < input.Length; i++)
        {
            if (i == 3)
            {
                continue;
            }

            Assert.True(char.IsDigit(result[i]));
            Assert.NotEqual(input[i], result[i]);
        }
    }

    [Fact]
    public void KeepFormat_NonAsciiLetters_KeepCaseAndStayValidUtf16()
    {
        const string input = "Иван Müller";
        var result = (string)Rules.KeepFormat.Apply(input, Context)!;

        Assert.False(string.IsNullOrEmpty(result));
        Assert.DoesNotContain(result, char.IsSurrogate);
        Assert.Equal(input.EnumerateRunes().Count(), result.EnumerateRunes().Count());
        for (var i = 0; i < input.Length; i++)
        {
            if (char.IsUpper(input[i]))
            {
                Assert.True(char.IsUpper(result[i]), $"position {i}");
            }
        }
    }

    [Fact]
    public void KeepFormat_AsciiOutputUnchangedFromV01()
    {
        var phone = new AnonymizationContext(1, "Customer", "Phone");
        var result = (string)Rules.KeepFormat.Apply("DE89 3704 0044 0532 0130 00", phone)!;

        Assert.Equal("UA85 3676 1155 9734 3770 12", result);
    }

    [Fact]
    public void Null_RejectsRequiredProperties()
    {
        Rules.Null.Validate(typeof(string), isNullable: true, "Customer.Phone");

        Assert.Throws<InvalidOperationException>(() => Rules.Null.Validate(typeof(string), isNullable: false, "Customer.Email"));
        Assert.Null(Rules.Null.Apply("x", Context));
    }

    [Fact]
    public void StringRules_RejectNonStringProperties()
    {
        Assert.Throws<InvalidOperationException>(() => Rules.Hash.Validate(typeof(int), false, "Order.Total"));
        Assert.Throws<InvalidOperationException>(() => Rules.FakeEmail.Validate(typeof(decimal), false, "Order.Total"));
        Rules.Constant(5m).Validate(typeof(decimal?), true, "Order.Total");
    }

    [Fact]
    public void Fake_CustomGeneratorReceivesValueSeededRandom()
    {
        var rule = Rules.Fake("ticket", r => "T-" + r.Next(1_000_000));

        Assert.Equal(rule.Apply("a", Context), rule.Apply("a", Context));
        Assert.NotEqual(rule.Apply("a", Context), rule.Apply("b", Context));
    }
}
