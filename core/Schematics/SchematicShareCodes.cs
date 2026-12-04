namespace KilnShaper.Core.Schematics;

/// <summary>M9 gallery codes: KS-XXXX-XXXX using eight Crockford-base32 digits (40 random bits).
/// Codes are opaque public identifiers, not secrets or permissions. The gallery allocates them with collision retries.</summary>
public static class SchematicShareCodes
{
    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
    public const int Length = 12;
    public const ulong MaxValue = (1UL << 40) - 1;

    /// <summary>Encodes an opaque 40-bit value allocated by the service. Does not generate or reserve gallery ids.</summary>
    public static string Encode(ulong id)
    {
        if (id > MaxValue) throw new ArgumentOutOfRangeException(nameof(id), "Gallery codes contain exactly 40 bits.");
        Span<char> code = stackalloc char[Length];
        "KS-".AsSpan().CopyTo(code);
        code[7] = '-';
        for (int i = Length - 1; i >= 3; i--)
        {
            if (i == 7) continue;
            code[i] = Alphabet[(int)(id & 31)]; id >>= 5;
        }
        return new string(code);
    }

    /// <summary>Accepts canonical KS-XXXX-XXXX or compact KSXXXXXXXX, ignoring case. No character aliases, URLs,
    /// whitespace or partial hyphenation. Parsing a code does not establish that a published schematic exists.</summary>
    public static bool TryDecode(string? code, out ulong id)
    {
        id = 0;
        if (code is null || (code.Length != Length && code.Length != 10)) return false;
        bool canonical = code.Length == Length;
        // ASCII only, so no Unicode case folding can alias a digit (JS toUpperCase maps U+017F to 'S'; the contract forbids aliases).
        if (!System.Text.Ascii.IsValid(code) || !code.StartsWith("KS", StringComparison.OrdinalIgnoreCase)
            || (canonical && (code[2] != '-' || code[7] != '-'))) return false;
        ulong result = 0;
        for (int i = canonical ? 3 : 2; i < code.Length; i++)
        {
            if (canonical && i == 7) continue;
            int digit = Alphabet.IndexOf(char.ToUpperInvariant(code[i])); // ASCII-only input: plain A-Z mapping
            if (digit < 0) return false;
            result = (result << 5) | (uint)digit;
        }
        id = result;
        return true;
    }

    /// <summary>Returns the gallery's canonical spelling, or false with an empty output for an invalid code.</summary>
    public static bool TryNormalize(string? code, out string canonical)
    {
        canonical = "";
        if (!TryDecode(code, out var id)) return false;
        canonical = Encode(id);
        return true;
    }
}
