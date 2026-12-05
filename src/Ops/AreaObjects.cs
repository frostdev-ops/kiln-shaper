using System.Globalization;
using Kiln;
using KilnShaper.Operations;
using KilnShaper.Props;
using KilnShaper.Protocol;

namespace KilnShaper.Ops;

/// <summary>What an area edit does with the objects it takes.</summary>
public enum AreaObjectUse
{
    /// <summary>Copies them and leaves them where they are (copy, repeat, Blueprint save).</summary>
    Copy,

    /// <summary>Takes them away to place them again (cut, move).</summary>
    Move,

    /// <summary>Removes them (<c>//set air</c>, Clear).</summary>
    Remove,
}

/// <summary>The objects one area edit takes, and what it tells the player about the ones it leaves.</summary>
/// <param name="Taken">The objects to copy, move or remove.</param>
/// <param name="Note">Plain words for the reply (empty, or starting with a space).</param>
public sealed record AreaObjectPick(PlacedProp[] Taken, string Note)
{
    /// <summary>Nothing taken, nothing to say.</summary>
    public static AreaObjectPick None { get; } = new([], "");
}

/// <summary>The one object rule of every area edit: copy, cut, paste, repeat, move, Blueprint save and load,
/// <c>//set air</c>, Clear and the Props tab's move, turn, copy and remove tools all take the same objects (<see cref="PropCatalogue.ResolveObject"/>: furniture, props,
/// stations, chests, trees, bushes, rocks, pickups), and <c>props=no</c> (or the word <c>noprops</c>) leaves them all
/// out. Whatever the edit can't take stays where it is, and the reply says so:
/// <list type="bullet">
/// <item>Flame Altars and blocked templates: never.</item>
/// <item>Logic the world runs on (spawn points, zones, labels): never, and not mentioned (players don't see it).</item>
/// <item>Objects with special settings (a loot chest's settings, an altar class, a network hold): not moved or removed.</item>
/// <item>A container with items: removing it takes the items too (Kiln 32.18's undo brings them back), so it is only
/// removed (or cut, or moved) with <c>confirm</c>, until a lab shows the game doesn't also drop them (which would duplicate
/// them on undo).</item>
/// <item>A size Shaper can't place again (an uneven stretch, or any other size on a game build without
/// <c>build.prop_scale</c>): not copied, cut or moved; <c>//set air</c> still removes it.</item>
/// </list></summary>
internal static class AreaObjects
{
    /// <summary>Whether the request wants objects: not <c>props=no</c> and not the word <c>noprops</c>.</summary>
    public static bool Wanted(OperationContext ctx) =>
        !ctx.Args.Items.Any(p => p.Key.StartsWith('#') && p.Value.Equals("noprops", StringComparison.OrdinalIgnoreCase)) &&
        ClipboardArgs.Bool(ctx.Args, "props", true);

    /// <summary>A positional word, or null for the words <c>confirm</c> and <c>noprops</c> (they may come where an
    /// operation reads an optional count or direction: <c>/sh move confirm</c>).</summary>
    public static string? Word(string? word) =>
        word is not null && (word.Equals("confirm", StringComparison.OrdinalIgnoreCase) || word.Equals("noprops", StringComparison.OrdinalIgnoreCase))
            ? null : word;

    /// <summary>A typed <c>confirm</c> word (or <c>confirm=yes</c>).</summary>
    public static bool Confirmed(OperationContext ctx) => ctx.Args.GetBool("confirm") || ctx.Args.Items.Any(IsConfirmWord);

    /// <summary>The objects in the selection that the edit takes (an object belongs to the cell its position is in).</summary>
    public static AreaObjectPick Pick(OperationContext ctx, IPropWorld world, AreaObjectUse use)
    {
        if (!Wanted(ctx) || ctx.Selection is not { } selection) return AreaObjectPick.None;
        return Classify(ctx, world, use, world.Query(selection.Bounds).Where(p => selection.Contains(ctx.World.CellOf(p.Position))).ToArray());
    }

    /// <summary>perf-mod: <see cref="Pick"/>, with each object's settings and contents read over ticks (at most four times
    /// <see cref="ShaperServerSettings.EditObjectsPerTick"/> objects a tick, within the edit's time), so an area with
    /// thousands of objects never reads them all in one tick. Tick thread; the same pick.</summary>
    public static async Task<AreaObjectPick> PickAsync(OperationContext ctx, IPropWorld world, AreaObjectUse use)
    {
        if (!Wanted(ctx) || ctx.Selection is not { } selection) return AreaObjectPick.None;
        var found = world.Query(selection.Bounds).Where(p => selection.Contains(ctx.World.CellOf(p.Position))).ToArray();
        var identity = new Dictionary<EntityId, PropIdentityState>();
        var items = new Dictionary<EntityId, int?>();
        if (ctx.Grant.Props && !(use == AreaObjectUse.Remove && (ctx.Request.Flags & RequestFlags.Temporary) != 0))
        {
            var pace = new CellIo.Pacer(ctx, 4 * CellIo.ObjectsPerTick(ctx));
            foreach (var p in found)
            {
                if (!Candidate(world, p)) continue;
                await pace.Step();
                if (use != AreaObjectUse.Copy) identity[p.Entity] = world.IdentityState(p.Entity);
                items[p.Entity] = world.ItemsInside(p.Entity);
            }
        }
        return Classify(ctx, world, use, found,
            e => identity.TryGetValue(e, out var s) ? s : world.IdentityState(e), e => items.TryGetValue(e, out var n) ? n : world.ItemsInside(e));
    }

    /// <summary>Whether the rule looks at an object at all: not an altar, and a template the server knows to place.</summary>
    private static bool Candidate(IPropWorld world, PlacedProp p) =>
        (p.Flags & PropFlags.Altar) == 0 && world.Catalogue.ResolveObject(p.Template) is not null;

    /// <summary>Which of these objects the edit takes, by the one rule (area edits and the Props tab's move, turn, copy and
    /// remove tools alike), and the plain words about the rest.</summary>
    public static AreaObjectPick Classify(OperationContext ctx, IPropWorld world, AreaObjectUse use, IReadOnlyList<PlacedProp> found) =>
        Classify(ctx, world, use, found, world.IdentityState, world.ItemsInside);

    private static AreaObjectPick Classify(OperationContext ctx, IPropWorld world, AreaObjectUse use, IReadOnlyList<PlacedProp> found,
        Func<EntityId, PropIdentityState> identityOf, Func<EntityId, int?> itemsOf)
    {
        if (found.Count == 0) return AreaObjectPick.None;
        int guarded = 0;
        var candidates = new List<PlacedProp>();
        foreach (var p in found)
        {
            if ((p.Flags & PropFlags.Altar) != 0) { guarded++; continue; }
            if (world.Catalogue.ResolveObject(p.Template) is null)
            {
                // A blocked template, or something a player placed that the server's list doesn't know, is worth a word;
                // logic the world runs on (spawn points, zones) is not: players don't see it.
                if (world.Catalogue.IsBlocked(p.Template) || (p.Flags & PropFlags.Placed) != 0) guarded++;
                continue;
            }
            candidates.Add(p);
        }
        bool changes = use != AreaObjectUse.Copy;
        string note = guarded == 0 ? "" : changes
            ? Sentence(guarded, " Flame Altar or protected object was left in place.", " Flame Altars or protected objects were left in place.")
            : Sentence(guarded, " Flame Altar or protected object was left out.", " Flame Altars or protected objects were left out.");
        if (candidates.Count == 0) return new([], note);
        if (!ctx.Grant.Props)
            return new([], changes ? " Objects stayed where they are: you can't change objects here." : " Objects were left out: you can't place objects here.");
        if (use == AreaObjectUse.Remove && (ctx.Request.Flags & RequestFlags.Temporary) != 0)
            return new([], note + " Objects stayed where they are: a temporary edit doesn't remove them.");

        bool confirmed = Confirmed(ctx);
        int special = 0, uneven = 0, sized = 0, full = 0, unknown = 0, emptied = 0, copiedFull = 0, lostStretch = 0, lostSize = 0;
        var taken = new List<PlacedProp>(candidates.Count);
        foreach (var p in candidates)
        {
            if (changes && identityOf(p.Entity) != PropIdentityState.None) { special++; continue; }
            var size = PropScales.Uniform(p.Scale);
            if (use != AreaObjectUse.Remove)
            {
                if (size is null) { uneven++; continue; }
                if (!PropScales.IsNormal(size.Value) && !world.ScaleAvailable) { sized++; continue; }
            }
            int? items = itemsOf(p.Entity);
            if (changes)
            {
                if (items is null && !confirmed) { unknown++; continue; }
                if (items > 0)
                {
                    if (!confirmed) { full++; continue; }
                    emptied++;
                }
                // Kiln 32.18's undo puts a removed object back at the size it had, except a size a placement can't set: an
                // uneven stretch, or any size but the usual one on a game build without build.prop_scale.
                if (size is null) lostStretch++;
                else if (!PropScales.IsNormal(size.Value) && !world.ScaleAvailable) lostSize++;
            }
            else if (items > 0) copiedFull++;
            taken.Add(p);
        }

        if (special > 0)
            note += Sentence(special, " object with special settings stayed where it is; clear its settings to include it.",
                " objects with special settings stayed where they are; clear their settings to include them.");
        if (uneven > 0)
            note += changes
                ? Sentence(uneven, " object stretched unevenly stayed where it is: Shaper can't place that shape again.",
                    " objects stretched unevenly stayed where they are: Shaper can't place that shape again.")
                : Sentence(uneven, " object stretched unevenly was left out: Shaper can't place that shape.",
                    " objects stretched unevenly were left out: Shaper can't place that shape.");
        if (sized > 0)
            note += changes
                ? Sentence(sized, " resized object stayed where it is: this server can't place objects at a different size.",
                    " resized objects stayed where they are: this server can't place objects at a different size.")
                : Sentence(sized, " resized object was left out: this server can't place objects at a different size.",
                    " resized objects were left out: this server can't place objects at a different size.");
        note += ItemsNote(ctx, full, unknown);
        if (emptied > 0)
            note += emptied == 1 ? " Removing 1 container takes the items in it too; Undo brings the items back."
                : string.Create(CultureInfo.InvariantCulture, $" Removing {emptied:N0} containers takes the items in them too; Undo brings the items back.");
        if (copiedFull > 0) note += " Containers are copied empty; their items stay in the originals.";
        if (lostStretch > 0)
            note += Sentence(lostStretch, " object stretched unevenly comes back unstretched if you undo.",
                " objects stretched unevenly come back unstretched if you undo.");
        if (lostSize > 0)
            note += Sentence(lostSize, " resized object comes back at the normal size if you undo: this server can't place objects at a different size.",
                " resized objects come back at the normal size if you undo: this server can't place objects at a different size.");
        return new(taken.ToArray(), note);
    }

    /// <summary>The words for objects left because they hold items (<paramref name="full"/>) or can't be checked for items
    /// (<paramref name="unknown"/>), and the command that removes them anyway: the pick's own check, and Kiln 32.18's check at
    /// the removal (<see cref="PropRemoval.HoldsItems"/>, <see cref="PropRemoval.ItemsUnreadable"/>).</summary>
    public static string ItemsNote(OperationContext ctx, int full, int unknown)
    {
        string note = "";
        if (full > 0)
            note += Sentence(full, " container with items stayed where it is: removing it destroys its items.",
                " containers with items stayed where they are: removing them destroys their items.");
        if (unknown > 0)
            note += Sentence(unknown, " object stayed where it is: Shaper can't check it for items right now.",
                " objects stayed where they are: Shaper can't check them for items right now.");
        if (full + unknown > 0) note += $" To remove {(full + unknown == 1 ? "it" : "them")} anyway: {ConfirmLine(ctx)}";
        return note;
    }

    /// <summary>A cut or move goes whole or not at all: the words when Kiln 32.18 kept one of its objects at the removal
    /// (<paramref name="kept"/>), before the put-back's words; <see cref="GoAheadLine"/> follows them.</summary>
    public static string KeptFailure(PropRemoval kept) => kept == PropRemoval.HoldsItems
        ? "A container got items in the meantime, and removing it would destroy them."
        : "Shaper can't check an object for items right now.";

    /// <summary>The command that goes ahead with what the items check stopped.</summary>
    public static string GoAheadLine(OperationContext ctx) => " To go ahead anyway: " + ConfirmLine(ctx);

    /// <summary>The most objects one edit may change for the caller's group (0: no limit), or a refusal past it.</summary>
    public static OperationOutcome? OverLimit(OperationContext ctx, int count)
    {
        return PropLimits.Over(ctx, count, out int limit)
            ? OperationOutcome.Refused(RefusalCode.TooLarge, string.Create(CultureInfo.InvariantCulture,
                $"This would change {count:N0} objects; your limit is {limit:N0} per edit. Add props=no to leave objects alone."))
            : null;
    }

    /// <summary>"1 object" or "3 objects".</summary>
    public static string Objects(int n) => n == 1 ? "1 object" : string.Create(CultureInfo.InvariantCulture, $"{n:N0} objects");

    /// <summary>The command to type to go ahead: the same words, the same switches and <c>confirm</c>.</summary>
    public static string ConfirmLine(OperationContext ctx)
    {
        var words = ctx.Args.Items.Where(p => p.Key is not ("preview.token" or "preview.auto" or "confirm") && !IsConfirmWord(p))
            .Select(p => p.Key.StartsWith('#') ? p.Value : p.Key + "=" + p.Value).ToList();
        if ((ctx.Request.Flags & RequestFlags.Temporary) != 0) words.Add("-t");
        if ((ctx.Request.Flags & RequestFlags.IncludeProtected) != 0) words.Add("-p");
        words.Add("confirm");
        return "/sh " + ctx.Request.Op + " " + string.Join(' ', words);
    }

    private static bool IsConfirmWord(KeyValuePair<string, string> p) =>
        p.Key.StartsWith('#') && p.Value.Equals("confirm", StringComparison.OrdinalIgnoreCase);

    private static string Sentence(int n, string one, string many) =>
        n == 1 ? " 1" + one : string.Create(CultureInfo.InvariantCulture, $" {n:N0}") + many;
}
