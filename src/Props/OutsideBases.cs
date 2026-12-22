using Kiln;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Server;

namespace KilnShaper.Props;

/// <summary>DATA-3: the game keeps an object that a mod placed only inside a base; anywhere else it is gone after the next
/// restart (Kiln's docs, Props). Nothing is refused for it: the answer says so while the player can still choose another
/// spot, or put a Flame Altar there first.</summary>
public static class OutsideBases
{
    /// <summary>How many of <paramref name="placed"/> stand outside every base.</summary>
    public static int Count(OperationContext context, IReadOnlyCollection<WorldPosition> placed)
    {
        if (placed.Count == 0 || context.Services is not { } services) return 0;
        var cells = placed.Select(context.World.CellOf).ToArray();
        int x = cells.Min(c => c.X), y = cells.Min(c => c.Y), z = cells.Min(c => c.Z);
        var around = new CellBox(x, y, z, cells.Max(c => c.X) - x + 1, cells.Max(c => c.Y) - y + 1, cells.Max(c => c.Z) - z + 1);
        IReadOnlyList<TouchedBase> bases;
        try { bases = services.Guard.BasesTouching(context.Caller.Player, around); }
        catch (Exception e) when (e is not OutOfMemoryException) { return 0; } // the edit is done by now: a note never undoes it
        return cells.Count(c => !bases.Any(b => b.Inside.Contains(c)));
    }

    /// <summary>The sentence for the answer (empty, or starting with a space) in the player's language.</summary>
    public static string Note(OperationContext context, IReadOnlyCollection<WorldPosition> placed)
    {
        int n = Count(context, placed);
        return n == 0 ? "" : " " + (n == 1 ? ShaperLocale.In(context.Language, "props.outside_base_one", AreaObjects.Objects(context.Language, n))
            : ShaperLocale.In(context.Language, "props.outside_base_other", AreaObjects.Objects(context.Language, n)));
    }
}
