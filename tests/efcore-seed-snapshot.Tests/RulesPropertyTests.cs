using System.Text;
using System.Text.RegularExpressions;

namespace EfCoreSeedSnapshot.Tests;

public class RulesPropertyTests
{
    private const int CorpusSize = 2000;

    private static readonly IAnonymizationRule[] StringRules =
    [
        Rules.FakeEmail,
        Rules.FakeName,
        Rules.FakeFirstName,
        Rules.FakeLastName,
        Rules.FakePhone,
        Rules.FakeStreet,
        Rules.FakeCity,
        Rules.Hash,
        Rules.KeepFormat,
    ];

    private static readonly Regex SimpleEmail = new(@"^[a-z]+\.[a-z]+[0-9]{3}@example\.com$", RegexOptions.CultureInvariant);

    private static readonly Regex HashOutput = new("^[0-9a-f]{16}$", RegexOptions.CultureInvariant);

    private static readonly string[] EdgeCases =
    [
        "", " ", "  ", "\t", "\r\n", " ", "​",
        "ü", "Müller", "ẞ", "ß", "İstanbul", "ǅungla", "Ǆ",
        "Иван Петров", "Ёлка", "Ӏ", "ԁ",
        "😀", "a😀b", "🇩🇪", "𐐀𐐁", "𝐀𝟎", "𝟏𝟐𝟑",
        "DE89 3704 0044 0532 0130 00", "١٢٣-１２", "́á",
        "maria@rossi.it", "+1 (555) 010-0000", "ABC-123",
    ];

    private static readonly string[] Fragments =
    [
        "a", "Z", "q", "7", "0", " ", "-", ".", "_", "@", "/", "+", "(", "#", "\t",
        "ä", "Ö", "ü", "ß", "é", "ñ", "İ", "ǅ", "́",
        "Иван", "Ж", "ё", "я", "Ӏ", "Ѐ", "ԁ",
        "α", "Ω", "中", "文", "ა",
        "😀", "🇩🇪", "𝐀", "𝟎", "𐐀", "𐐨",
        "١", "٢", "０", "９", "४", " ", "​",
    ];

    private static readonly string[] Corpus = BuildCorpus();

    private static string[] BuildCorpus()
    {
        var corpus = new List<string>(CorpusSize);
        corpus.AddRange(EdgeCases);
        corpus.Add(string.Concat(Enumerable.Repeat("Müller 😀 42-", 500)));
        corpus.Add(string.Concat(Enumerable.Repeat("A1ж𐐀 ١٢ ", 3000)));
        corpus.Add(new string('x', 10_000));

        // Independent of DeterministicRandom so that the corpus never changes when the code under test does.
        ulong state = 0x5EED_2026UL;
        ulong Next()
        {
            state = state * 6364136223846793005UL + 1442695040888963407UL;
            return state >> 33;
        }

        while (corpus.Count < CorpusSize)
        {
            var fragments = (int)(Next() % 31);
            var builder = new StringBuilder();
            for (var i = 0; i < fragments; i++)
            {
                builder.Append(Fragments[Next() % (ulong)Fragments.Length]);
            }

            corpus.Add(builder.ToString());
        }

        Assert.Equal(CorpusSize, corpus.Count);
        return corpus.ToArray();
    }

    private static AnonymizationContext Context(int seed) => new(seed, "Customer", "Field");

    private static int SeedFor(int index) => index % 5 + 1;

    [Fact]
    public void AllRules_SameInputAndSeed_SameOutput()
    {
        for (var i = 0; i < Corpus.Length; i++)
        {
            foreach (var rule in StringRules)
            {
                var first = rule.Apply(Corpus[i], Context(SeedFor(i)));
                var second = rule.Apply(Corpus[i], Context(SeedFor(i)));

                Assert.True(first is string, $"{rule.Name} returned {first?.GetType().Name} for corpus item {i}");
                Assert.Equal(first, second);
            }
        }
    }

    [Fact]
    public void AllRules_NullStaysNull()
    {
        foreach (var rule in StringRules)
        {
            Assert.Null(rule.Apply(null, Context(1)));
        }
    }

    [Fact]
    public void KeepFormat_PreservesLengthShapeAndSeparators()
    {
        for (var i = 0; i < Corpus.Length; i++)
        {
            var input = Corpus[i];
            var output = (string)Rules.KeepFormat.Apply(input, Context(SeedFor(i)))!;

            // Lone surrogates would not survive a UTF-8 round trip.
            Assert.Equal(output, Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(output)));
            Assert.Equal(input.Length, output.Length);

            var inputRunes = input.EnumerateRunes().ToArray();
            var outputRunes = output.EnumerateRunes().ToArray();
            Assert.Equal(inputRunes.Length, outputRunes.Length);

            for (var r = 0; r < inputRunes.Length; r++)
            {
                var original = inputRunes[r];
                var scrambled = outputRunes[r];
                var context = $"corpus item {i}, rune {r} (U+{original.Value:X4}) of \"{input}\"";

                Assert.True(original.Utf16SequenceLength == scrambled.Utf16SequenceLength, $"width changed at {context}");

                if (Rune.IsDigit(original))
                {
                    Assert.True(Rune.IsDigit(scrambled), $"digit lost at {context}");
                }
                else if (Rune.IsLetter(original))
                {
                    Assert.True(Rune.IsLetter(scrambled), $"letter lost at {context}");
                    Assert.True(Rune.IsUpper(original) == Rune.IsUpper(scrambled), $"case changed at {context}");
                }
                else
                {
                    Assert.True(original == scrambled, $"separator changed at {context}");
                }
            }
        }
    }

    [Fact]
    public void Hash_IsAlways16LowercaseHexCharacters()
    {
        for (var i = 0; i < Corpus.Length; i++)
        {
            var value = (string)Rules.Hash.Apply(Corpus[i], Context(SeedFor(i)))!;

            Assert.Matches(HashOutput, value);
        }
    }

    [Fact]
    public void FakeEmail_AlwaysMatchesSimpleAddressOnExampleCom()
    {
        for (var i = 0; i < Corpus.Length; i++)
        {
            var value = (string)Rules.FakeEmail.Apply(Corpus[i], Context(SeedFor(i)))!;

            Assert.Matches(SimpleEmail, value);
        }
    }

    [Fact]
    public void FakeEmail_DistinctInputsYieldMostlyDistinctOutputs()
    {
        var inputs = Corpus.Distinct(StringComparer.Ordinal).ToArray();
        var outputs = inputs.Select(input => (string)Rules.FakeEmail.Apply(input, Context(1))!).ToHashSet(StringComparer.Ordinal);

        Assert.True(outputs.Count >= inputs.Length * 0.95, $"{outputs.Count} distinct outputs for {inputs.Length} distinct inputs");
    }

    [Fact]
    public void Hash_DistinctInputsYieldDistinctOutputs()
    {
        var inputs = Corpus.Distinct(StringComparer.Ordinal).ToArray();
        var outputs = inputs.Select(input => (string)Rules.Hash.Apply(input, Context(1))!).ToHashSet(StringComparer.Ordinal);

        Assert.True(outputs.Count >= inputs.Length * 0.999, $"{outputs.Count} distinct outputs for {inputs.Length} distinct inputs");
    }

    // Golden values: a change to FNV-1a or SplitMix64 in DeterministicRandom changes every committed snapshot.
    // If these fail, the snapshot format has changed and existing anonymized snapshots will no longer reproduce.
    [Fact]
    public void DeterministicRandom_GoldenSequenceForSeedOne()
    {
        var raw = new DeterministicRandom(1);

        Assert.Equal(0x910A2DEC89025CC1UL, raw.NextUInt64());
        Assert.Equal(0xBEEB8DA1658EEC67UL, raw.NextUInt64());
        Assert.Equal(0xF893A2EEFB32555EUL, raw.NextUInt64());
        Assert.Equal(0x203D0B8F511DC6F9UL, DeterministicRandom.For(1, "a", "b").NextUInt64());
    }

    [Fact]
    public void Rules_GoldenOutputsForSeedOne()
    {
        var context = Context(1);

        Assert.Equal("nora.engel072@example.com", Rules.FakeEmail.Apply("maria@rossi.it", context));
        Assert.Equal("0e7ef7a7bc120035", Rules.Hash.Apply("secret", context));
    }
}
