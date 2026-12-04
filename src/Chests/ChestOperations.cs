using System.Globalization;
using System.Text.Json;
using Kiln;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Server;

namespace KilnShaper.Chests;

public sealed record ChestTarget(EntityId Chest, string DisplayName, WorldPosition Position);
public sealed record ChestRecord(ChestTarget Target, LootChestPolicy Policy, bool Active, bool Locked, int Fills);

/// <summary>Tick-thread chest services. The implementation uses Build for props and LootChests for per-instance data.</summary>
public interface IChestBackend
{
    bool Available { get; }
    bool LocksAvailable { get; }
    ChestCatalog Catalog { get; }
    ChestTarget? ResolveAim(WorldPosition point);
    ChestTarget? Find(EntityId chest);
    ChestRecord? Get(EntityId chest);
    IReadOnlyList<ChestRecord> All { get; }
    /// <summary>Sets a chest's loot settings; with <paramref name="history"/> (an edit group's options) the change is part of
    /// that undo step (Kiln 32.17's <c>LootChests.SetPolicy</c>), so undo and redo put the settings back.</summary>
    ChestChange Set(EntityId chest, LootChestPolicy policy, BuildOptions? history = null);
    /// <summary>Clears a chest's loot settings; with <paramref name="history"/>, as <see cref="Set"/>.</summary>
    ChestChange Clear(EntityId chest, BuildOptions? history = null);
    EntityId Place(ChestLook look, WorldPosition at, BuildOptions options);
    bool Remove(EntityId chest, BuildOptions options);
    Task<bool> Jump(EntityId player, WorldPosition at);
}

/// <summary>Common metadata for chest requests; M1's pipeline owns every access check.</summary>
public abstract class ChestOperationBase(IChestBackend backend) : IShaperOperation
{
    protected IChestBackend Backend { get; } = backend;
    public abstract string Id { get; }
    public string DisplayName => "Loot chests";
    public ShaperTabs Tab => ShaperTabs.Chests;
    public string PermissionNode => ShaperNodes.Chests;
    public virtual OperationTraits Traits => OperationTraits.None;
    public virtual bool SupportsPreview => false;
    public virtual string Usage => Id + " [chest=<chest>]";
    public virtual OperationFootprint Footprint(OperationContext context, out OperationOutcome? refusal)
    {
        refusal = Backend.Available ? null : Unavailable();
        return OperationFootprint.None;
    }
    public abstract Task<OperationOutcome> RunAsync(OperationContext context);
    protected static OperationOutcome Unavailable() => OperationOutcome.Refused(RefusalCode.Unavailable,
        "Loot chests are not available on this server right now.");
    protected static OperationOutcome Bad(string text) => OperationOutcome.Refused(RefusalCode.BadArguments, text);
    protected static OperationOutcome Missing() => OperationOutcome.Refused(RefusalCode.Nothing,
        "That chest is no longer here. Refresh the chest list and try again.");
    protected static bool TryId(ShaperArgs args, out EntityId chest)
    {
        chest = default;
        if (!args.TryGetLong("chest", out var n) || n <= 0 || n > uint.MaxValue) return false;
        chest = new((uint)n);
        return true;
    }
    internal static bool TryPoint(ShaperArgs args, out WorldPosition at)
    {
        at = default;
        if (!args.Has("x") || !args.Has("y") || !args.Has("z") ||
            !args.TryGetDouble("x", out var x) || !args.TryGetDouble("y", out var y) || !args.TryGetDouble("z", out var z)) return false;
        at = new(x, y, z);
        return true;
    }
    /// <summary>The room a chest takes around its origin, in metres: Kiln reports no prop bounds, so this is a generous
    /// box for the game's chests (up to 3 m wide and 2 m tall, origin at the bottom centre). Base checks use all of it.</summary>
    public const double HalfWidth = 1.5, Height = 2;

    internal static bool FitsGrid(IShaperWorld world, WorldPosition p)
    {
        double x = Math.Floor((p.X - world.Origin.X) / world.CellSize);
        double y = Math.Floor((p.Y - world.Origin.Y) / world.CellSize);
        double z = Math.Floor((p.Z - world.Origin.Z) / world.CellSize);
        return double.IsFinite(x) && double.IsFinite(y) && double.IsFinite(z) &&
            x >= int.MinValue && x < int.MaxValue && y >= int.MinValue && y < int.MaxValue && z >= int.MinValue && z < int.MaxValue;
    }

    /// <summary>The cells a chest at <paramref name="at"/> covers; false when any part is outside the building grid.</summary>
    public static bool TryChestBox(IShaperWorld world, WorldPosition at, out CellBox box)
    {
        box = default;
        var lo = new WorldPosition(at.X - HalfWidth, at.Y, at.Z - HalfWidth);
        var hi = new WorldPosition(at.X + HalfWidth, at.Y + Height, at.Z + HalfWidth);
        if (!FitsGrid(world, at) || !FitsGrid(world, lo) || !FitsGrid(world, hi)) return false;
        var a = world.CellOf(lo);
        var b = world.CellOf(hi);
        box = new CellBox(a.X, a.Y, a.Z, b.X - a.X + 1, b.Y - a.Y + 1, b.Z - a.Z + 1);
        return true;
    }

    /// <summary>Whether a non-admin may see or jump to this chest: the same base and own-bases rules as an edit of it.
    /// Fails closed without the server's guard.</summary>
    protected static bool MayReach(OperationContext context, ChestTarget target)
    {
        if (context.Grant.Admin) return true;
        if (context.Services is not { } services || !TryChestBox(context.World, target.Position, out var box)) return false;
        var touched = services.Guard.BasesTouching(context.Caller.Player, box);
        if (touched.Count > 0 && !context.Grant.Bases) return false;
        if (touched.Any(t => !t.MayBuild)) return false;
        return !context.Grant.OwnBasesOnly || RequestPipeline.Covered(box, touched.Select(t => t.Area).ToList());
    }

    protected static ShaperArgs PointData(ChestTarget target) => new ShaperArgs().Set("chest", (long)target.Chest.Value)
        .Set("name", target.DisplayName).Set("preview", "point").Set("x", target.Position.X).Set("y", target.Position.Y).Set("z", target.Position.Z);
}

/// <summary>Place, apply to aim, edit, or clear. Each request declares its actual server-resolved footprint before running.</summary>
public sealed class ChestOperation : ChestOperationBase
{
    public ChestOperation() : this(new KilnChestBackend()) { }
    public ChestOperation(ShaperServices services) : this(new KilnChestBackend(() => services.Settings)) { }
    public ChestOperation(IChestBackend backend) : base(backend) { }
    public override string Id => "chest";
    public override OperationTraits Traits => OperationTraits.Edits | OperationTraits.Props;
    public override bool SupportsPreview => true;
    public override string Usage => "chest action=place|apply|edit|clear [chest=<chest>] [x=<metres> y=<metres> z=<metres>] loot=<choice> [look=<choice>]";

    public override OperationFootprint Footprint(OperationContext context, out OperationOutcome? refusal)
    {
        var prepared = Prepare(context, out refusal);
        if (prepared is null) return OperationFootprint.None;
        // Check in doubles before CellOf can narrow to int. The whole chest counts, not just its origin cell.
        if (!TryChestBox(context.World, prepared.At, out var box))
        { refusal = Bad("Choose a place inside the world's building grid."); return OperationFootprint.None; }
        return new(box, 1);
    }

    private const string PreviewKey = "m6.chests.preview";
    /// <summary>History names: the chest and its settings are one step, so undo and redo take both.</summary>
    public const string ChangeLabel = "Change loot chest", ClearLabel = "Clear loot chest", PlaceLabel = "Place loot chest";
    private sealed record PreviewStamp(long Seed, WorldPosition At, EntityId Chest, KeyValuePair<string, string>[] Args);
    private sealed record Prepared(string Action, WorldPosition At, ChestTarget? Target, ChestLook? Look, LootChestPolicy? Policy);

    private Prepared? Prepare(OperationContext context, out OperationOutcome? refusal)
    {
        refusal = null;
        if (!Backend.Available) { refusal = Unavailable(); return null; }
        string action = (context.Args.NamedOr("action", 0) ?? "apply").ToLowerInvariant();
        if (action is not ("place" or "apply" or "edit" or "clear"))
        { refusal = Bad("Choose Place, Apply to aimed chest, Edit, or Clear."); return null; }
        ChestTarget? target = null;
        WorldPosition at;
        if (action == "place")
        {
            if (!TryPoint(context.Args, out at) || !FitsGrid(context.World, at))
            { refusal = Bad("Aim at a place inside the world's building grid first."); return null; }
            if ((context.Request.Flags & RequestFlags.Temporary) != 0)
            { refusal = Bad("Loot chests need to be kept so their loot and lock can be saved. Turn off Temporary first."); return null; }
        }
        else
        {
            if (action == "apply")
            {
                // Crosshair.Entity belongs to the CLIENT world on joined games. Resolve from the hit's world position instead.
                if (!TryPoint(context.Args, out var hit) || !FitsGrid(context.World, hit))
                { refusal = Bad("Aim at a chest inside the world's building grid first."); return null; }
                target = Backend.ResolveAim(hit);
                if (context.Args.Has("expected") && (!context.Args.TryGetLong("expected", out var expected) || target?.Chest.Value != expected))
                { refusal = Bad("The aimed chest changed. Preview it again before applying."); return null; }
            }
            else if (TryId(context.Args, out var id)) target = Backend.Find(id);
            if (target is null) { refusal = action == "apply" ? Bad("No chest was found at your aim. Move closer and aim at the chest itself.") : Missing(); return null; }
            at = target.Position;
        }
        if (action == "clear") return new(action, at, target, null, null);
        if (!ChestDraft.TryRead(context.Args, out var draft, out var error)) { refusal = Bad(error); return null; }
        var catalog = Backend.Catalog;
        ChestLook? look = null;
        if (action == "place")
        {
            look = catalog.Looks.FirstOrDefault(l => l.Id == draft!.Look);
            if (look is null) { refusal = Bad("Choose a chest look from the list. That look may no longer be available."); return null; }
        }
        var existing = target is null ? null : Backend.Get(target.Chest)?.Policy;
        if (!ChestPolicies.TryBuild(draft!, catalog, existing, Backend.LocksAvailable, out var policy, out error))
        { refusal = Bad(error); return null; }
        return new(action, at, target, look, policy);
    }

    public override async Task<OperationOutcome> RunAsync(OperationContext context)
    {
        var p = Prepare(context, out var refusal);
        if (p is null) return refusal!;
        context.Cancel.ThrowIfCancellationRequested();
        if (context.PreviewOnly)
        {
            context.State.Extra[PreviewKey] = new PreviewStamp(context.Request.Seed, p.At, p.Target?.Chest ?? EntityId.None, context.Args.Items.Where(a => a.Key != "expected").ToArray());
            var target = p.Target ?? new ChestTarget(EntityId.None, p.Look!.DisplayName, p.At);
            return OperationOutcome.Done(p.Action == "place" ? "Ready to place this chest." : "Ready to change this chest.", data: PointData(target));
        }
        // The panel freezes a nonzero seed with each preview. A chest replaced at the same aim between preview and
        // Enter must not inherit the old preview. Commands (seed zero) still use the same checked operation directly.
        if (context.Request.Seed != 0)
        {
            if (!context.State.Extra.TryGetValue(PreviewKey, out var saved) || saved is not PreviewStamp stamp ||
                stamp.Seed != context.Request.Seed || stamp.At != p.At || stamp.Chest != (p.Target?.Chest ?? EntityId.None) ||
                !stamp.Args.SequenceEqual(context.Args.Items.Where(a => a.Key != "expected")))
                return Bad("The chest or its settings changed. Preview it again before applying.");
            context.State.Extra.Remove(PreviewKey);
        }
        if (p.Action != "place")
        {
            // One undo step named for what it did: the change joins the group's transaction (a refused one records nothing).
            bool clear = p.Action == "clear";
            using var change = context.World.BeginGroup(context.Edit with { Label = clear ? ClearLabel : ChangeLabel });
            var result = clear ? Backend.Clear(p.Target!.Chest, change.Options) : Backend.Set(p.Target!.Chest, p.Policy!, change.Options);
            long journal = change.Commit();
            string undo = context.Grant.HistoryEntries <= 0 ? " Undo is off on this server."
                : clear ? " Undo puts the settings back." : " Undo puts the earlier settings back.";
            var outcome = ChestFeedback.Outcome(result, (clear
                ? "Loot settings cleared. The chest and its contents stay."
                : "Chest settings applied. Its look and contents stay.") + undo);
            return result.Ok ? outcome with { JournalId = journal } : outcome;
        }

        using var group = context.World.BeginGroup(context.Edit with { Label = PlaceLabel });
        var chest = Backend.Place(p.Look!, p.At, group.Options);
        if (chest.IsNone) return OperationOutcome.Refused(RefusalCode.WorldRefused, "The chest could not be placed there. Try another place.");
        bool configured = false;
        try
        {
            var result = Backend.Set(chest, p.Policy!, group.Options);
            // A freshly placed prop may not have its container yet. Retry this SAME entity, never place a second chest.
            for (int i = 0; result.Status == LootChestStatus.NotAChest && i < 4; i++)
            {
                // The request's tick wait (Kiln's Scheduler.NextTick on a server), never a timer.
                await context.NextTick();
                context.Cancel.ThrowIfCancellationRequested();
                result = Backend.Set(chest, p.Policy!, group.Options);
            }
            if (!result.Ok) return ChestFeedback.Outcome(result, "");
            configured = true;
            return OperationOutcome.Done("Loot chest placed.", journal: group.Commit(), data: PointData(new(chest, p.Look!.DisplayName, p.At)));
        }
        finally
        {
            if (!configured)
            {
                // Dispose commits; it does NOT roll back. Remove the failed new prop without recording a removed-prop
                // snapshot (undo must never resurrect a failed chest). Its placed-prop journal entry then becomes a no-op.
                var options = new BuildOptions { Actor = group.Options.Actor, Flags = group.Options.Flags, Journal = false };
                if (!Backend.Remove(chest, options))
                    throw new InvalidOperationException("The chest setup failed and its new chest could not be removed.");
            }
        }
    }
}

/// <summary>Read-only, paged list. Rows have no policy payload; edit fetches the current policy separately.</summary>
public sealed class ChestListOperation : ChestOperationBase
{
    public ChestListOperation() : this(new KilnChestBackend()) { }
    public ChestListOperation(IChestBackend backend) : base(backend) { }
    // Read-only: M1's read budget, never the edit budget (opening the tab must not make the next edit "too fast").
    public override OperationTraits Traits => OperationTraits.Read;
    public override string Id => "chest-list";
    public override Task<OperationOutcome> RunAsync(OperationContext context)
    {
        if (!Backend.Available) return Task.FromResult(Unavailable());
        var rows = Backend.All.Where(c => MayReach(context, c.Target)).OrderBy(c => c.Target.Chest.Value).Select(c => new ChestListRow(c.Target.Chest.Value,
            c.Target.DisplayName, c.Target.Position.X, c.Target.Position.Y, c.Target.Position.Z, c.Active, c.Locked, c.Fills));
        return Task.FromResult(ChestWire.Page(rows, context.Args, "Loot chests refreshed."));
    }
}

public sealed class ChestGetOperation : ChestOperationBase
{
    public ChestGetOperation() : this(new KilnChestBackend()) { }
    public ChestGetOperation(IChestBackend backend) : base(backend) { }
    // Read-only: M1's read budget, never the edit budget (opening the tab must not make the next edit "too fast").
    public override OperationTraits Traits => OperationTraits.Read;
    public override string Id => "chest-get";
    public override Task<OperationOutcome> RunAsync(OperationContext context)
    {
        if (!Backend.Available) return Task.FromResult(Unavailable());
        if (!TryId(context.Args, out var id) || Backend.Get(id) is not { } chest || !MayReach(context, chest.Target))
            return Task.FromResult(Missing());
        var args = ChestDraft.FromPolicy(chest.Policy).ToArgs();
        foreach (var pair in PointData(chest.Target).Items) args.Set(pair.Key, pair.Value);
        return Task.FromResult(OperationOutcome.Done("Chest settings loaded.", data: args));
    }
}

/// <summary>Jump only to a server-resolved chest, never to client-provided coordinates.</summary>
public sealed class ChestJumpOperation : ChestOperationBase
{
    public ChestJumpOperation() : this(new KilnChestBackend()) { }
    public ChestJumpOperation(IChestBackend backend) : base(backend) { }
    public override string Id => "chest-jump";
    public override async Task<OperationOutcome> RunAsync(OperationContext context)
    {
        if (!Backend.Available) return Unavailable();
        if (!TryId(context.Args, out var id) || Backend.Get(id) is not { } chest) return Missing();
        if (!MayReach(context, chest.Target))
            return OperationOutcome.Refused(RefusalCode.Base, "You can only jump to chests in places where you may build.");
        if (context.PreviewOnly) return OperationOutcome.Done("Ready to jump to the chest.", data: PointData(chest.Target));
        return await Backend.Jump(context.Caller.Player, chest.Target.Position)
            ? OperationOutcome.Done("Jumped to the chest.")
            : OperationOutcome.Refused(RefusalCode.WorldRefused, "You could not be moved to that chest. There may be no safe place beside it.");
    }
}

/// <summary>Server-provided visual picker pages; all rows are individually below the common wire text limit.</summary>
public sealed class ChestCatalogOperation : ChestOperationBase
{
    public ChestCatalogOperation() : this(new KilnChestBackend()) { }
    public ChestCatalogOperation(ShaperServices services) : this(new KilnChestBackend(() => services.Settings)) { }
    public ChestCatalogOperation(IChestBackend backend) : base(backend) { }
    // Read-only: M1's read budget, never the edit budget (opening the tab must not make the next edit "too fast").
    public override OperationTraits Traits => OperationTraits.Read;
    public override string Id => "chest-catalog";
    public override Task<OperationOutcome> RunAsync(OperationContext context)
    {
        if (!Backend.Available) return Task.FromResult(Unavailable());
        string term = context.Args.GetString("search").Trim();
        if (term.Length > 128) return Task.FromResult(Bad("Keep the search to 128 characters."));
        var catalog = Backend.Catalog;
        string kind = context.Args.GetString("kind", "looks");
        IEnumerable<ChestPickerRow>? rows = kind switch
        {
            "looks" => catalog.Looks.Select(l => new ChestPickerRow(l.Id, l.DisplayName, l.Icon.Value)),
            "loot" => catalog.Loot.Select(l => new ChestPickerRow(l.Id, l.DisplayName, l.Icon.Value)),
            "items" => catalog.Items.Select(i => new ChestPickerRow(i.Id.Value.ToString(CultureInfo.InvariantCulture), i.DisplayName, i.Id.Value)),
            _ => null,
        };
        if (rows is null) return Task.FromResult(Bad("Choose chest looks, loot, or lock items."));
        return Task.FromResult(ChestWire.Page(rows.Where(r => r.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase))
            .OrderBy(r => r.DisplayName, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Id, StringComparer.Ordinal), context.Args, "Choices refreshed."));
    }
}

public sealed record ChestListRow(uint Chest, string DisplayName, double X, double Y, double Z, bool Active, bool Locked, int Fills);
public sealed record ChestPickerRow(string Id, string DisplayName, uint Icon);

/// <summary>Bounded pages in ShaperArgs, no new NetChannel message ids.</summary>
public static class ChestWire
{
    public const int PageSize = 12;
    public static OperationOutcome Page<T>(IEnumerable<T> rows, ShaperArgs args, string text)
    {
        if (!args.TryGetLong("page", out var page) || page < 0 || page > int.MaxValue / PageSize)
            return OperationOutcome.Refused(RefusalCode.BadArguments, "Choose a valid page of chests.");
        var all = rows.ToArray();
        var data = new ShaperArgs().Set("page", page).Set("total", all.Length);
        var selected = all.Skip((int)page * PageSize).Take(PageSize).ToArray();
        data.Set("count", selected.Length);
        for (int i = 0; i < selected.Length; i++)
        {
            string json = JsonSerializer.Serialize(selected[i]);
            if (System.Text.Encoding.UTF8.GetByteCount(json) > ShaperProtocol.MaxText)
                return OperationOutcome.Refused(RefusalCode.Failed, "One chest choice has too much detail to show. Ask an admin to check it.");
            data.Set("row" + i, json);
        }
        return OperationOutcome.Done(text, data: data);
    }

    public static IReadOnlyList<T> ReadPage<T>(ShaperArgs args)
    {
        int count = args.GetInt("count");
        if (count is < 0 or > PageSize) throw new InvalidDataException("Invalid chest page.");
        var rows = new List<T>(count);
        for (int i = 0; i < count; i++)
            rows.Add(JsonSerializer.Deserialize<T>(args.GetString("row" + i)) ?? throw new InvalidDataException("Invalid chest row."));
        return rows;
    }
}
