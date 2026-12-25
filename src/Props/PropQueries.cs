using System.Numerics;
using System.Text.Json;
using Kiln;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;

namespace KilnShaper.Props;

/// <summary>Bounded records carried inside M1's existing argument/result protocol. No extra NetChannel or message ids.</summary>
public static class PropChoiceWire
{
    public const int PageSize = 16;
    public static string Encode(PropTemplate prop) => JsonSerializer.Serialize(prop);
    public static PropTemplate? Decode(string text)
    {
        if (text.Length > 2048) return null;
        try
        {
            var p = JsonSerializer.Deserialize<PropTemplate>(text);
            return p is { Id: var id, Name.Length: > 0 and <= 256, DisplayName.Length: > 0 and <= 256, Category.Length: > 0 and <= 64 } && id != Guid.Empty ? p : null;
        }
        catch (JsonException) { return null; }
    }
}

/// <summary>An invisible wall as large as the game has it: <paramref name="Position"/> is the box's middle, not the object's own point.</summary>
public sealed record PropWallOutline(EntityId Entity, WorldPosition Position, Quaternion Rotation, Vector3 Size)
{
    /// <summary>The wall's own box; without <paramref name="body"/> (its data can't be read) a metre around its point, to show where it is.</summary>
    public static PropWallOutline Of(PlacedProp wall, PropBody? body)
    {
        var (low, high) = body?.Largest ?? (new(-.5f), new(.5f));
        float size = wall.Scale.X; // the game sizes a body by this alone, with its sign
        var middle = Vector3.Transform((low + high) / 2 * size, wall.Rotation);
        return new(wall.Entity, new(wall.Position.X + middle.X, wall.Position.Y + middle.Y, wall.Position.Z + middle.Z), wall.Rotation,
            (high - low) * Math.Abs(size));
    }

    private sealed record Wire(uint Entity, double[] P, float[] Q, float[] S);
    public string Encode() => JsonSerializer.Serialize(new Wire(Entity.Value, [Position.X, Position.Y, Position.Z],
        [Rotation.X, Rotation.Y, Rotation.Z, Rotation.W], [Size.X, Size.Y, Size.Z]));
    public static PropWallOutline? Decode(string text)
    {
        if (text.Length > 1024) return null;
        try
        {
            var w = JsonSerializer.Deserialize<Wire>(text);
            if (w is not { Entity: > 0, P.Length: 3, Q.Length: 4, S.Length: 3 } || w.P.Any(p => !double.IsFinite(p)) ||
                w.Q.Any(q => !float.IsFinite(q)) || w.S.Any(s => !float.IsFinite(s) || s <= 0 || s > 4096)) return null; // the widest wall, 100 times as large: 3200
            var q = new Quaternion(w.Q[0], w.Q[1], w.Q[2], w.Q[3]);
            if (q.LengthSquared() < .99f || q.LengthSquared() > 1.01f) return null;
            var p = new WorldPosition(w.P[0], w.P[1], w.P[2]);
            PropGeometry.Validate(p);
            return new(new(w.Entity), p, q, new(w.S[0], w.S[1], w.S[2]));
        }
        catch (Exception e) when (e is JsonException or ArgumentException) { return null; }
    }
}

/// <summary>The group's size limit for the object tools over a marked area. They work without one too, so the pipeline doesn't count it
/// for them; without a limit nobody needs the number.</summary>
internal static class AreaLimit
{
    /// <summary>Counts the area off the tick first (<see cref="IShaperWarmUp"/>).</summary>
    public static Task? WarmUp(OperationContext context, ISelection? area) =>
        area is null || context.Grant.MaxCells <= 0 ? null : context.Counted(area, context.PreviewOnly);

    /// <summary>The refusal for an area over the limit, or one that isn't counted; null when it fits.</summary>
    public static OperationOutcome? Over(OperationContext context, ISelection? area) =>
        area is null || context.Grant.MaxCells <= 0 ? null
        : context.NotCounted(area) ?? (area.CellCount > context.Grant.MaxCells
            ? OperationOutcome.Refused(RefusalCode.TooLarge, ShaperLocale.In(context.Language, "props.refusals.smaller_area")) : null);

    /// <summary>The cells an edit over the area touches, for the limit.</summary>
    public static long Cells(OperationContext context, ISelection? area) => area is null || context.Grant.MaxCells <= 0 ? 1 : area.CellCount;
}

public abstract class PropReadOperation(IPropWorld props) : IShaperOperation
{
    protected IPropWorld Props { get; } = props;
    public abstract string Id { get; }
    public virtual string DisplayName => "Props";
    public ShaperTabs Tab => ShaperTabs.Props;
    public OperationTraits Traits => OperationTraits.Props | OperationTraits.Read;
    public string PermissionNode => ShaperNodes.Props;
    public virtual string Usage => Id;
    public virtual OperationFootprint Footprint(OperationContext context, out OperationOutcome? refusal)
    {
        // The shared pipeline applies M1's read budget to every read-only Props request.
        refusal = null;
        return OperationFootprint.None;
    }
    public abstract Task<OperationOutcome> RunAsync(OperationContext context);
}
public sealed class ListPropsOperation(IPropWorld props) : PropReadOperation(props)
{
    public ListPropsOperation(ShaperServices services) : this(KilnPropWorld.For(services)) { }
    public override string Id => "props-list";
    public override Task<OperationOutcome> RunAsync(OperationContext context)
    {
        var choices = Props.Catalogue.Pictures(context.Args.GetString("search"), context.Args.Get("category"), context.Language);
        int offset = Math.Clamp(context.Args.GetInt("offset"), 0, choices.Count);
        var rows = choices.Skip(offset).Take(PropChoiceWire.PageSize).ToArray();
        var data = new ShaperArgs().Set("kind", Id).Set("offset", offset).Set("next", offset + rows.Length < choices.Count ? offset + rows.Length : -1)
            .Set("total", choices.Count).Set("categories", JsonSerializer.Serialize(Props.Catalogue.Categories))
            .Set("cellSize", context.World.CellSize).Set("originX", context.World.Origin.X).Set("originY", context.World.Origin.Y).Set("originZ", context.World.Origin.Z);
        for (int i = 0; i < rows.Length; i++) data.Set("p" + i, PropChoiceWire.Encode(rows[i]));
        return Task.FromResult(OperationOutcome.Done(ShaperLocale.In(context.Language, "props.list_ready"), data: data));
    }
}
public sealed class SelectPropsOperation(IPropWorld props) : PropReadOperation(props), IShaperWarmUp
{
    public SelectPropsOperation(ShaperServices services) : this(KilnPropWorld.For(services)) { }
    public override string Id => "props-select";
    public Task? WarmUp(OperationContext context) => AreaLimit.WarmUp(context, context.Args.GetBool("aim") ? null : context.Selection);
    public override Task<OperationOutcome> RunAsync(OperationContext context)
    {
        PlacedProp[] selected;
        if (context.Args.GetBool("aim"))
        {
            var hit = PropEditOperation.Position(context.Args, "x", "y", "z", true);
            if (context.Services?.Players.TryGetAim(context.Caller.Player, out var eye, out var direction) != true)
                return Task.FromResult(OperationOutcome.Refused(RefusalCode.Unavailable, ShaperLocale.In(context.Language, "props.refusals.no_aim")));
            var along = new Vector3((float)(hit.X - eye.X), (float)(hit.Y - eye.Y), (float)(hit.Z - eye.Z));
            if (along.LengthSquared() > 64 * 64 || direction.LengthSquared() < 1e-6f ||
                Vector3.Dot(Vector3.Normalize(direction), Vector3.Normalize(along)) < .95f)
                return Task.FromResult(OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(context.Language, "props.refusals.aim_nearby")));
            selected = PropAim.At(context.World, Props, hit, context.Args.GetBool(PropAim.OnObject)) is { } aimed &&
                (aimed.Flags & PropFlags.Altar) == 0 && Props.Catalogue.ResolveObject(aimed.Template) is not null ? [aimed] : [];
        }
        else if (context.Selection is { } selection)
        {
            if (AreaLimit.Over(context, selection) is { } over) return Task.FromResult(over);
            selected = Props.Query(selection.Bounds).Where(p => selection.Contains(context.World.CellOf(p.Position)) &&
                (p.Flags & PropFlags.Altar) == 0 && Props.Catalogue.ResolveObject(p.Template) is not null).ToArray();
        }
        else return Task.FromResult(OperationOutcome.Refused(RefusalCode.NoSelection, ShaperLocale.In(context.Language, "props.refusals.nothing_chosen")));
        if (!context.PreviewOnly) PropSelection.Set(context.State, selected);
        string says = selected.Length == 1 ? ShaperLocale.In(context.Language, "props.selected_one", 1) : ShaperLocale.In(context.Language, "props.selected_other", selected.Length);
        return Task.FromResult(OperationOutcome.Done(says, data: new ShaperArgs().Set("kind", Id).Set("count", selected.Length)));
    }
    internal static double DistanceSquared(WorldPosition a, WorldPosition b) => (a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y) + (a.Z - b.Z) * (a.Z - b.Z);
}

public sealed class NearbyWallsOperation : PropReadOperation
{
    private readonly IPlayerLocator players;
    public NearbyWallsOperation(ShaperServices services) : base(KilnPropWorld.For(services)) => players = services.Players;
    /// <summary>On a prop world and locator (tests).</summary>
    public NearbyWallsOperation(IPropWorld props, IPlayerLocator players) : base(props) => this.players = players;
    public override string Id => "props-walls";
    /// <summary>prop-hands: with <c>look.x</c>/<c>look.y</c>/<c>look.z</c> (the crosshair's hit) the answer also says what object
    /// the player aims at (<see cref="PropLook"/>, under <c>look</c>): the Props tool's hint row and tab. It rides on this
    /// request, so it costs no extra reads. PERF-5: with <see cref="LookOnly"/> only that is answered, and the objects around
    /// the player aren't looked at (in a large base there are thousands).</summary>
    public override string Usage => "props-walls [look.x look.y look.z look.object] [aimed]";

    /// <summary>The key that asks for the aimed object only; the answer carries it too when the walls weren't looked for.</summary>
    public const string LookOnly = "aimed";
    public override Task<OperationOutcome> RunAsync(OperationContext context)
    {
        if (!players.TryGetPosition(context.Caller.Player, out var pos)) return Task.FromResult(OperationOutcome.Refused(RefusalCode.Unavailable, ShaperLocale.In(context.Language, "props.refusals.no_position")));
        var data = new ShaperArgs().Set("kind", Id);
        PlacedProp[] walls = [];
        if (context.Args.GetBool(LookOnly)) data.Set(LookOnly, true);
        else
        {
            var a = context.World.CellOf(new(pos.X - 32, pos.Y - 32, pos.Z - 32));
            var b = context.World.CellOf(new(pos.X + 32, pos.Y + 32, pos.Z + 32));
            walls = Props.Query(new(a.X, a.Y, a.Z, b.X - a.X + 1, b.Y - a.Y + 1, b.Z - a.Z + 1))
                .Where(p => PropCatalogue.IsWall(p.TemplateName)).OrderBy(p => SelectPropsOperation.DistanceSquared(p.Position, pos)).Take(48).ToArray();
        }
        for (int i = 0; i < walls.Length; i++) data.Set("w" + i, PropWallOutline.Of(walls[i], Props.BodyOf(walls[i].Template)).Encode());
        if (context.Args.Has(PropLook.X) && context.Args.TryGetDouble(PropLook.X, out double lx) && context.Args.TryGetDouble(PropLook.Y, out double ly) &&
            context.Args.TryGetDouble(PropLook.Z, out double lz))
        {
            var hit = new WorldPosition(lx, ly, lz);
            try
            {
                PropGeometry.Validate(hit);
                if (PropHands.OnAim(players, context.Caller.Player, hit) && PropHands.Look(context, Props, hit, context.Args.GetBool(PropLook.OnObject))?.EncodeFitting() is { } look)
                    data.Set(PropLook.Key, look);
            }
            catch (ArgumentException) { }
        }
        return Task.FromResult(OperationOutcome.Done(ShaperLocale.In(context.Language, "props.walls_nearby"), data: data));
    }
}
