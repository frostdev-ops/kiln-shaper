using System.Globalization;
using Kiln;
using KilnShaper.Selections;
using KilnShaper.Server;

namespace KilnShaper.WaterOps;

/// <summary>The columns a water edit works on, as the boxes it hands Kiln: a cuboid selection is one box per row (Kiln
/// slices it by column itself; a row longer than one Kiln call takes goes in pieces), any other shape one box per run of
/// selected cells in a column. How tall an area may be
/// is the player's tier's <c>WaterMaxHeight</c> (checked by the operations), not a Kiln constant.</summary>
public static class WaterSpans
{
    /// <summary>The selection's spans.</summary>
    public static List<CellBox> OfSelection(ISelection s)
    {
        var b = s.Bounds;
        var spans = new List<CellBox>();
        if (s.CellCount == b.Count)
        {
            // s8-1218: a row longer than one Kiln call takes (4,096 cells across, 4,194,304 in all) goes in pieces.
            int piece = (int)Math.Clamp(Ops.CellIo.KilnBoxCells / Math.Max(1, b.SizeY), 1, Ops.CellIo.KilnAxisCells);
            for (int z = 0; z < b.SizeZ; z++)
            for (int x = 0; x < b.SizeX; x += piece)
                spans.Add(new CellBox(b.X + x, b.Y, b.Z + z, Math.Min(piece, b.SizeX - x), b.SizeY, 1));
            return spans;
        }
        for (int z = b.Z; z < b.Z + b.SizeZ; z++)
        for (int x = b.X; x < b.X + b.SizeX; x++)
        {
            int start = -1;
            for (int y = b.Y; y <= b.Y + b.SizeY; y++)
            {
                bool inside = y < b.Y + b.SizeY && s.Contains(new CellPos(x, y, z));
                if (inside && start < 0) start = y;
                else if (!inside && start >= 0)
                {
                    spans.Add(new CellBox(x, start, z, 1, y - start, 1));
                    start = -1;
                }
            }
        }
        return spans;
    }

    /// <summary>One span per run of cells in a column, from a set of cells (a flood fill's).</summary>
    public static List<CellBox> OfCells(IEnumerable<CellPos> cells)
    {
        var spans = new List<CellBox>();
        foreach (var column in cells.GroupBy(c => (c.X, c.Z)).OrderBy(g => g.Key.Z).ThenBy(g => g.Key.X))
        {
            var ys = column.Select(c => c.Y).Distinct().Order().ToArray();
            int start = 0;
            for (int i = 1; i <= ys.Length; i++)
            {
                if (i < ys.Length && ys[i] == ys[i - 1] + 1) continue;
                spans.Add(new CellBox(column.Key.X, ys[start], column.Key.Z, 1, ys[i - 1] - ys[start] + 1, 1));
                start = i;
            }
        }
        return spans;
    }

    /// <summary>A round area around <paramref name="centre"/>: the columns within <paramref name="radius"/> cells (as
    /// <c>//fill</c> counts them), from <paramref name="radius"/> cells below the centre to as many above. One span per row.</summary>
    public static List<CellBox> Disc(CellPos centre, int radius)
    {
        var spans = new List<CellBox>();
        int y = checked(centre.Y - radius), height = checked(2 * radius + 1);
        for (int dz = -radius; dz <= radius; dz++)
        {
            int dx = radius;
            while (dx >= 0 && !Tools.FloodFill.InRadius(dx, dz, radius)) dx--;
            if (dx < 0) continue;
            spans.Add(new CellBox(checked(centre.X - dx), y, checked(centre.Z + dz), 2 * dx + 1, height, 1));
        }
        return spans;
    }

    /// <summary>How many columns the spans cover.</summary>
    public static int Columns(IEnumerable<CellBox> spans) =>
        spans.SelectMany(s => Enumerable.Range(0, s.SizeX).SelectMany(x => Enumerable.Range(0, s.SizeZ).Select(z => (s.X + x, s.Z + z))))
            .Distinct().Count();

    /// <summary>The bounds of the spans (an empty box when there are none).</summary>
    public static CellBox Bounds(IReadOnlyList<CellBox> spans)
    {
        if (spans.Count == 0) return default;
        int x0 = spans.Min(s => s.X), y0 = spans.Min(s => s.Y), z0 = spans.Min(s => s.Z);
        int x1 = spans.Max(s => s.X + s.SizeX), y1 = spans.Max(s => s.Y + s.SizeY), z1 = spans.Max(s => s.Z + s.SizeZ);
        return new CellBox(x0, y0, z0, x1 - x0, y1 - y0, z1 - z0);
    }
}

/// <summary>Kiln.Water's reasons in players' words (<c>water.reasons.*</c>, <c>water.words.*</c> in locales/en.json). The
/// overloads without a language are English. Kiln's own English reasons are matched here, not shown: they are not texts.</summary>
public static class WaterWords
{
    /// <summary>The plain words for one of Kiln's water reasons, in English.</summary>
    public static string Plain(string kilnReason) => Plain(ShaperLocale.English, kilnReason);

    /// <summary>The plain words for one of Kiln's water reasons, in <paramref name="language"/> (a player's). Unknown reasons
    /// get a general sentence (the server log keeps Kiln's own words).</summary>
    public static string Plain(string? language, string kilnReason)
    {
        string r = kilnReason.Trim();
        if (r.Length == 0) return "";
        bool Has(string s) => r.Contains(s, StringComparison.OrdinalIgnoreCase);
        if (Has("pass InBases") || Has("inside a base")) return ShaperLocale.In(language, "water.reasons.in_base");
        if (Has("may not edit that base")) return ShaperLocale.In(language, "water.reasons.base_cant_build");
        if (Has("protected zone")) return ShaperLocale.In(language, "water.reasons.protected_zone");
        if (Has("mapping is unavailable") || Has("checks are unavailable"))
            return ShaperLocale.In(language, "water.reasons.checks_unavailable");
        if (Has("outside the voxel grid") || Has("outside the water area") || Has("outside the grid")) return ShaperLocale.In(language, "water.past_edge");
        if (Has("water is off")) return ShaperKilnVersion.WaterNeedsIn(language);
        if (Has("isn't loaded") || Has("aren't loaded") || Has("not loaded")) return ShaperLocale.In(language, "water.reasons.not_loaded");
        if (Has("not ready yet")) return ShaperLocale.In(language, "water.reasons.not_ready");
        if (Has("budget is spent")) return ShaperLocale.In(language, "water.reasons.busy");
        if (Has("ran out of room")) return ShaperLocale.In(language, "water.reasons.no_room");
        if (Has("server stopped") || Has("mod unloaded")) return ShaperLocale.In(language, "water.reasons.server_stopped");
        // Kiln.Water's only "canceled" is a Build.Editing veto: another mod said no. Shaper's own cancel is said elsewhere.
        if (Has("canceled")) return ShaperLocale.In(language, "water.reasons.another_mod");
        // A Kiln that still caps the height (before kw-nolimits) says how tall it takes: pass that on (Kiln's own words).
        if (Has("cells tall")) return KilnSentence(language, r);
        return ShaperLocale.In(language, "water.reasons.refused_part");
    }

    /// <summary>Kiln's own words as a sentence, without the technical notes in brackets.</summary>
    private static string KilnSentence(string? language, string reason)
    {
        int note = reason.IndexOf(" (", StringComparison.Ordinal);
        string text = (note > 0 ? reason[..note] : reason).Trim().TrimEnd('.');
        return text.Length == 0 ? ShaperLocale.In(language, "water.reasons.refused_part") : char.ToUpperInvariant(text[0]) + text[1..] + ".";
    }

    /// <summary>Kiln's undo reason as a sentence, in English.</summary>
    public static string Sentence(string kilnReason) => Sentence(ShaperLocale.English, kilnReason);

    /// <summary>Kiln's undo reason as a sentence: Kiln's own plain words ("some water had flowed or drained away since"),
    /// each technical part turned into players' words in <paramref name="language"/>.</summary>
    public static string Sentence(string? language, string kilnReason)
    {
        // "N cells changed since and were left alone": the undo reply already counts those cells.
        var parts = kilnReason.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(p => !p.Contains("cells changed since", StringComparison.OrdinalIgnoreCase))
            .Select(p => p.Equals("some water had flowed or drained away since, or could not be restored", StringComparison.OrdinalIgnoreCase)
                ? ShaperLocale.In(language, "water.reasons.flowed_away")
                : Operations.UndoObjectWords.SentenceIn(language, p) is { } objects ? objects // a paste with water and objects
                : Operations.UndoObjectWords.IsRest(p) ? ""
                : IsPlain(p) ? Capital(p) : Plain(language, p)).Where(p => p.Length > 0).Distinct().ToArray();
        return string.Join(" ", parts.Select(p => p.EndsWith('.') ? p : p + "."));
    }

    private static bool IsPlain(string p) =>
        p.Contains("flowed", StringComparison.OrdinalIgnoreCase) || p.Contains("drained", StringComparison.OrdinalIgnoreCase) ||
        p.Contains("left alone", StringComparison.OrdinalIgnoreCase) || p.Contains("could not be put back", StringComparison.OrdinalIgnoreCase) ||
        p.Contains("could not be removed", StringComparison.OrdinalIgnoreCase);

    private static string Capital(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    /// <summary>"about 412 cells of water" (whole cells; "less than a cell" below one), in English.</summary>
    public static string Volume(double cells) => Volume(ShaperLocale.English, cells);

    /// <summary>"about 412 cells of water" (whole cells; "less than a cell" below one), in <paramref name="language"/>.</summary>
    public static string Volume(string? language, double cells)
    {
        if (cells <= 0) return ShaperLocale.In(language, "water.words.no_water");
        if (cells < 1) return ShaperLocale.In(language, "water.words.less_than_a_cell");
        double n = Math.Round(cells);
        return n == 1 ? ShaperLocale.In(language, "water.words.volume_one", n) : ShaperLocale.In(language, "water.words.volume_other", n);
    }

    /// <summary>"412 columns", in English.</summary>
    public static string Columns(int n) => Columns(ShaperLocale.English, n);

    /// <summary>"412 columns", in <paramref name="language"/>.</summary>
    public static string Columns(string? language, int n) =>
        n == 1 ? ShaperLocale.In(language, "water.words.columns_one", n) : ShaperLocale.In(language, "water.words.columns_other", n);
}
