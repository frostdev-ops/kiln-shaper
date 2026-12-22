using System.Globalization;
using KilnShaper.Core.Masks;
using KilnShaper.Core.Patterns;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using Ids = KilnShaper.Panel.ShaperToolIds;
using CoreCell = KilnShaper.Core.Cell;
using CoreClass = KilnShaper.Core.MaterialClass;

namespace KilnShaper.Ops;

/// <summary>Materials, masks, patterns and numbers from a request, by M3's <see cref="Ids"/> keys. The panel sends raw
/// material ids from its pickers; a command may type ids, <c>air</c>, or a name <see cref="MaterialNames"/> knows.
/// <list type="bullet">
/// <item><b>Pattern</b> (<c>pattern=</c>, else <c>material=</c>, else a positional word): <c>12</c>, <c>air</c>, or a
/// weighted mix <c>12:3,40:1</c>, sampled with the request's seed so the preview is the result.</item>
/// <item><b>Mask</b> (<c>mask=</c>, comma-separated): <c>surface</c> (cells next to air), <c>solid</c> / <c>air</c>
/// (either), <c>ground</c> / <c>blocks</c> / material ids (any of them). The three groups combine with AND. None: every cell.</item>
/// </list></summary>
public static class KernelArgs
{
    /// <summary>Looks a material name up (whoever knows the game's names may set it); null: unknown. The server points it at
    /// <see cref="Tools.ShaperMaterials"/>.</summary>
    public static Func<string, byte?>? MaterialNames { get; set; }

    /// <summary>The name messages show for a material id; null: its number.</summary>
    public static Func<byte, string>? MaterialNameOf { get; set; }

    /// <summary>A material's name for a message: <c>desert_sand</c>, <c>air</c>, or its number when it has no name.</summary>
    public static string MaterialName(byte material) =>
        MaterialNameOf?.Invoke(material) ?? (material == 0 ? "air" : material.ToString(CultureInfo.InvariantCulture));

    /// <summary>The closest known material name to a word nobody knows; null: none close. The server points it at
    /// <see cref="Tools.ShaperMaterials"/>.</summary>
    public static Func<string, string?>? MaterialSuggest { get; set; }

    /// <summary>The refusal for a material word nobody knows, with the closest name when there is one (English).</summary>
    public static string UnknownMaterial(string word) => UnknownMaterial(word, ShaperLocale.English);

    /// <summary>The refusal for a material word nobody knows, with the closest name when there is one, in
    /// <paramref name="language"/> (the player's).</summary>
    public static string UnknownMaterial(string word, string? language)
    {
        word = word.Trim();
        return MaterialSuggest?.Invoke(word) is { Length: > 0 } close
            ? ShaperLocale.In(language, "ops.materials.unknown_did_you_mean", word, close)
            : ShaperLocale.In(language, "ops.materials.unknown", word);
    }

    /// <summary>The word for water, typed or sent as <c>material=water</c>.</summary>
    public const string WaterWord = "water";

    /// <summary>What a pattern with water in it answers. Water is not a voxel material: <c>set water</c> and
    /// <c>fill water</c> hand over to the water operations (s4-water, Kiln.Water) before any pattern is read, so water
    /// reaching <see cref="Pattern"/> is a mix or another action's material.</summary>
    public static string NoWater => NoWaterIn(ShaperLocale.English);

    /// <summary><see cref="NoWater"/> in <paramref name="language"/> (the player's).</summary>
    public static string NoWaterIn(string? language) => ShaperLocale.In(language, "ops.materials.no_water");

    /// <summary>Whether a word names water.</summary>
    public static bool IsWater(string word) => word.Trim().Equals(WaterWord, StringComparison.OrdinalIgnoreCase);

    /// <summary>A material id from a word: a number 0–255, <c>air</c>, or a known name.</summary>
    public static bool TryMaterial(string word, out byte material)
    {
        material = 0;
        word = word.Trim();
        if (word.Equals("air", StringComparison.OrdinalIgnoreCase)) return true;
        if (byte.TryParse(word, NumberStyles.Integer, CultureInfo.InvariantCulture, out material)) return true;
        if (MaterialNames?.Invoke(word) is { } m)
        {
            material = m;
            return true;
        }
        return false;
    }

    /// <summary>The pattern a request names: <c>pattern=</c>, else <c>material=</c>, else positional <paramref name="index"/>.</summary>
    public static ICellPattern? Pattern(OperationContext ctx, int index, out string? error)
    {
        error = null;
        string? text = ctx.Args.Get(Ids.Pattern) ?? ctx.Args.Get(Ids.Material) ?? (index >= 0 ? ctx.Args.Positional(index) : null);
        if (string.IsNullOrWhiteSpace(text))
        {
            error = ShaperLocale.In(ctx.Language, "ops.materials.pick");
            return null;
        }
        var parts = text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            error = ShaperLocale.In(ctx.Language, "ops.materials.pick");
            return null;
        }
        if (parts.Any(p => IsWater(p.Split(':')[0])))
        {
            error = NoWaterIn(ctx.Language);
            return null;
        }
        if (parts.Length == 1 && !parts[0].Contains(':'))
        {
            if (!TryMaterial(parts[0], out byte m))
            {
                error = UnknownMaterial(parts[0], ctx.Language);
                return null;
            }
            return new SinglePattern(Cell(m));
        }
        if (parts.Length > 64)
        {
            error = ShaperLocale.In(ctx.Language, "ops.materials.mix_too_many", 64);
            return null;
        }
        var cells = new List<WeightedCell>();
        foreach (var p in parts)
        {
            int colon = p.IndexOf(':');
            string name = colon < 0 ? p : p[..colon];
            int weight = 1;
            if (!TryMaterial(name, out byte m) ||
                (colon >= 0 && (!int.TryParse(p[(colon + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out weight) || weight <= 0 || weight > 1000)))
            {
                error = ShaperLocale.In(ctx.Language, "ops.materials.bad_weight", p);
                return null;
            }
            cells.Add(new WeightedCell(Cell(m), weight));
        }
        return new WeightedPattern(cells.ToArray(), unchecked((ulong)ctx.Request.Seed));
    }

    /// <summary>The mask a request names (<c>mask=</c>), else every cell.</summary>
    public static CellMask? Mask(OperationContext ctx, out string? error) => Mask(ctx.Args.Get(Ids.Mask), out error, ctx.Language);

    /// <summary>review (s8-1218): whether the request's mask looks at a cell's neighbours (<c>surface</c>: a face next to air),
    /// not only at the cell. A run in parts (<see cref="KernelStream"/>) would see, at a part's edge, the part written just
    /// before instead of the ground as it was, so such a run works on the whole box.</summary>
    public static bool MaskReadsNeighbours(OperationContext ctx) => MaskReadsNeighbours(ctx.Args.Get(Ids.Mask));

    /// <summary><see cref="MaskReadsNeighbours(OperationContext)"/> for mask text.</summary>
    public static bool MaskReadsNeighbours(string? text) =>
        !string.IsNullOrWhiteSpace(text) && text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(w => w.Equals("surface", StringComparison.OrdinalIgnoreCase));

    /// <summary>Parses a mask (see the class summary); null with <paramref name="error"/> (in <paramref name="language"/>,
    /// the player's) when a word is unknown.</summary>
    public static CellMask? Mask(string? text, out string? error, string? language = null)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(text)) return CellMask.All;
        bool surface = false;
        CellMask? state = null, what = null;
        foreach (var raw in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "all" or "any": continue;
                case "surface": surface = true; continue;
                case "solid" or "filled": state = state is null ? CellMask.Solid : state.Or(CellMask.Solid); continue;
                case "air" or "empty": state = state is null ? CellMask.Air : state.Or(CellMask.Air); continue;
                case "ground" or "terrain": what = Or(what, new CellMask((_, _, c) => c.Class == CoreClass.Terrain)); continue;
                case "blocks" or "building": what = Or(what, new CellMask((_, _, c) => c.Class == CoreClass.Block)); continue;
            }
            if (!TryMaterial(raw, out byte m))
            {
                error = ShaperLocale.In(language, "ops.materials.bad_mask", raw);
                return null;
            }
            what = Or(what, m == 0 ? CellMask.Air : CellMask.Materials([m]).And(CellMask.Solid));
        }
        var mask = CellMask.All;
        if (surface) mask = CellMask.Surface;
        if (state is not null) mask = ReferenceEquals(mask, CellMask.All) ? state : mask.And(state);
        if (what is not null) mask = ReferenceEquals(mask, CellMask.All) ? what : mask.And(what);
        return mask;
    }

    /// <summary>Cells of these materials (comma-separated ids or names; <c>air</c>/0: empty cells); the error in
    /// <paramref name="language"/> (the player's).</summary>
    public static CellMask? Materials(string? text, out string? error, string? language = null)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            error = ShaperLocale.In(language, "ops.materials.pick_from");
            return null;
        }
        CellMask? any = null;
        foreach (var raw in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!TryMaterial(raw, out byte m))
            {
                error = UnknownMaterial(raw, language);
                return null;
            }
            any = Or(any, m == 0 ? CellMask.Air : CellMask.Materials([m]).And(CellMask.Solid));
        }
        return any;
    }

    /// <summary>s8-1218 (owner: no size limit): the top of a size argument that has no limit of Shaper's own, far enough from
    /// <see cref="int.MaxValue"/> that the sums made from it don't overflow (they are checked anyway). Replies say "from N up".</summary>
    public const int NoMax = int.MaxValue / 4;

    /// <summary>A whole number from <c>key</c> or positional <paramref name="index"/> (fallback when absent); false when given but bad.</summary>
    public static bool Int(OperationContext ctx, string key, int index, int fallback, int min, int max, out int value, out string? error)
    {
        error = null;
        if (OperationArgs.Count(ctx.Args, key, index, fallback, min, max, out value)) return true;
        error = max >= NoMax
            ? ShaperLocale.In(ctx.Language, "ops.numbers.whole_from", Plain(key, ctx.Language), min)
            : ShaperLocale.In(ctx.Language, "ops.numbers.whole_range", Plain(key, ctx.Language), min, max);
        return false;
    }

    /// <summary>Whether the material a request names (<c>pattern=</c>, <c>material=</c>, else word <paramref name="index"/>) is
    /// only air: it empties.</summary>
    public static bool NamesAir(ShaperArgs args, int index) =>
        (args.Get(Ids.Pattern) ?? args.Get(Ids.Material) ?? args.Positional(index)) is { } text && !string.IsNullOrWhiteSpace(text) &&
        text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) is { Length: > 0 } parts &&
        parts.All(p => TryMaterial(p.Split(':')[0], out byte m) && m == 0);

    /// <summary>A number from <c>key</c> or positional <paramref name="index"/> (fallback when absent); false when given but bad.</summary>
    public static bool Number(OperationContext ctx, string key, int index, double fallback, double min, double max, out double value, out string? error)
    {
        error = null;
        value = fallback;
        var s = ctx.Args.NamedOr(key, index);
        if (s is null) return true;
        if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value) && value >= min && value <= max)
            return true;
        error = max >= NoMax
            ? ShaperLocale.In(ctx.Language, "ops.numbers.number_from", Plain(key, ctx.Language), min)
            : ShaperLocale.In(ctx.Language, "ops.numbers.number_range", Plain(key, ctx.Language), min, max);
        return false;
    }

    /// <summary>Whether a cell can come out empty: the pattern is air, or a mix with air in it.</summary>
    public static bool GivesAir(ICellPattern? pattern) => pattern switch
    {
        SinglePattern one => one.Sample(default).IsAir,
        WeightedPattern mix => mix.Palette.Any(c => c.Cell.IsAir),
        _ => true,
    };

    /// <summary>An occupied cell of a material (air for 0): full terrain, or an unpainted building block.
    /// A building's high byte is paint, not solidity; 255 decorates it instead of making it more solid.</summary>
    public static CoreCell Cell(byte material) => material == 0 ? CoreCell.Air : CoreCell.Of(material, material >= 128 ? (byte)0 : (byte)255);

    private static CellMask Or(CellMask? a, CellMask b) => a is null ? b : a.Or(b);

    // A setting's name starting a sentence; a key without a text of its own is its typed word, capitalised (a keyword).
    private static string Plain(string key, string? language) => key switch
    {
        Ids.Thickness => ShaperLocale.In(language, "ops.numbers.thickness"),
        Ids.Strength => ShaperLocale.In(language, "ops.numbers.strength"),
        Ids.Radius or Ids.Size => ShaperLocale.In(language, "ops.numbers.size"),
        Ids.Height => ShaperLocale.In(language, "ops.numbers.height"),
        Ids.Depth => ShaperLocale.In(language, "ops.numbers.depth"),
        Ids.Cells => ShaperLocale.In(language, "ops.numbers.cells"),
        _ => char.ToUpperInvariant(key[0]) + key[1..],
    };
}
