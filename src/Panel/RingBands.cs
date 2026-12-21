namespace KilnShaper.Panel;

/// <summary>What one tile of the outer band is: a tool (<see cref="Index"/> into the job's <see cref="ShaperJob.Fan"/>), one
/// of the section's groups (<see cref="Index"/> into <see cref="ShaperJob.RingGroups"/>), or the open group's way back.</summary>
public enum BandTileKind { None, Tool, Group, Back }

/// <inheritdoc cref="BandTileKind"/>
public readonly record struct BandTile(BandTileKind Kind, int Index = -1)
{
    public static BandTile None { get; } = new(BandTileKind.None);
}

/// <summary>The ring's outer band for each section and level (1.7.0, HadToRegister's design). A section without groups shows
/// every tool, as before. A section with groups shows its groups (wider tiles); opening one shows that group's tools in
/// the same band, in place of the groups, behind a Back tile at the band's start. Every level uses the same radii, so the
/// ring never reaches farther out than 1.6.1's. <c>group</c> is the open group's index, -1 for the section's first level.
/// Pure: the gesture hit-tests with it, the panel draws with it, the tests check it.</summary>
public static class RingBands
{
    /// <summary>A group tile's sweep: wider than a tool's, so a group's name and its tool count sit side by side easily.</summary>
    public const float GroupDegrees = 40;

    // Per section: each group's tools as indexes into the job's Fan (the jobs never change, so worked out once).
    private static readonly int[][][] groupTools = ShaperJobs.Ring.Select(j => j.RingGroups.Select(g => g.Tools.Select(id =>
    {
        int at = -1;
        for (int i = 0; i < j.Variants.Count; i++) if (j.Variants[i].Id == id) at = i;
        return at >= 0 ? at : throw new InvalidOperationException($"ring group {j.Id}.{g.Id} names {id}, which {j.Id} has no tool for");
    }).ToArray()).ToArray()).ToArray();

    /// <summary>Whether section <paramref name="sector"/> shows groups first.</summary>
    public static bool Grouped(int sector) => sector is >= 0 and < PaletteGeometry.Sectors && groupTools[sector].Length > 0;

    /// <summary>The open group, or -1 when <paramref name="group"/> isn't one of the section's.</summary>
    public static int Level(int sector, int group) => Grouped(sector) && group >= 0 && group < groupTools[sector].Length ? group : -1;

    /// <summary>How many tiles the band shows for section <paramref name="sector"/> at level <paramref name="group"/>.</summary>
    public static int Count(int sector, int group)
    {
        if (sector is < 0 or >= PaletteGeometry.Sectors) return 0;
        if (!Grouped(sector)) return ShaperJobs.Ring[sector].FanCount;
        int g = Level(sector, group);
        return g < 0 ? groupTools[sector].Length : 1 + groupTools[sector][g].Length;
    }

    /// <summary>A tile's sweep at this level: a group tile's, else a tool's (the Back tile is tool-sized).</summary>
    public static float Degrees(int sector, int group) =>
        Grouped(sector) && Level(sector, group) < 0 ? GroupDegrees : PaletteGeometry.ToolDegrees;

    /// <summary>What tile <paramref name="tile"/> of the band is.</summary>
    public static BandTile Tile(int sector, int group, int tile)
    {
        if (tile < 0 || tile >= Count(sector, group)) return BandTile.None;
        if (!Grouped(sector)) return new(BandTileKind.Tool, tile);
        int g = Level(sector, group);
        if (g < 0) return new(BandTileKind.Group, tile);
        return tile == 0 ? new(BandTileKind.Back) : new(BandTileKind.Tool, groupTools[sector][g][tile - 1]);
    }

    /// <summary>The tools of group <paramref name="group"/>, as indexes into the job's Fan.</summary>
    public static IReadOnlyList<int> Tools(int sector, int group) => Level(sector, group) is var g and >= 0 ? groupTools[sector][g] : [];

    /// <summary>The group holding tool <paramref name="tool"/> (an index into the Fan), or -1.</summary>
    public static int GroupOf(int sector, int tool)
    {
        if (!Grouped(sector)) return -1;
        for (int g = 0; g < groupTools[sector].Length; g++)
            if (Array.IndexOf(groupTools[sector][g], tool) >= 0) return g;
        return -1;
    }

    /// <summary>The band tile showing tool <paramref name="tool"/> at this level: the tool's own tile, the tile of the group
    /// holding it (the section's groups are showing), or -1 (another group is open).</summary>
    public static int TileOf(int sector, int group, int tool)
    {
        if (!Grouped(sector)) return tool >= 0 && tool < ShaperJobs.Ring[sector].FanCount ? tool : -1;
        int g = Level(sector, group);
        if (g < 0) return GroupOf(sector, tool);
        int at = Array.IndexOf(groupTools[sector][g], tool);
        return at < 0 ? -1 : at + 1;
    }

    /// <summary>A tile's final hit region (the drawn tile only animates toward it).</summary>
    public static PaletteArc Arc(int sector, int group, int tile)
    {
        int count = Count(sector, group);
        return PaletteGeometry.BandArc(PaletteGeometry.SectorDegrees(sector), tile, count, Degrees(sector, group), 1, Offset(sector, group, tile, count));
    }

    /// <summary>The extra degrees between an ungrouped band's own halves (<see cref="PaletteGeometry.GroupOffset"/>); none in a
    /// grouped section, whose levels each show one list.</summary>
    public static float Offset(int sector, int group, int tile, float count) =>
        Grouped(sector) ? 0 : PaletteGeometry.GroupOffset(sector, tile, count);

    /// <summary>The tile under (<paramref name="dx"/>, <paramref name="dy"/>), or -1.</summary>
    public static int TileAt(float dx, float dy, int sector, int group)
    {
        int count = Count(sector, group);
        for (int i = 0; i < count; i++)
            if (Arc(sector, group, i).Contains(dx, dy)) return i;
        return -1;
    }

    /// <summary>The most tiles any band shows.</summary>
    public static int MaxTiles { get; } = Enumerable.Range(0, PaletteGeometry.Sectors)
        .SelectMany(s => new[] { -1 }.Concat(Enumerable.Range(0, groupTools[s].Length)).Select(g => Count(s, g))).Max();

    // Where each (section, level)'s tiles start in a flat list of every band tile (the panel keeps one text layout per slot).
    private static readonly int[][] slotStarts = SlotStarts();
    private static int[][] SlotStarts()
    {
        int total = 0;
        var starts = new int[PaletteGeometry.Sectors][];
        for (int s = 0; s < PaletteGeometry.Sectors; s++)
        {
            starts[s] = new int[groupTools[s].Length + 1];
            for (int g = -1; g < groupTools[s].Length; g++) { starts[s][g + 1] = total; total += Count(s, g); }
        }
        slots = total;
        return starts;
    }
    private static int slots;

    /// <summary>How many band tiles there are in all, at every level of every section.</summary>
    public static int Slots { get { _ = slotStarts; return slots; } }

    /// <summary>Tile <paramref name="tile"/> of a band's place in the flat list of every band tile (0 .. <see cref="Slots"/>).</summary>
    public static int Slot(int sector, int group, int tile) => slotStarts[sector][Level(sector, group) + 1] + tile;

    /// <summary>Every band the ring can show, each as (section, level).</summary>
    public static IEnumerable<(int Sector, int Group)> All() => Enumerable.Range(0, PaletteGeometry.Sectors)
        .SelectMany(s => new[] { -1 }.Concat(Enumerable.Range(0, groupTools[s].Length)).Select(g => (s, g)))
        .Where(b => Count(b.s, b.g) > 0);

    /// <summary>The next tile from <paramref name="tile"/> by <paramref name="steps"/> (the wheel or a shoulder button), around
    /// the band; from none, the first tool (forward: past an open group's Back, which is one step back from it) or the last
    /// tile (back).</summary>
    public static int Step(int sector, int group, int tile, int steps)
    {
        int count = Count(sector, group);
        if (count == 0 || steps == 0) return tile;
        if (tile < 0 || tile >= count)
        {
            int first = count > 1 && Tile(sector, group, 0).Kind == BandTileKind.Back ? 1 : 0;
            int at = steps > 0 ? first + steps - 1 : count + steps;
            return (at % count + count) % count;
        }
        return ((tile + steps) % count + count) % count;
    }
}
