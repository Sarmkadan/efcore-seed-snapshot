using System.Security.Cryptography;
using System.Text;

namespace EfCoreSeedSnapshot;

/// <summary>
/// Built-in anonymization rules: fakes, hashing, nulling and format-preserving scrambling.
/// All rules are deterministic for a given snapshot seed and leave <c>null</c> values untouched.
/// </summary>
public static class Rules
{
    private static readonly string[] FirstNames =
    [
        "Anna", "Ben", "Clara", "David", "Elena", "Felix", "Greta", "Hugo", "Ida", "Jonas",
        "Lena", "Max", "Nora", "Oskar", "Paula", "Quentin", "Rosa", "Samuel", "Tilda", "Viktor",
    ];

    private static readonly string[] LastNames =
    [
        "Albers", "Brandt", "Conrad", "Dietz", "Engel", "Fischer", "Graf", "Hahn", "Imhof", "Jansen",
        "Keller", "Lorenz", "Maurer", "Neumann", "Otto", "Peters", "Roth", "Schulz", "Vogel", "Winter",
    ];

    private static readonly string[] Streets =
    [
        "Elm Street", "Harbor Road", "Linden Allee", "Market Square", "Mill Lane", "Oak Avenue", "River Walk", "Station Road",
    ];

    private static readonly string[] Cities =
    [
        "Springfield", "Riverton", "Lakeside", "Fairview", "Greenville", "Brookfield", "Hillcrest", "Maplewood",
    ];

    /// <summary>Replaces the value with a fake e-mail address on the reserved <c>example.com</c> domain.</summary>
    public static IAnonymizationRule FakeEmail { get; } = new GeneratorRule("fake-email", typeof(string), r =>
        string.Concat(r.Pick(FirstNames), ".", r.Pick(LastNames), r.Next(1000).ToString("D3", System.Globalization.CultureInfo.InvariantCulture), "@example.com")
            .ToLowerInvariant());

    /// <summary>Replaces the value with a fake full name.</summary>
    public static IAnonymizationRule FakeName { get; } = new GeneratorRule("fake-name", typeof(string), r =>
        r.Pick(FirstNames) + " " + r.Pick(LastNames));

    /// <summary>Replaces the value with a fake first name.</summary>
    public static IAnonymizationRule FakeFirstName { get; } = new GeneratorRule("fake-first-name", typeof(string), r => r.Pick(FirstNames));

    /// <summary>Replaces the value with a fake last name.</summary>
    public static IAnonymizationRule FakeLastName { get; } = new GeneratorRule("fake-last-name", typeof(string), r => r.Pick(LastNames));

    /// <summary>Replaces the value with a fake phone number in the fictional 555 range.</summary>
    public static IAnonymizationRule FakePhone { get; } = new GeneratorRule("fake-phone", typeof(string), r =>
        "+1 555 01" + r.Next(100).ToString("D2", System.Globalization.CultureInfo.InvariantCulture) + " " + r.Next(10000).ToString("D4", System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>Replaces the value with a fake street address.</summary>
    public static IAnonymizationRule FakeStreet { get; } = new GeneratorRule("fake-street", typeof(string), r =>
        (r.Next(199) + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + " " + r.Pick(Streets));

    /// <summary>Replaces the value with a fake city name.</summary>
    public static IAnonymizationRule FakeCity { get; } = new GeneratorRule("fake-city", typeof(string), r => r.Pick(Cities));

    /// <summary>Replaces a string with the first 16 hex characters of an HMAC-SHA256 keyed by the snapshot seed.</summary>
    public static IAnonymizationRule Hash { get; } = new HashRule();

    /// <summary>Replaces the value with <c>null</c>. Only valid for nullable properties.</summary>
    public static IAnonymizationRule Null { get; } = new NullRule();

    /// <summary>
    /// Scrambles a string while keeping its shape: letters stay letters of the same case, digits stay digits,
    /// everything else (separators, spaces, <c>@</c>) is kept. Useful for IBANs, postcodes and reference numbers.
    /// </summary>
    public static IAnonymizationRule KeepFormat { get; } = new KeepFormatRule();

    /// <summary>
    /// Creates a custom fake rule from a generator. The generator receives a random source seeded by the original value.
    /// </summary>
    public static IAnonymizationRule Fake(string name, Func<DeterministicRandom, object?> generator)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(generator);
        return new GeneratorRule(name, null, generator);
    }

    /// <summary>Replaces every non-null value with a fixed constant.</summary>
    public static IAnonymizationRule Constant(object value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new GeneratorRule("constant", value.GetType(), _ => value);
    }

    private static void RequireType(Type? expected, Type actual, string rule, string property)
    {
        if (expected is null)
        {
            return;
        }

        var underlying = Nullable.GetUnderlyingType(actual) ?? actual;
        if (underlying != expected)
        {
            throw new InvalidOperationException(
                $"Anonymization rule '{rule}' produces {expected.Name} values and cannot be applied to {property} of type {actual.Name}.");
        }
    }

    private sealed class GeneratorRule(string name, Type? valueType, Func<DeterministicRandom, object?> generator) : IAnonymizationRule
    {
        public string Name => name;

        public void Validate(Type clrType, bool isNullable, string propertyDisplayName) => RequireType(valueType, clrType, name, propertyDisplayName);

        public object? Apply(object? value, AnonymizationContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            return value is null ? null : generator(context.CreateRandom(name, value));
        }
    }

    private sealed class HashRule : IAnonymizationRule
    {
        public string Name => "hash";

        public void Validate(Type clrType, bool isNullable, string propertyDisplayName) => RequireType(typeof(string), clrType, Name, propertyDisplayName);

        public object? Apply(object? value, AnonymizationContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            if (value is not string text)
            {
                return value;
            }

            var key = Encoding.UTF8.GetBytes("efcore-seed-snapshot:" + context.Seed.ToString(System.Globalization.CultureInfo.InvariantCulture));
            var mac = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(text));
            return Convert.ToHexStringLower(mac, 0, 8);
        }
    }

    private sealed class NullRule : IAnonymizationRule
    {
        public string Name => "null";

        public void Validate(Type clrType, bool isNullable, string propertyDisplayName)
        {
            if (!isNullable)
            {
                throw new InvalidOperationException($"Anonymization rule 'null' cannot be applied to required property {propertyDisplayName}.");
            }
        }

        public object? Apply(object? value, AnonymizationContext context) => null;
    }

    private sealed class KeepFormatRule : IAnonymizationRule
    {
        public string Name => "keep-format";

        public void Validate(Type clrType, bool isNullable, string propertyDisplayName) => RequireType(typeof(string), clrType, Name, propertyDisplayName);

        public object? Apply(object? value, AnonymizationContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            if (value is not string text)
            {
                return value;
            }

            var random = context.CreateRandom(Name, text);
            var result = new StringBuilder(text.Length);
            Span<char> buffer = stackalloc char[2];
            foreach (var rune in text.EnumerateRunes())
            {
                var scrambled = Scramble(rune, random);
                result.Append(buffer[..scrambled.EncodeToUtf16(buffer)]);
            }

            return result.ToString();
        }

        private static Rune Scramble(Rune rune, DeterministicRandom random)
        {
            if (Rune.IsDigit(rune))
            {
                if (rune.IsAscii)
                {
                    return new Rune('0' + random.Next(10));
                }

                // Unicode decimal digits occur in contiguous runs of ten starting at the script's zero.
                // Pick a different digit so a non-ASCII digit never survives unchanged.
                var value = (int)Rune.GetNumericValue(rune);
                var digit = random.Next(9);
                if (digit >= value)
                {
                    digit++;
                }

                return new Rune(rune.Value - value + digit);
            }

            if (!Rune.IsLetter(rune))
            {
                return rune;
            }

            var upper = Rune.IsUpper(rune);
            if (!rune.IsBmp)
            {
                // Supplementary letters map to supplementary letters (Mathematical Bold A-Z / a-z),
                // so the UTF-16 length of the value does not change.
                return new Rune((upper ? 0x1D400 : 0x1D41A) + random.Next(26));
            }

            if (rune.Value is >= 0x0400 and <= 0x052F)
            {
                // Cyrillic (and Cyrillic Supplement) letters stay Cyrillic: basic А-Я / а-я.
                return new Rune((upper ? 0x0410 : 0x0430) + random.Next(32));
            }

            return new Rune((upper ? 'A' : 'a') + random.Next(26));
        }
    }
}
