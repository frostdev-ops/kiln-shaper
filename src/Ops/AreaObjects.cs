using System.Globalization;
using Kiln;
using KilnShaper.Operations;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Selections;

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

    /// <summary>How many stay only because they hold items, or can't be checked for items: <c>confirm</c> takes these too.</summary>
    public int KeptItems { get; init; }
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
    /// <summary>Whether the request wants objects: not <c>props=no</c> and not an unconsumed <c>noprops</c> word.</summary>
    public static bool Wanted(OperationContext ctx) =>
        ClipboardArgs.Bool(ctx.Args, "props", true) &&
        !ClipboardArgs.HasFlagWord(ctx.Args, "noprops", skipSchemSlots: ClipboardArgs.IsSchematicOp(ctx.Request.Op));

    /// <summary>A positional word, or null for the words <c>confirm</c> and <c>noprops</c> (they may come where an
    /// operation reads an optional count or direction: <c>/sh move confirm</c>).</summary>
    public static string? Word(string? word) =>
        word is not null && (word.Equals("confirm", StringComparison.OrdinalIgnoreCase) || word.Equals("noprops", StringComparison.OrdinalIgnoreCase))
            ? null : word;

    /// <summary>The field of a preview's answer with <see cref="AreaObjectPick.KeptItems"/>, for the card's one-time switch
    /// "Also take chests with items (2)"; missing when nothing stays for its items. The switch sends <c>confirm=1</c>. Where
    /// nothing but those is left to change, the preview is refused, and the refusal has the field.</summary>
    public const string KeptItemsKey = "chests.kept";

    /// <summary><paramref name="refused"/>, a preview's answer that there is nothing to change, with the number of objects that
    /// stay for their items (<see cref="KeptItemsKey"/>).</summary>
    public static OperationOutcome WithKept(OperationContext ctx, OperationOutcome refused, int keptItems) =>
        ctx.PreviewOnly && keptItems > 0 ? refused with { Data = new ShaperArgs().Set(KeptItemsKey, keptItems) } : refused;

    /// <summary>A typed <c>confirm</c> word, or <c>confirm=1</c> (<c>yes</c>), typed or from the card.</summary>
    public static bool Confirmed(OperationContext ctx) => ctx.Args.GetBool("confirm") || ctx.Args.Items.Any(IsConfirmWord);

    /// <summary>The objects in the selection that the edit takes (an object belongs to the cell its position is in).</summary>
    public static AreaObjectPick Pick(OperationContext ctx, IPropWorld world, AreaObjectUse use)
    {
        if (!Wanted(ctx) || ctx.Selection is not { } selection) return AreaObjectPick.None;
        var found = Find(ctx, world, selection, use, out int reaching);
        return WithReach(ctx, Classify(ctx, world, use, found), reaching);
    }

    /// <summary>An object's position decides whether it belongs in the selection. On copy, explain pieces
    /// reaching in from outside. The additional bounds query never adds an object to an edit.</summary>
    private static PlacedProp[] Find(OperationContext ctx, IPropWorld world, ISelection selection, AreaObjectUse use, out int reaching)
    {
        reaching = 0;
        var bounds = selection.Bounds;
        var inside = world.Query(bounds).Where(p => selection.Contains(ctx.World.CellOf(p.Position))).ToArray();
        if (use != AreaObjectUse.Copy || !ctx.Grant.Props || bounds.IsEmpty) return inside;

        foreach (var geometry in world.Overlaps(ctx.World.CornerOf(bounds.Min), ctx.World.CornerOf(bounds.End)))
        {
            var p = geometry.Prop;
            if ((geometry.Model ?? geometry.Collider) is not { } extent || geometry.HasVisibleModel == false ||
                selection.Contains(ctx.World.CellOf(p.Position)) || !Candidate(world, p)) continue;
            if (SelectionOverlap.ReachesInto(extent, selection, ctx.World)) reaching++;
        }
        return inside;
    }

    private static AreaObjectPick WithReach(OperationContext ctx, AreaObjectPick pick, int reaching) => reaching == 0 ? pick : pick with
    {
        Note = pick.Note + Sentence(reaching, ShaperLocale.In(ctx.Language, "ops.objects.reach_left_out_one", reaching),
            ShaperLocale.In(ctx.Language, "ops.objects.reach_left_out_other", reaching)),
    };

    /// <summary>perf-mod: <see cref="Pick"/>, with each object's settings and contents read over ticks (at most four times
    /// <see cref="ShaperServerSettings.EditObjectsPerTick"/> objects a tick, within the edit's time), so an area with
    /// thousands of objects never reads them all in one tick. Tick thread; the same pick.</summary>
    public static async Task<AreaObjectPick> PickAsync(OperationContext ctx, IPropWorld world, AreaObjectUse use)
    {
        if (!Wanted(ctx) || ctx.Selection is not { } selection) return AreaObjectPick.None;
        var found = Find(ctx, world, selection, use, out int reaching);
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
        return WithReach(ctx, Classify(ctx, world, use, found,
            e => identity.TryGetValue(e, out var s) ? s : world.IdentityState(e), e => items.TryGetValue(e, out var n) ? n : world.ItemsInside(e)), reaching);
    }

    /// <summary>Whether the rule looks at an object at all: not an altar, not a living animal or NPC, and a template the
    /// server knows to place.</summary>
    private static bool Candidate(IPropWorld world, PlacedProp p) =>
        (p.Flags & PropFlags.Altar) == 0 && !world.Catalogue.IsLiving(p) && world.Catalogue.ResolveObject(p.Template) is not null;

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
            if (world.Catalogue.IsLiving(p)) continue;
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
        string l = ctx.Language;
        string note = guarded == 0 ? "" : changes
            ? Sentence(guarded, ShaperLocale.In(l, "ops.objects.guarded_kept_one", guarded), ShaperLocale.In(l, "ops.objects.guarded_kept_other", guarded))
            : Sentence(guarded, ShaperLocale.In(l, "ops.objects.guarded_left_out_one", guarded), ShaperLocale.In(l, "ops.objects.guarded_left_out_other", guarded));
        if (candidates.Count == 0) return new([], note);
        if (!ctx.Grant.Props)
            return new([], " " + (changes ? ShaperLocale.In(l, "ops.objects.no_props_change") : ShaperLocale.In(l, "ops.objects.no_props_place")));
        if (use == AreaObjectUse.Remove && (ctx.Request.Flags & RequestFlags.Temporary) != 0)
            return new([], note + " " + ShaperLocale.In(l, "ops.objects.temporary_keeps"));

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
            note += Sentence(special, ShaperLocale.In(l, "ops.objects.special_kept_one", special), ShaperLocale.In(l, "ops.objects.special_kept_other", special));
        if (uneven > 0)
            note += changes
                ? Sentence(uneven, ShaperLocale.In(l, "ops.objects.uneven_kept_one", uneven), ShaperLocale.In(l, "ops.objects.uneven_kept_other", uneven))
                : Sentence(uneven, ShaperLocale.In(l, "ops.objects.uneven_left_out_one", uneven), ShaperLocale.In(l, "ops.objects.uneven_left_out_other", uneven));
        if (sized > 0)
            note += changes
                ? Sentence(sized, ShaperLocale.In(l, "ops.objects.resized_kept_one", sized), ShaperLocale.In(l, "ops.objects.resized_kept_other", sized))
                : Sentence(sized, ShaperLocale.In(l, "ops.objects.resized_left_out_one", sized), ShaperLocale.In(l, "ops.objects.resized_left_out_other", sized));
        note += ItemsNote(ctx, full, unknown);
        bool undo = KernelOperation.UndoWorks(ctx);
        if (emptied > 0)
            note += undo
                ? Sentence(emptied, ShaperLocale.In(l, "ops.objects.emptied_one", emptied), ShaperLocale.In(l, "ops.objects.emptied_other", emptied))
                : Sentence(emptied, ShaperLocale.In(l, "ops.objects.emptied_no_undo_one", emptied), ShaperLocale.In(l, "ops.objects.emptied_no_undo_other", emptied));
        if (copiedFull > 0) note += " " + ShaperLocale.In(l, "ops.objects.copied_empty");
        if (undo && lostStretch > 0)
            note += Sentence(lostStretch, ShaperLocale.In(l, "ops.objects.undo_unstretched_one", lostStretch),
                ShaperLocale.In(l, "ops.objects.undo_unstretched_other", lostStretch));
        if (undo && lostSize > 0)
            note += Sentence(lostSize, ShaperLocale.In(l, "ops.objects.undo_normal_size_one", lostSize),
                ShaperLocale.In(l, "ops.objects.undo_normal_size_other", lostSize));
        return new(taken.ToArray(), note) { KeptItems = full + unknown };
    }

    /// <summary>The words for objects left because they hold items (<paramref name="full"/>) or can't be checked for items
    /// (<paramref name="unknown"/>), and the command that removes them anyway: the pick's own check, and Kiln 32.18's check at
    /// the removal (<see cref="PropRemoval.HoldsItems"/>, <see cref="PropRemoval.ItemsUnreadable"/>).</summary>
    public static string ItemsNote(OperationContext ctx, int full, int unknown)
    {
        string note = "", l = ctx.Language;
        if (full > 0)
            note += Sentence(full, ShaperLocale.In(l, "ops.objects.full_kept_one", full), ShaperLocale.In(l, "ops.objects.full_kept_other", full));
        if (unknown > 0)
            note += Sentence(unknown, ShaperLocale.In(l, "ops.objects.unchecked_kept_one", unknown), ShaperLocale.In(l, "ops.objects.unchecked_kept_other", unknown));
        if (full + unknown > 0)
            note += " " + (full + unknown == 1 ? ShaperLocale.In(l, "ops.objects.remove_anyway_one", ConfirmLine(ctx))
                : ShaperLocale.In(l, "ops.objects.remove_anyway_other", ConfirmLine(ctx)));
        return note;
    }

    /// <summary>A cut or move goes whole or not at all: the words when Kiln 32.18 kept one of its objects at the removal
    /// (<paramref name="kept"/>), before the put-back's words; <see cref="GoAheadLine"/> follows them.</summary>
    public static string KeptFailure(PropRemoval kept, string? language) => kept == PropRemoval.HoldsItems
        ? ShaperLocale.In(language, "ops.objects.got_items")
        : ShaperLocale.In(language, "ops.objects.cant_check_items");

    /// <summary>The command that goes ahead with what the items check stopped, after a typed one. The panel's next preview shows
    /// what holds items and has the switch for it.</summary>
    public static string GoAheadLine(OperationContext ctx) =>
        ctx.Caller.FromCommand ? " " + ShaperLocale.In(ctx.Language, "ops.objects.go_ahead", ConfirmLine(ctx)) : "";

    /// <summary>After a refusal about objects: how a typed command leaves them out. The panel has a switch for it.</summary>
    public static string LeaveOutLine(OperationContext ctx) =>
        ctx.Caller.FromCommand ? " " + ShaperLocale.In(ctx.Language, "ops.objects.leave_out_typed") : "";

    /// <summary>The most objects one edit may change for the caller's group (0: no limit), or a refusal past it.</summary>
    public static OperationOutcome? OverLimit(OperationContext ctx, int count)
    {
        return PropLimits.Over(ctx, count, out int limit)
            ? OperationOutcome.Refused(RefusalCode.TooLarge, ShaperLocale.In(ctx.Language, "ops.objects.over_limit", count, limit) + LeaveOutLine(ctx))
            : null;
    }

    /// <summary>"1 object" or "3 objects", in <paramref name="language"/> (the player's).</summary>
    public static string Objects(string? language, int n) =>
        n == 1 ? ShaperLocale.In(language, "ops.objects.count_one", n) : ShaperLocale.In(language, "ops.objects.count_other", n);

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

    // A sentence that follows another: the one-object text or the many-objects text (both already in the player's language).
    private static string Sentence(int n, string one, string many) => " " + (n == 1 ? one : many);
}
