using System.Numerics;
using System.Text.Json;
using Kiln;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Protocol;
using KilnShaper.Server;

namespace KilnShaper.Props;

/// <summary>prop-hands: the three hands-on keys while the Props tool is out in Shaper mode (Kiln's Keys page rebinds them).</summary>
public enum PropHandKey
{
    /// <summary>Pick the aimed object up: it follows the placement tool, and putting it down moves it.</summary>
    PickUp,

    /// <summary>The same, but the original stays and putting it down places a copy.</summary>
    Copy,

    /// <summary>Load the aimed object's kind, size and turn into the placement tool (an eyedropper).</summary>
    PlaceMore,
}

/// <summary>prop-hands: the object the player aims at, as the server sees it (the <c>look</c> answer of <c>props-walls</c>).
/// Each refusal is plain words (null: allowed) with a word or two for the hint row.</summary>
/// <param name="Entity">The server's entity of the object.</param>
/// <param name="Name">What players call it.</param>
/// <param name="Template">Its kind for the placement tool; null when it can't be placed at all (an altar, a protected kind).</param>
/// <param name="Position">Where it stands, in world metres.</param>
/// <param name="Rotation">How it is turned.</param>
/// <param name="Size">The size copies and Place more use (1: the usual size).</param>
/// <param name="Icon">An item whose picture shows it (0: none).</param>
/// <param name="Move">Why it can't be picked up, or null.</param>
/// <param name="MoveBrief">The hint row's word for <paramref name="Move"/>.</param>
/// <param name="Copy">Why it can't be copied, or null.</param>
/// <param name="CopyBrief">The hint row's word for <paramref name="Copy"/>.</param>
/// <param name="Place">Why Place more can't use it, or null.</param>
/// <param name="Body">The box around the body of a large object, at its size and not turned, from its own point; null for one the
/// ring shows well enough.</param>
public sealed record PropLook(uint Entity, string Name, PropTemplate? Template, WorldPosition Position, Quaternion Rotation, float Size,
    uint Icon, string? Move = null, string? MoveBrief = null, string? Copy = null, string? CopyBrief = null, string? Place = null,
    (Vector3 Low, Vector3 High)? Body = null)
{
    /// <summary>The answer's key in <c>props-walls</c> data.</summary>
    public const string Key = "look";

    /// <summary>The request's keys: the crosshair's hit point.</summary>
    public const string X = "look.x", Y = "look.y", Z = "look.z";

    /// <summary>The request's key: that point is on an object (<see cref="PropAim.OnObject"/>).</summary>
    public const string OnObject = "look.object";

    /// <summary>It can be picked up.</summary>
    public bool CanMove => Move is null && Template is not null;

    /// <summary>It can be copied.</summary>
    public bool CanCopy => Copy is null && Template is not null;

    /// <summary>Place more can use it.</summary>
    public bool CanPlace => Place is null && Template is not null;

    /// <summary>The client's crosshair entity this answer is for (0: the crosshair hit no entity; never sent, the client's own
    /// bookkeeping).</summary>
    public uint ClientEntity { get; init; }

    /// <summary>The crosshair's hit point this answer is for (never sent; the client's own bookkeeping).</summary>
    public WorldPosition ClientPoint { get; init; }

    private sealed record Wire(uint E, string N, string? T, double[] P, float[] Q, float S, uint I, string? M, string? MB, string? C,
        string? CB, string? PL, float[]? B = null);

    /// <summary>One bounded value for the result.</summary>
    public string Encode() => JsonSerializer.Serialize(new Wire(Entity, Name, Template is null ? null : PropChoiceWire.Encode(Template),
        [Position.X, Position.Y, Position.Z], [Rotation.X, Rotation.Y, Rotation.Z, Rotation.W], Size, Icon, Move, MoveBrief, Copy,
        CopyBrief, Place, Body is { } b ? [b.Low.X, b.Low.Y, b.Low.Z, b.High.X, b.High.Y, b.High.Z] : null));

    /// <summary>The bounded value as one protocol value fits it (<see cref="ShaperProtocol.MaxText"/> UTF-8 bytes, and what
    /// <see cref="Decode"/> takes): long reasons and a long name are cut short first; null when even that doesn't fit.</summary>
    public string? EncodeFitting()
    {
        string text = Encode();
        if (Fits(text)) return text;
        static string? Cut(string? s, int most) => s is null || s.Length <= most ? s : s[..(most - 1)] + "…";
        text = (this with { Name = Cut(Name, 64)!, Move = Cut(Move, 160), Copy = Cut(Copy, 160), Place = Cut(Place, 160) }).Encode();
        return Fits(text) ? text : null;
        static bool Fits(string s) => s.Length <= 4096 && System.Text.Encoding.UTF8.GetByteCount(s) <= ShaperProtocol.MaxText;
    }

    /// <summary>The answer, or null when it is malformed.</summary>
    public static PropLook? Decode(string? text)
    {
        if (text is null || text.Length > 4096) return null;
        try
        {
            var w = JsonSerializer.Deserialize<Wire>(text);
            if (w is not { E: > 0, N.Length: > 0 and <= 256, P.Length: 3, Q.Length: 4 } || !float.IsFinite(w.S) || w.S <= 0 ||
                w.Q.Any(q => !float.IsFinite(q))) return null;
            var p = new WorldPosition(w.P[0], w.P[1], w.P[2]);
            PropGeometry.Validate(p);
            var q = new Quaternion(w.Q[0], w.Q[1], w.Q[2], w.Q[3]);
            if (q.LengthSquared() < .98f || q.LengthSquared() > 1.02f) return null;
            PropTemplate? template = null;
            if (w.T is not null && (template = PropChoiceWire.Decode(w.T)) is null) return null;
            static string? Words(string? s) => s is { Length: > 0 and <= 1024 } ? s : null;
            (Vector3, Vector3)? body = w.B is { Length: 6 } b && b.All(n => Math.Abs(n) <= 1024) ? (new(b[0], b[1], b[2]), new(b[3], b[4], b[5])) : null;
            return new(w.E, w.N, template, p, q, w.S, w.I, Words(w.M), Words(w.MB), Words(w.C), Words(w.CB), Words(w.PL), body);
        }
        catch (Exception e) when (e is JsonException or ArgumentException) { return null; }
    }
}

/// <summary>prop-hands: an object in the player's hands (client only). The real object stays where it is while held; only the
/// ghost follows the aim.</summary>
/// <param name="Entity">The server's entity of the object.</param>
/// <param name="Name">What players call it.</param>
/// <param name="Template">Its kind (the placement tool shows it as the chosen prop).</param>
/// <param name="Rotation">How the object is turned now; the tool's yaw, pitch and roll turn it further.</param>
/// <param name="Size">Its size (1: the usual size).</param>
/// <param name="Copy">Putting it down places a copy; the original stays.</param>
/// <param name="Token">Ties the staged preview and the server's answer to this pick-up.</param>
public sealed record PropHeld(uint Entity, string Name, PropTemplate Template, Quaternion Rotation, float Size, bool Copy, string Token)
{
    /// <summary>A put-down preview was staged for it (Esc must make the server forget it).</summary>
    public bool Staged { get; init; }

    /// <summary>Shift was held on the click that staged the copy: it stays in hand after it is placed.</summary>
    public bool KeepNext { get; init; }

    /// <summary>For one of Shaper's invisible pieces: the picture the tool carries for it, and the quarter turns it stands with on top
    /// of its turn (<see cref="PiecePlacing.Read"/>).</summary>
    internal PropTemplate? Tile { get; init; }
    internal int Quarters { get; init; }

    /// <summary>The kind the tool shows as chosen while this is held.</summary>
    internal PropTemplate Carried => Tile ?? Template;

    /// <summary>The ghost's turn: the tool's yaw, pitch and roll (snapped unless turning freely) on top of the object's own.</summary>
    public Quaternion Turned(PropsToolSettings tool) =>
        Quaternion.Normalize(PropGeometry.Rotation(tool.Yaw, tool.Pitch, tool.Roll, tool.FreeRotation) * Rotation);
}

/// <summary>prop-hands: the server's rules for picking up, copying and Place more, shared by the aimed-object answer (the hint
/// row and the Props tab) and the put-down itself, which checks again with the final spot. The object rule is the area edits'
/// (<see cref="AreaObjects.Classify"/>, <see cref="PropCatalogue.ResolveObject"/>); a pick-up adds what an in-place move
/// would make safe: until Kiln moves objects in place, putting one down removes it and places a fresh one, so anything with
/// items, chest settings, altar settings or a hold stays where it is.</summary>
internal static class PropHands
{
    /// <summary>How far from where the player stands an object may be picked up from, or put down (admins: no limit).</summary>
    public const double ReachMetres = 128;

    /// <summary>Why <paramref name="prop"/> can't be picked up (null: it can).</summary>
    public static string? MoveRefusal(OperationContext ctx, IPropWorld props, PlacedProp prop, out string? brief)
    {
        string language = ctx.Language;
        if (Kind(props, prop, HandVerb.PickUp, language, out brief) is { } kind) return kind;
        if (!ctx.Grant.Props) { brief = ShaperLocale.In(language, "props.hands.brief.not_allowed"); return ShaperLocale.In(language, "props.hands.cant_change_here"); }
        if (props.MoveInPlaceAvailable) return null; // In place: its items, settings and holds stay with it.
        if (Size(props, prop, false, language, out brief) is { } size) return size;
        brief = ShaperLocale.In(language, "props.hands.brief.has_settings");
        bool chestLike = prop.TemplateName.Contains("Storage", StringComparison.OrdinalIgnoreCase) ||
            prop.TemplateName.Contains("Chest", StringComparison.OrdinalIgnoreCase) && !prop.TemplateName.Contains("Chestplate", StringComparison.OrdinalIgnoreCase);
        if (chestLike && !props.LootChestsAvailable || !props.NetworkHoldsAvailable)
        {
            brief = ShaperLocale.In(language, "props.hands.brief.cant_check");
            return ShaperLocale.In(language, "props.hands.cant_check_settings");
        }
        var identity = props.IdentityState(prop.Entity);
        if ((identity & PropIdentityState.LootChest) != 0)
            return ShaperLocale.In(language, "props.hands.loot_chest");
        if ((identity & PropIdentityState.AltarClass) != 0)
            return ShaperLocale.In(language, "props.hands.altar");
        if ((identity & PropIdentityState.NetworkHold) != 0)
            return ShaperLocale.In(language, "props.hands.hidden");
        switch (props.ItemsInside(prop.Entity))
        {
            case null:
                brief = ShaperLocale.In(language, "props.hands.brief.cant_check");
                return ShaperLocale.In(language, "props.hands.cant_check_items");
            case > 0:
                brief = ShaperLocale.In(language, "props.hands.brief.has_items");
                return ShaperLocale.In(language, "props.hands.has_items", props.NameOf(prop));
        }
        // The area edits' rule has the last word: whatever it leaves, a pick-up leaves too.
        var pick = AreaObjects.Classify(ctx, props, AreaObjectUse.Move, [prop]);
        if (pick.Taken.Length == 1) { brief = null; return null; }
        brief = ShaperLocale.In(language, "props.hands.brief.protected");
        return ShaperLocale.In(language, "props.hands.cant_pick_up") + pick.Note;
    }

    /// <summary>Why <paramref name="prop"/> can't be copied (null: it can).</summary>
    public static string? CopyRefusal(OperationContext ctx, IPropWorld props, PlacedProp prop, out string? brief)
    {
        string language = ctx.Language;
        if (Kind(props, prop, HandVerb.Copy, language, out brief) is { } kind) return kind;
        if (!ctx.Grant.Props) { brief = ShaperLocale.In(language, "props.hands.brief.not_allowed"); return ShaperLocale.In(language, "props.hands.cant_place_here"); }
        if (Size(props, prop, true, language, out brief) is { } size) return size;
        var pick = AreaObjects.Classify(ctx, props, AreaObjectUse.Copy, [prop]);
        if (pick.Taken.Length == 1) { brief = null; return null; }
        brief = ShaperLocale.In(language, "props.hands.brief.protected");
        return ShaperLocale.In(language, "props.hands.cant_copy") + pick.Note;
    }

    /// <summary>Why Place more can't use <paramref name="prop"/>'s kind (null: it can).</summary>
    public static string? PlaceRefusal(OperationContext ctx, IPropWorld props, PlacedProp prop) =>
        Kind(props, prop, HandVerb.Place, ctx.Language, out _) ?? (ctx.Grant.Props ? null : ShaperLocale.In(ctx.Language, "props.hands.cant_place_here"));

    /// <summary>The size a copy or Place more uses: the object's own, else the usual size where Shaper can't place it.</summary>
    public static float PlaceSize(IPropWorld props, PlacedProp prop) =>
        PropScales.Uniform(prop.Scale) is { } size && (PropScales.IsNormal(size) || props.ScaleAvailable) ? (PropScales.IsNormal(size) ? 1 : size) : 1;

    /// <summary>What a copy leaves behind, in plain words (empty, or starting with a space).</summary>
    public static string CopyNote(IPropWorld props, PlacedProp prop, string? language)
    {
        string note = "";
        if ((props.IdentityState(prop.Entity) & PropIdentityState.LootChest) != 0) note += " " + ShaperLocale.In(language, "props.hands.copy_plain_chest");
        if (props.ItemsInside(prop.Entity) > 0) note += " " + ShaperLocale.In(language, "props.hands.copy_empty");
        return note;
    }

    /// <summary>Why <paramref name="point"/> is out of the player's reach (null: fine). No limit for admins, a caller with no
    /// player, or a player the server can't place (as the brush's reach).</summary>
    public static string? OutOfReach(OperationContext ctx, WorldPosition point, bool spot)
    {
        if (ctx.Grant.Admin || ctx.Caller.Player.IsNone || ctx.Services is not { } services ||
            !services.Players.TryGetPosition(ctx.Caller.Player, out var me)) return null;
        double dx = point.X - me.X, dy = point.Y - me.Y, dz = point.Z - me.Z;
        return dx * dx + dy * dy + dz * dz <= ReachMetres * ReachMetres ? null
            : spot ? ShaperLocale.In(ctx.Language, "props.hands.spot_too_far") : ShaperLocale.In(ctx.Language, "props.hands.object_too_far");
    }

    /// <summary>Whether <paramref name="hit"/> is a nearby point on the player's aim ray (the server's own view of their aim),
    /// as the Props tab's "Select aimed prop".</summary>
    public static bool OnAim(IPlayerLocator? players, EntityId player, WorldPosition hit)
    {
        if (players?.TryGetAim(player, out var eye, out var direction) != true) return false;
        var along = new Vector3((float)(hit.X - eye.X), (float)(hit.Y - eye.Y), (float)(hit.Z - eye.Z));
        return along.LengthSquared() <= 64 * 64 && direction.LengthSquared() >= 1e-6f &&
            (along.LengthSquared() < 1e-6f || Vector3.Dot(Vector3.Normalize(direction), Vector3.Normalize(along)) >= .95f);
    }

    /// <summary>The object at <paramref name="hit"/> (<see cref="PropAim.At"/>) that players can see (logic the world runs on is
    /// skipped), with the answers for the hint row; null when there is none.</summary>
    public static PropLook? Look(OperationContext ctx, IPropWorld props, WorldPosition hit, bool onObject = false)
    {
        if (PropAim.At(ctx.World, props, hit, onObject) is not { } prop) return null;
        var template = (prop.Flags & PropFlags.Altar) != 0 ? null : props.Catalogue.ResolveObject(prop.Template);
        string name = PropNames.Shown(prop.TemplateName, props.NameOf(prop), prop.Rotation, ctx.Language);
        if (name.Length > 256) name = name[..256];
        string? move = MoveRefusal(ctx, props, prop, out var moveBrief);
        string? copy = CopyRefusal(ctx, props, prop, out var copyBrief);
        return new(prop.Entity.Value, name, template, prop.Position, Quaternion.Normalize(prop.Rotation), PlaceSize(props, prop),
            template?.ItemId is { } item and not 0 ? item : prop.ItemId is not (0 or uint.MaxValue) ? prop.ItemId : 0,
            move, moveBrief, copy, copyBrief, PlaceRefusal(ctx, props, prop), Large(props, prop));
    }

    // The box round the body of an object that reaches far from its own point, where the ring would be.
    private static (Vector3, Vector3)? Large(IPropWorld props, PlacedProp prop)
    {
        float size = prop.Scale.X;
        return props.BodyOf(prop.Template) is { } body && body.Reach * Math.Abs(size) > PropAim.NearMetres ? (body.Low * size, body.High * size) : null;
    }

    /// <summary>What a hand does with an object, for the sentences that say it can't.</summary>
    private enum HandVerb { PickUp, Copy, Place }

    private static string? Kind(IPropWorld props, PlacedProp prop, HandVerb verb, string? language, out string? brief)
    {
        brief = null;
        if ((prop.Flags & PropFlags.Altar) != 0) return verb switch
        {
            HandVerb.PickUp => ShaperLocale.In(language, "props.hands.kind.altar_pick_up"),
            HandVerb.Copy => ShaperLocale.In(language, "props.hands.kind.altar_copy"),
            _ => ShaperLocale.In(language, "props.hands.kind.altar_place"),
        };
        bool living = props.Catalogue.IsLiving(prop);
        if (!living && props.Catalogue.ResolveObject(prop.Template) is not null) return null;
        brief = ShaperLocale.In(language, "props.hands.brief.protected");
        return !living && props.Catalogue.IsBlocked(prop.Template)
            ? verb switch
            {
                HandVerb.PickUp => ShaperLocale.In(language, "props.hands.kind.blocked_pick_up"),
                HandVerb.Copy => ShaperLocale.In(language, "props.hands.kind.blocked_copy"),
                _ => ShaperLocale.In(language, "props.hands.kind.blocked_place"),
            }
            : verb switch
            {
                HandVerb.PickUp => ShaperLocale.In(language, "props.hands.kind.unknown_pick_up"),
                HandVerb.Copy => ShaperLocale.In(language, "props.hands.kind.unknown_copy"),
                _ => ShaperLocale.In(language, "props.hands.kind.unknown_place"),
            };
    }

    private static string? Size(IPropWorld props, PlacedProp prop, bool copy, string? language, out string? brief)
    {
        brief = null;
        if (PropScales.Uniform(prop.Scale) is not { } size)
        {
            brief = ShaperLocale.In(language, "props.hands.brief.stretched");
            return copy ? ShaperLocale.In(language, "props.hands.stretched_copy") : ShaperLocale.In(language, "props.hands.stretched_put");
        }
        if (PropScales.IsNormal(size) || props.ScaleAvailable) return null;
        brief = ShaperLocale.In(language, "props.hands.brief.resized");
        return ShaperLocale.In(language, "props.hands.resized");
    }

    /// <summary>An object, not the logic the world runs on or something living.</summary>
    internal static bool Visible(IPropWorld props, PlacedProp p) =>
        !props.Catalogue.IsLiving(p) && ((p.Flags & (PropFlags.Altar | PropFlags.Placed)) != 0 ||
            props.Catalogue.ResolveObject(p.Template) is not null || props.Catalogue.IsBlocked(p.Template));
}

/// <summary>prop-hands: the player put a held object back (Esc, another item, the mode ended): the server forgets that
/// pick-up's staged put-down, so an Enter after it can't move the object. <c>drop</c> is the pick-up's token. A state change
/// like a selection edit: no world change, no budget.</summary>
public sealed class PutBackPropOperation : IShaperOperation
{
    public string Id => "props-held";
    public string DisplayName => "Put back";
    public ShaperTabs Tab => ShaperTabs.Props;
    public OperationTraits Traits => OperationTraits.Props | OperationTraits.Free;
    public string PermissionNode => ShaperNodes.Props;
    public string Usage => "props-held drop=<token>";
    public OperationFootprint Footprint(OperationContext context, out OperationOutcome? refusal)
    {
        refusal = context.Args.GetString("drop") is { Length: > 0 and <= 64 } ? null
            : OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(context.Language, "props.hands.empty"));
        return OperationFootprint.None;
    }
    public Task<OperationOutcome> RunAsync(OperationContext context) => Task.FromResult(OperationOutcome.Done(
        PropEditOperation.ForgetHeld(context.State, context.Args.GetString("drop")) ? ShaperLocale.In(context.Language, "props.hands.put_back_stays")
            : ShaperLocale.In(context.Language, "props.hands.put_back")));
}
