using System.Globalization;
using Kiln;

namespace KilnShaper.Protocol;

/// <summary>An operation's arguments: ordered key/value pairs with typed readers. One generic bag lets every lane add
/// operations without changing the protocol; values are invariant-culture text (numbers, cells "x,y,z", lists "a;b").</summary>
public sealed class ShaperArgs
{
    private readonly List<KeyValuePair<string, string>> items;

    /// <summary>No arguments.</summary>
    public static ShaperArgs Empty => new();

    /// <summary>An empty bag.</summary>
    public ShaperArgs() => items = [];

    private ShaperArgs(List<KeyValuePair<string, string>> items) => this.items = items;

    /// <summary>The pairs, in order.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Items => items;

    /// <summary>How many pairs.</summary>
    public int Count => items.Count;

    /// <summary>Sets a value (replacing the key's earlier one); returns this bag.</summary>
    public ShaperArgs Set(string key, string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentNullException.ThrowIfNull(value);
        int i = items.FindIndex(p => p.Key == key);
        if (i >= 0) items[i] = new(key, value);
        else items.Add(new(key, value));
        return this;
    }

    /// <summary>Sets a whole number.</summary>
    public ShaperArgs Set(string key, long value) => Set(key, value.ToString(CultureInfo.InvariantCulture));

    /// <summary>Sets a number.</summary>
    public ShaperArgs Set(string key, double value) => Set(key, value.ToString("R", CultureInfo.InvariantCulture));

    /// <summary>Sets a switch ("1" or "0").</summary>
    public ShaperArgs Set(string key, bool value) => Set(key, value ? "1" : "0");

    /// <summary>Sets a cell ("x,y,z").</summary>
    public ShaperArgs Set(string key, CellPos value) => Set(key, FormatCell(value));

    /// <summary>The key's text, or null.</summary>
    public string? Get(string key)
    {
        foreach (var p in items)
            if (p.Key == key) return p.Value;
        return null;
    }

    /// <summary>Whether the key is there.</summary>
    public bool Has(string key) => Get(key) is not null;

    /// <summary>The key's text, or <paramref name="fallback"/>.</summary>
    public string GetString(string key, string fallback = "") => Get(key) ?? fallback;

    /// <summary>The key's whole number; <paramref name="fallback"/> when absent; false when present but not a number.</summary>
    public bool TryGetLong(string key, out long value, long fallback = 0)
    {
        value = fallback;
        return Get(key) is not { } s || long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>The key's whole number, or <paramref name="fallback"/> when absent or not a number.</summary>
    public long GetLong(string key, long fallback = 0) => TryGetLong(key, out long v, fallback) ? v : fallback;

    /// <summary>The key's whole number as an int (clamped), or <paramref name="fallback"/>.</summary>
    public int GetInt(string key, int fallback = 0) => (int)Math.Clamp(GetLong(key, fallback), int.MinValue, int.MaxValue);

    /// <summary>The key's number; <paramref name="fallback"/> when absent; false when present but not a finite number.</summary>
    public bool TryGetDouble(string key, out double value, double fallback = 0)
    {
        value = fallback;
        if (Get(key) is not { } s) return true;
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
    }

    /// <summary>The key's number, or <paramref name="fallback"/>.</summary>
    public double GetDouble(string key, double fallback = 0) => TryGetDouble(key, out double v, fallback) ? v : fallback;

    /// <summary>The key's switch ("1", "true", "on", "yes"), or <paramref name="fallback"/>.</summary>
    public bool GetBool(string key, bool fallback = false) => Get(key)?.ToLowerInvariant() switch
    {
        null => fallback,
        "1" or "true" or "on" or "yes" => true,
        "0" or "false" or "off" or "no" => false,
        _ => fallback,
    };

    /// <summary>The key's cell ("x,y,z"), or null when absent or malformed.</summary>
    public CellPos? GetCell(string key) => Get(key) is { } s && TryParseCell(s, out var c) ? c : null;

    /// <summary>The key of positional argument <paramref name="index"/> (a command's words without <c>key=</c>):
    /// <c>#0</c>, <c>#1</c>...</summary>
    public static string PositionalKey(int index) => "#" + index.ToString(CultureInfo.InvariantCulture);

    /// <summary>Positional argument <paramref name="index"/>, or null.</summary>
    public string? Positional(int index) => Get(PositionalKey(index));

    /// <summary>How many positional arguments there are (<c>#0</c> up to the first missing one).</summary>
    public int PositionalCount
    {
        get
        {
            int n = 0;
            while (Has(PositionalKey(n))) n++;
            return n;
        }
    }

    /// <summary>A named argument, else positional <paramref name="index"/>, else null.</summary>
    public string? NamedOr(string key, int index) => Get(key) ?? Positional(index);

    /// <summary>Formats a cell as "x,y,z".</summary>
    public static string FormatCell(CellPos c) => string.Create(CultureInfo.InvariantCulture, $"{c.X},{c.Y},{c.Z}");

    /// <summary>Parses "x,y,z" (spaces allowed).</summary>
    public static bool TryParseCell(string s, out CellPos cell)
    {
        cell = default;
        var parts = s.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length != 3) return false;
        if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int x) ||
            !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int y) ||
            !int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int z)) return false;
        cell = new(x, y, z);
        return true;
    }

    /// <summary>Writes the bag.</summary>
    public void Encode(NetWriter w)
    {
        w.VarUInt((ulong)items.Count);
        foreach (var p in items) w.String(p.Key).String(p.Value);
    }

    /// <summary>Reads a bag (at most <see cref="ShaperProtocol.MaxArgs"/> pairs).</summary>
    public static ShaperArgs Decode(ref NetReader r)
    {
        ulong n = r.VarUInt();
        if (n > ShaperProtocol.MaxArgs) throw new InvalidDataException($"{n} arguments (at most {ShaperProtocol.MaxArgs})");
        var list = new List<KeyValuePair<string, string>>((int)n);
        for (ulong i = 0; i < n; i++)
            list.Add(new(r.String(ShaperProtocol.MaxText), r.String(ShaperProtocol.MaxText)));
        return new(list);
    }

    /// <inheritdoc />
    public override string ToString() => string.Join(" ", items.Select(p => $"{p.Key}={p.Value}"));
}
