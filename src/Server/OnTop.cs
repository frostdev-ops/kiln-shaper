using Kiln;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Selections;

namespace KilnShaper.Server;

/// <summary>The protected objects that stand right on top of an edit's area. They aren't in it, but they stand on its top layer: an edit
/// that takes that away is refused as if they were, one that only repaints it isn't. Most edits know which it is once they are planned:
/// the pipeline finds the objects with its other checks (<see cref="RequestPipeline"/>), and the operation shows its plan here. Tick
/// thread, one request.</summary>
internal sealed class OnTop(IReadOnlyList<(GuardedObject Object, CellBox Under)> objects, Func<GuardedObject[], OperationOutcome> refuse)
{
    /// <summary><see cref="OperationFootprint.Takes"/> of an edit that never takes anything away: it paints, or it only adds. What
    /// stands on top of its area never stops it.</summary>
    public static readonly Func<CellBox, bool> Never = _ => false;

    /// <summary><see cref="OperationFootprint.Takes"/> of an edit that asks <see cref="OperationContext.OnTop"/> once it is planned.
    /// Where nobody can ask it later, it counts as taking.</summary>
    public static readonly Func<CellBox, bool> OncePlanned = _ => true;

    // Ground whose top cell is still this full lies less than 3 cm lower than a full one's: the game draws its surface where the fill
    // passes one half on the way to the empty cell above.
    private const int StillFull = 230;

    /// <summary>Whether a cell that goes from one amount to another (0 empty, 255 full or a block) lets what stands on it down. As little as
    /// nobody can see doesn't count (Smooth moves a little at a time), and because only what is left counts, many small steps never add up
    /// to more.</summary>
    public static bool Sinks(int from, int to) => to < from && to < StillFull;

    private readonly bool[] loses = new bool[objects.Count];

    /// <summary>The cells each of them stands on, all in the area's top layer.</summary>
    public IEnumerable<CellBox> Under => objects.Select(o => o.Under);

    /// <summary>The refusal when <paramref name="plan"/> takes the ground from under any of them, or null.</summary>
    public OperationOutcome? Refusal(KernelPlan plan)
    {
        Note(plan);
        return Refusal();
    }

    /// <summary>Remembers what one part of an edit takes.</summary>
    public void Note(KernelPlan plan)
    {
        for (int i = 0; i < objects.Count; i++) loses[i] |= plan.Lowers(objects[i].Under);
    }

    /// <summary>A part that nobody can plan: they all count.</summary>
    public void NoteUnknown() => Array.Fill(loses, true);

    /// <summary>The refusal for what the parts so far take, or null.</summary>
    public OperationOutcome? Refusal()
    {
        var losing = objects.Where((_, i) => loses[i]).Select(o => o.Object).ToArray();
        return losing.Length == 0 ? null : refuse(losing);
    }

    /// <summary>The cells of <paramref name="area"/>'s top layer that <paramref name="o"/> stands on; an empty box when it is above the
    /// area but not on it; null when it isn't on top: it is in the area.
    /// <para>It stands on them up to half a cell above them. The game draws the ground's surface between the middles of two cells, so what
    /// stands higher stands on the next cell up, which isn't in the area. What sinks into the area is in it.</para></summary>
    public static CellBox? Below(GuardedObject o, CellBox area, IShaperWorld world)
    {
        const double hair = KilnGuardSource.Hair; // what only touches a side isn't in it; positions aren't exact either
        WorldPosition low = world.CornerOf(area.Min), high = world.CornerOf(area.End), at = o.Position;
        if (at.X >= low.X && at.X <= high.X && at.Z >= low.Z && at.Z <= high.Z && at.Y >= low.Y && at.Y < high.Y - hair) return null;
        double foot, x0, x1, z0, z1;
        if (FootprintReach.Measured(o) is { } body)
        {
            if (body.Intersects(new(low, new(high.X - hair, high.Y - hair, high.Z - hair)))) return null;
            (foot, x0, x1, z0, z1) = (Math.Min(body.Min.Y, at.Y), body.Min.X + hair, body.Max.X - hair, body.Min.Z + hair, body.Max.Z - hair);
        }
        else
        {
            // Nobody knows how wide it is: as wide as anywhere else.
            if (at.Y < high.Y - hair || at.Y > high.Y + world.CellSize + hair) return null;
            const double side = FootprintReach.FallbackSide;
            (foot, x0, x1, z0, z1) = (at.Y, at.X - side, at.X + side, at.Z - side, at.Z + side);
        }
        if (foot >= high.Y + world.CellSize / 2) return default(CellBox);
        CellPos from = world.CellOf(new(Math.Min(x0, x1), low.Y, Math.Min(z0, z1))), to = world.CellOf(new(Math.Max(x0, x1), low.Y, Math.Max(z0, z1)));
        int x = Math.Max(from.X, area.X), z = Math.Max(from.Z, area.Z), xEnd = Math.Min(to.X + 1, area.End.X), zEnd = Math.Min(to.Z + 1, area.End.Z);
        return xEnd <= x || zEnd <= z ? default : new CellBox(x, area.End.Y - 1, z, xEnd - x, 1, zEnd - z);
    }

    /// <summary>Whether <paramref name="o"/>, found somewhere around <paramref name="area"/>, is in it or stands right on top of it: by its
    /// position or its body, as Kiln finds the objects of a box (<see cref="KilnGuardSource"/>).</summary>
    public static bool InOrOn(GuardedObject o, CellBox area, IShaperWorld world)
    {
        var searched = WithTop(area);
        WorldPosition low = world.CornerOf(searched.Min), high = world.CornerOf(searched.End), at = o.Position;
        const double hair = KilnGuardSource.Hair;
        bool found = at.X >= low.X && at.X <= high.X && at.Y >= low.Y && at.Y <= high.Y && at.Z >= low.Z && at.Z <= high.Z ||
            o.Extent is { } body && body.Intersects(new(low, new(high.X - hair, high.Y - hair, high.Z - hair)));
        return found && Below(o, area, world) is not { IsEmpty: true };
    }

    /// <summary>The box the objects of an area are looked for in, when those on top of it count too: one cell taller.</summary>
    public static CellBox WithTop(CellBox area) => area.End.Y == int.MaxValue ? area : area with { SizeY = area.SizeY + 1 };
}
