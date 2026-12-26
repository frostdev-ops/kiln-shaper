using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Protocol;

namespace KilnShaper.Props;

public sealed record PropsToolSettings(PropTemplate? Template = null, double Distance = 6, double Height = 0,
    double Yaw = 0, double Pitch = 0, double Roll = 0, bool FreeRotation = false, PropSnap Snap = PropSnap.Surface,
    bool FreeHammer = false, bool AlwaysShowWalls = false, bool Refund = false, int Material = 0, float Scale = 1, bool KeepCopying = false, bool WholeLine = false, bool Straight = false)
{
    // prop-hands: Scale is the size the next placement asks for (Place more's eyedropper: the aimed object's own; 1: the usual
    // size). KeepCopying keeps a copied object in hand after each copy is placed (as Shift on the click does).
    // With Snap on Line: WholeLine puts a whole row of a new prop along the line at once; Straight takes a curve straight from each
    // of the player's points to the next.

    /// <summary>What is in the hand goes along the marked line (the free hammer builds as ever).</summary>
    internal bool OnTheLine => Snap == PropSnap.Line && !FreeHammer;
    /// <summary>A whole row of it goes down at once: a new prop only.</summary>
    internal bool WholeRow(PropHeld? held) => OnTheLine && WholeLine && held is null;

    /// <summary>The turn the player had before Place more took an object's; null: the turn above is the player's own. The object's
    /// turn goes with its kind, as its size does: another kind, or none, gets the player's own back.</summary>
    internal PropAngles? Own { get; init; }

    // 1.13.0: the sides last picked for an invisible wall (width, height) and floor (width, length), each kept for the session.
    internal PieceSides Wall { get; init; } = new(4, 3);
    internal PieceSides Floor { get; init; } = new(4, 4);
    /// <summary>1.14.0: the invisible wall or floor holds water back; kept for the session, as the sides are.</summary>
    internal bool HoldsWater { get; init; }

    /// <summary>One of the two pictures of Shaper's invisible pieces is in the hand.</summary>
    internal bool IsPiece => InvisiblePieces.IsTile(Template);
    internal bool IsFloor => Template?.Id == InvisiblePieces.FloorTile.Id;
    internal PieceSides Sides => IsFloor ? Floor : Wall;
    internal InvisiblePiece? Piece => IsPiece ? InvisiblePieces.Of(Sides.Width, Sides.Second, HoldsWater) : null;
    /// <summary>The quarter turn a piece gets before the player's own turn: its long side is the second one.</summary>
    internal int Quarter => IsPiece && Sides.Second > Sides.Width ? 1 : 0;
    /// <summary>The kind that is placed: for a picture the size picked, else the template itself.</summary>
    internal PropTemplate? Actual => Piece?.Template ?? Template;
    /// <summary>With other sides for the picture in the hand.</summary>
    internal PropsToolSettings Sized(PieceSides sides) => IsFloor ? this with { Floor = sides } : this with { Wall = sides };
}
public sealed record PropsClientSnapshot(PropTemplate[] Choices, string[] Categories, PropHammerMaterial[] Materials,
    PropWallOutline[] Walls, WorldPosition? Target, Vector3 Normal, int Next = -1, int Offset = 0, int Total = 0,
    int Selected = 0, double CellSize = .5, WorldPosition Origin = default, string Status = "",
    PropLook? Look = null, bool Asked = false)
{
    /// <summary>The props weren't asked for yet (the tab then loads them). An answer to something else, such as a typed
    /// command, doesn't count.</summary>
    public bool Fresh => !Asked;

    /// <summary>What an invisible piece would be aimed at: <see cref="Target"/> is its middle, which depends on its size.</summary>
    internal PieceAim? Aim { get; init; }

    /// <summary>What the tab says: <see cref="Status"/>, or the first hint before anything was said (the game's language).</summary>
    public string Shown => Status.Length == 0 ? ShaperLocale.Get("props.panel.start") : Status;
}

/// <summary>One client's intent and immutable snapshots. Runtime ticks/results run on the client thread; the tab reads
/// snapshots on render. Sends are always marshaled to the client thread (tests may inject an immediate dispatcher).</summary>
public sealed class PropsClientModel : IDisposable
{
    private readonly IShaperSession session;
    private readonly Action<Action> dispatch;
    private readonly object gate = new();
    private PropsToolSettings tool = new();
    private PropsClientSnapshot state = new([], ["All"], [], [], null, Vector3.UnitY);
    private bool disposed;
    private uint listRequest, wallRequest, selectionRequest, lookRequest, lookClientEntity;
    private WorldPosition lookPoint;
    private PropHeld? held;
    private PropsToolSettings? before;
    private long tabSeen, lastPropJournal;
    private uint markedRevision;
    private bool worldEdited;
    private readonly HashSet<uint> materialRequests = [];
    public PropsClientModel(IShaperSession session, Action<Action>? dispatch = null)
    {
        this.session = session;
        this.dispatch = dispatch ?? (action => Kiln.Client.Post(action));
        session.Result += OnResult;
        session.Refusal += OnRefusal;
        markedRevision = session.Selection.Revision;
        session.SelectionChanged += OnMarked;
    }
    public PropsToolSettings Tool
    {
        get { lock (gate) return tool; }
        set { bool chosen; lock (gate) { chosen = Chosen(tool, value); tool = Returned(tool, value); } if (chosen) ToolChosen?.Invoke(); }
    }

    /// <summary>prop-hands: changes the settings in one step from what they are now (the panel applies only what it changed
    /// this frame, so a key press on the client thread, such as a pick-up, isn't overwritten by a frame's stale copy).</summary>
    public void Edit(Func<PropsToolSettings, PropsToolSettings> change)
    {
        bool chosen;
        lock (gate) { var was = tool; var next = change(was); chosen = Chosen(was, next); tool = Returned(was, next); }
        if (chosen) ToolChosen?.Invoke();
    }

    /// <summary>The player took a Props tool in hand: a prop picked from the pictures, the free hammer switched on, or an
    /// object picked up, copied or eyedropped (Place more). The Props tool then has the mouse alone; the runtime puts every
    /// other tool away (the panel's brush or shape included). Raised outside the model's lock, on the caller's thread.</summary>
    public event Action? ToolChosen;

    private static bool Chosen(PropsToolSettings was, PropsToolSettings now) =>
        now.Template is { } t && t.Id != was.Template?.Id || now.FreeHammer && !was.FreeHammer;

    private static PropsToolSettings Returned(PropsToolSettings was, PropsToolSettings now) =>
        now.Template?.Id == was.Template?.Id ? now : PropTurn.GiveBack(now);

    /// <summary>prop-hands: <paramref name="now"/> with the fields that <paramref name="edited"/> changed from <paramref name="was"/>.</summary>
    public static PropsToolSettings Merge(PropsToolSettings now, PropsToolSettings was, PropsToolSettings edited) => now with
    {
        Template = edited.Template != was.Template ? edited.Template : now.Template,
        Distance = edited.Distance != was.Distance ? edited.Distance : now.Distance,
        Height = edited.Height != was.Height ? edited.Height : now.Height,
        Yaw = edited.Yaw != was.Yaw ? edited.Yaw : now.Yaw,
        Pitch = edited.Pitch != was.Pitch ? edited.Pitch : now.Pitch,
        Roll = edited.Roll != was.Roll ? edited.Roll : now.Roll,
        FreeRotation = edited.FreeRotation != was.FreeRotation ? edited.FreeRotation : now.FreeRotation,
        Snap = edited.Snap != was.Snap ? edited.Snap : now.Snap,
        FreeHammer = edited.FreeHammer != was.FreeHammer ? edited.FreeHammer : now.FreeHammer,
        AlwaysShowWalls = edited.AlwaysShowWalls != was.AlwaysShowWalls ? edited.AlwaysShowWalls : now.AlwaysShowWalls,
        Refund = edited.Refund != was.Refund ? edited.Refund : now.Refund,
        Material = edited.Material != was.Material ? edited.Material : now.Material,
        Scale = edited.Scale != was.Scale ? edited.Scale : now.Scale,
        Wall = edited.Wall != was.Wall ? edited.Wall : now.Wall,
        Floor = edited.Floor != was.Floor ? edited.Floor : now.Floor,
        HoldsWater = edited.HoldsWater != was.HoldsWater ? edited.HoldsWater : now.HoldsWater,
        KeepCopying = edited.KeepCopying != was.KeepCopying ? edited.KeepCopying : now.KeepCopying,
        WholeLine = edited.WholeLine != was.WholeLine ? edited.WholeLine : now.WholeLine,
        Straight = edited.Straight != was.Straight ? edited.Straight : now.Straight,
    };
    public PropsClientSnapshot Snapshot { get { lock (gate) return state; } }

    /// <summary>prop-hands: the key in use for a hands-on key (null: unbound); the client runtime sets it from Kiln's bindings.</summary>
    public Func<PropHandKey, string?> KeyName { get; set; } = key => PropsPlacementTool.DefaultKey(key);

    /// <summary>The size of a model by its template's name, once known (the runtime sets it from its preview lookup).</summary>
    internal Func<string, PropModelBox?> Bounds { get; set; } = _ => null;

    private sealed record Rows(SelectionWire? Marked, bool Straight, double Cell, WorldPosition Origin, PropLine? Line, RowThing? Thing, LineRow Row);
    private Rows? rows;

    /// <summary>The row the marked line takes of what is in the hand, or why there is none. Kept until the line, the thing or the grid
    /// changes: it is asked for each tick and frame.</summary>
    internal LineRow Row(PropsToolSettings tool, PropHeld? held)
    {
        var (marked, grid) = (session.Selection.Selection, Snapshot);
        var thing = ThingOf(tool, held, grid.CellSize);
        var kept = Volatile.Read(ref rows);
        bool line = kept is not null && ReferenceEquals(kept.Marked, marked) && kept.Straight == tool.Straight && kept.Cell == grid.CellSize &&
            kept.Origin == grid.Origin;
        if (line && kept!.Thing == thing) return kept.Row;
        var drawn = line ? kept!.Line : LineAlong.Of(marked, grid.CellSize, grid.Origin, tool.Straight);
        var row = LineAlong.Row(drawn, thing);
        Volatile.Write(ref rows, new(marked, tool.Straight, grid.CellSize, grid.Origin, drawn, thing, row));
        return row;
    }

    // Its box at the size it gets, from its own point; null: not known.
    private (Vector3 Low, Vector3 High)? BoxOf(PropsToolSettings tool, PropHeld? held)
    {
        if ((held?.Template ?? tool.Template) is not { } template || Bounds(template.Name) is not { } model) return null;
        float scale = held?.Size ?? tool.Scale;
        if (PropScales.IsNormal(scale))
        {
            if (model.TemplateScale is not { } stock) return null;
            scale = stock;
        }
        return (model.Min * scale, model.Max * scale);
    }

    private RowThing? ThingOf(PropsToolSettings tool, PropHeld? held, double cellSize)
    {
        bool front = session.LineInFront;
        if (tool.Piece is { } piece)
            return LineAlong.Piece(piece, tool.Yaw, tool.FreeRotation, PiecePlacing.Flat(PiecePlacing.Turn(tool, held)), tool.Quarter, cellSize) with { Front = front };
        if (BoxOf(tool, held) is not { } box) return null;
        var turn = PropGeometry.Rotation(tool.Yaw, tool.Pitch, tool.Roll, tool.FreeRotation);
        return LineAlong.Prop(box.Low, box.High, held is null ? turn : LineAlong.Held(held.Rotation, turn)) is { } thing ? thing with { Front = front } : null;
    }

    /// <summary>One place of a row: the tool turned as it stands there and where its own point goes, so that its ghost, its preview and
    /// its request need nothing else. Null: outside the world.</summary>
    internal (PropsToolSettings Tool, WorldPosition At)? StandAt(LineRow row, int at, PropsToolSettings tool, PropHeld? held)
    {
        try
        {
            var (spot, turn) = LineAlong.Stand(row.Places[at], row.Thing, Snapshot.CellSize, tool.Height);
            // what the request's own angles have to be: a piece's quarter is sent beside them, a held object keeps its turn under them
            var asked = PiecePlacing.Turned(turn, -PiecePlacing.Quarters(tool, held));
            if (held is not null) asked = Quaternion.Normalize(asked * Quaternion.Conjugate(held.Rotation));
            var (yaw, pitch, roll) = PropGeometry.Angles(asked);
            return (tool with { Yaw = yaw, Pitch = pitch, Roll = roll, FreeRotation = true }, spot);
        }
        catch (ArgumentException) { return null; }
    }

    /// <summary>The place of the row nearest <paramref name="aim"/>, as <see cref="StandAt"/>; null: there is no row.</summary>
    internal (PropsToolSettings Tool, WorldPosition At)? OnLine(PropsToolSettings tool, PropHeld? held, WorldPosition aim)
    {
        var row = Row(tool, held);
        return row.Problem == RowProblem.None ? StandAt(row, LineAlong.Nearest(row.Places, aim), tool, held) : null;
    }

    /// <summary>What <c>prop-place</c> is asked for a whole row: the server works the places out from its own copy of the marked line,
    /// with the player's own turn and lift. Null: there is no row (<see cref="Row"/> says why).</summary>
    internal PropsPlacementTool.RowAsk? RowAsk(PropsToolSettings tool)
    {
        var marked = session.Selection.Selection;
        if (Row(tool, null) is not { Problem: RowProblem.None } row || tool.Actual is not { } kind) return null;
        var args = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["template"] = kind.Id.ToString("D"), ["free"] = tool.FreeRotation ? "1" : "0", ["line"] = "1",
        };
        static string Text(double value) => value.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        args["yaw"] = Text(tool.Yaw); args["pitch"] = Text(tool.Pitch); args["roll"] = Text(tool.Roll); args["lift"] = Text(tool.Height);
        if (tool.Straight) args["straight"] = "1";
        if (row.Thing.Front) args["front"] = "1";
        if (tool.Quarter != 0) args["quarter"] = "1";
        if (!PropScales.IsNormal(tool.Scale)) args["scale"] = Text(tool.Scale);
        // the server has no model to measure
        if (!tool.IsPiece && BoxOf(tool, null) is var (low, high))
            args["box"] = string.Join(',', Text(low.X), Text(low.Y), Text(low.Z), Text(high.X), Text(high.Y), Text(high.Z));
        return new(args, marked, row);
    }

    /// <summary>A whole row the card asked the panel to preview. The placement tool takes it over once that preview shows, and keeps it
    /// as current as one set down in the world (<see cref="PropsPlacementTool.Tick"/>).</summary>
    internal (PropsPlacementTool.RowAsk Ask, PropsToolSettings Tool, uint Before, long At)? CardRow { get; set; }
    internal void AskedByCard(PropsPlacementTool.RowAsk ask, PropsToolSettings tool, uint before) =>
        CardRow = (ask, tool, before, Environment.TickCount64);

    /// <summary>A click that can make nothing: the tab and a toast say why.</summary>
    internal void Refuse(string words)
    {
        lock (gate) if (!disposed) Say(words);
        ShaperToasts.Refuse(words);
    }

    /// <summary>prop-hands: the object in the player's hands, or null.</summary>
    public PropHeld? Held { get { lock (gate) return held; } }

    /// <summary>Atomic snapshot of snapshot, tool settings and held prop for consistent preview and frame rendering.</summary>
    internal (PropsClientSnapshot Snapshot, PropsToolSettings Tool, PropHeld? Held) ReadPreviewState()
    {
        lock (gate) return (state, tool, held);
    }

    /// <summary>prop-hands: the Props tab drew this frame (the tab counts as the Props tool being out).</summary>
    public void SeenTab() { lock (gate) tabSeen = Math.Max(1, Environment.TickCount64); }

    /// <summary>prop-hands: the Props tab drew within the last half second.</summary>
    public bool TabShowing(long now) { lock (gate) return tabSeen != 0 && now - tabSeen < 500; }

    /// <summary>What the crosshair (in Plan View the pointer) is on: the point, and the player's own game's entity there (0: none).
    /// Null: on nothing in reach. Set each tick.</summary>
    internal (WorldPosition Point, uint Entity)? Aimed { get { lock (gate) return aimed; } set { lock (gate) aimed = value; } }
    private (WorldPosition Point, uint Entity)? aimed;

    /// <summary>prop-hands: forgets the aimed object (the crosshair left it).</summary>
    public void ClearLook() { lock (gate) if (state.Look is not null) state = state with { Look = null }; }

    /// <summary>The player changed the world since this was last asked (their own edits and undos), or the last walls request
    /// got no answer: either way they must be asked for again.</summary>
    internal bool TakeEdited() { lock (gate) { bool was = worldEdited; worldEdited = false; return was; } }

    /// <summary>prop-hands: the nearby-walls request, with the crosshair's hit on an object (<paramref name="look"/>)
    /// when the Props tool is out, so the answer names the aimed object. <paramref name="clientEntity"/>: the crosshair's entity,
    /// to drop the answer once the crosshair moves to another object. <paramref name="walls"/>: false asks only about the
    /// aimed object (PERF-5: the server then doesn't look at every object nearby); the walls known stay.</summary>
    public void SendWalls(WorldPosition? look = null, uint clientEntity = 0, bool walls = true) => dispatch(() =>
    {
        if (disposed) return;
        var args = new ShaperArgs();
        if (!walls) args.Set(NearbyWallsOperation.LookOnly, true);
        if (look is { } p) args.Set(PropLook.X, p.X).Set(PropLook.Y, p.Y).Set(PropLook.Z, p.Z);
        if (look is not null && clientEntity != 0) args.Set(PropLook.OnObject, true);
        uint id = session.Send("props-walls", args);
        lock (gate)
        {
            if (walls) wallRequest = id; // a slower answer with the walls still counts after a newer look
            lookRequest = look is null ? 0 : id;
            if (look is { } at) { lookClientEntity = clientEntity; lookPoint = at; }
            if (id == 0) worldEdited = true;
        }
    });

    /// <summary>prop-hands: picks the aimed object up (<paramref name="copy"/>: a copy; the original stays). It then follows the
    /// placement tool like a new prop. Returns why not in plain words, or null.</summary>
    public string? PickUp(bool copy)
    {
        lock (gate)
        {
            if (disposed) return null;
            if (held is not null) return Say(BusyWords);
            if (state.Look is not { } look) return Say(ShaperLocale.Get("props.hands.aim_object"));
            if ((copy ? look.Copy : look.Move) is { } why) return Say(why);
            if (look.Template is not { } template) return Say(copy ? ShaperLocale.Get("props.hands.cant_copy") : ShaperLocale.Get("props.hands.cant_pick_up"));
            before = tool;
            held = new(look.Entity, look.Name, template, look.Rotation, look.Size, copy, NewToken());
            tool = tool with { Template = template, Yaw = 0, Pitch = 0, Roll = 0, Scale = look.Size, Refund = false, FreeHammer = false, Own = null };
            if (InvisiblePieces.Find(template.Id) is { } piece)
            {
                // the tool carries its picture, its sides and whether it holds water: the card and the wheel can change them
                var (flat, sides, quarters) = PiecePlacing.Read(look.Rotation, piece);
                var tile = flat ? InvisiblePieces.FloorTile : InvisiblePieces.WallTile;
                held = held with { Tile = tile, Quarters = quarters };
                tool = (tool with { Template = tile, HoldsWater = piece.Water }).Sized(sides);
            }
            Say(copy ? ShaperLocale.Get("props.hands.copying", look.Name, ShaperLocale.Key("confirm"), ShaperLocale.Key("back")) : ShaperLocale.Get("props.hands.holding", look.Name, ShaperLocale.Key("confirm"), ShaperLocale.Key("back")));
        }
        ToolChosen?.Invoke();
        return null;
    }

    /// <summary>prop-hands: loads the aimed object's kind, size and turn into the placement tool (an eyedropper). Returns why not, or
    /// null.</summary>
    public string? PlaceMore()
    {
        lock (gate)
        {
            if (disposed) return null;
            if (held is not null) return Say(BusyWords);
            if (state.Look is not { } look) return Say(ShaperLocale.Get("props.hands.aim_object"));
            if (look.Place is { } why) return Say(why);
            if (look.Template is not { } template) return Say(ShaperLocale.Get("props.hands.cant_place_kind"));
            var own = tool.Own ?? new(tool.Yaw, tool.Pitch, tool.Roll, tool.FreeRotation);
            if (InvisiblePieces.Find(template.Id) is { } piece)
            {
                // its picture, its sides, and its turn without the quarter its sides stand for
                var (flat, sides, quarters) = PiecePlacing.Read(look.Rotation, piece);
                tool = (PropTurn.Like(tool, PiecePlacing.Turned(look.Rotation, -quarters)) with
                {
                    Template = flat ? InvisiblePieces.FloorTile : InvisiblePieces.WallTile, Scale = 1, Refund = false, FreeHammer = false, Own = own,
                    HoldsWater = piece.Water,
                }).Sized(sides);
            }
            else tool = PropTurn.Like(tool, look.Rotation) with { Template = template, Scale = look.Size, Refund = false, FreeHammer = false, Own = own };
            Say(PropScales.IsNormal(look.Size) ? ShaperLocale.Get("props.hands.placing_more", look.Name, ShaperLocale.Key("confirm"))
                : ShaperLocale.Get("props.hands.placing_more_size", look.Name, look.Size, ShaperLocale.Key("confirm")));
        }
        ToolChosen?.Invoke();
        return null;
    }

    /// <summary>One of the two pictures of the invisible pieces was clicked: the wall stands up, the floor lies flat, turned left or
    /// right as before. The player's own tilt is kept aside for the next prop, as Place more keeps it.</summary>
    public void ChoosePiece(PropTemplate tile)
    {
        lock (gate)
        {
            // the held piece's own picture changes nothing
            if (disposed || held is not null && tool.Template?.Id == tile.Id) return;
            var was = held is not null && before is { } b ? b : tool;
            var own = was.Own ?? new(was.Yaw, was.Pitch, was.Roll, was.FreeRotation);
            var (yaw, free) = was.IsPiece ? (was.Yaw, was.FreeRotation) : (own.Yaw, own.Free);
            tool = tool with
            {
                Template = tile, Yaw = yaw, Pitch = tile.Id == InvisiblePieces.FloorTile.Id ? 90 : 0, Roll = 0, FreeRotation = free || yaw % 15 != 0,
                Scale = 1, Refund = false, FreeHammer = false, Own = own,
            };
        }
        ToolChosen?.Invoke();
    }

    /// <summary>prop-hands: puts the held object back: it stays where it was (it never moved), the server forgets a staged
    /// put-down, and the tool goes back to what it was (<paramref name="restore"/>: false when the player chose another item).
    /// False when nothing was held.</summary>
    public bool PutBack(bool restore = true, string? words = null)
    {
        PropHeld was;
        lock (gate)
        {
            if (held is null) return false;
            was = held;
            held = null;
            if (restore && before is { } b) tool = Restored(tool, b);
            before = null;
            Say(words ?? ShaperLocale.Get("props.hands.put_back_named", was.Name));
        }
        if (was.Staged) Send("props-held", new ShaperArgs().Set("drop", was.Token));
        return true;
    }

    private static string NewToken() => Guid.NewGuid().ToString("N")[..16];

    /// <summary>What takes the prop up again as it is now, with its turn, lift and size. An object from the world never moved while it
    /// was held, so it is simply held again; the server has forgotten the put-down it knew, hence another token.</summary>
    internal Action Keep()
    {
        PropsToolSettings kept;
        PropsToolSettings? was;
        PropHeld? inHand;
        lock (gate) (kept, was, inHand) = (tool, before, held);
        return () =>
        {
            lock (gate)
            {
                if (disposed) return;
                (tool, before, held) = (kept, was, inHand is null ? null : inHand with { Token = NewToken(), Staged = false, KeepNext = false });
            }
            ToolChosen?.Invoke();
        };
    }

    /// <summary>prop-hands: the put-down of the held object at <paramref name="target"/> as a panel draft (preview first, Enter
    /// applies): <c>prop-move</c> (or <c>prop-duplicate</c> for a copy) with the object's server id, the exact spot and the
    /// tool's turn. <paramref name="keep"/>: Shift on the click, a copy stays in hand after it is placed. Null: nothing held.</summary>
    /// <param name="turned">The tool with the turn to ask with, where it isn't the tool's own (along a line).</param>
    public KilnShaper.Panel.PanelDraft? HeldDraft(WorldPosition target, bool keep, bool temporary, PropsToolSettings? turned = null)
    {
        lock (gate)
        {
            if (held is not { } h) return null;
            var args = new Dictionary<string, string>(StringComparer.Ordinal);
            void Number(string key, double value) => args[key] = value.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
            args["entity"] = h.Entity.ToString(System.Globalization.CultureInfo.InvariantCulture);
            Number("x", target.X); Number("y", target.Y); Number("z", target.Z);
            var angles = turned ?? tool;
            Number("yaw", angles.Yaw); Number("pitch", angles.Pitch); Number("roll", angles.Roll);
            args["free"] = angles.FreeRotation ? "1" : "0";
            args["held"] = h.Token;
            // another size, or one that holds water instead of one that doesn't: the server puts that one down in its place
            if (tool.Piece is { } piece && (piece.Id != h.Template.Id || tool.Quarter != h.Quarters))
            {
                args["piece"] = piece.Id.ToString("D");
                args["quarter"] = (tool.Quarter - h.Quarters).ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            held = h with { Staged = true, KeepNext = keep && h.Copy };
            return new(h.Copy ? "prop-duplicate" : "prop-move", Temporary: temporary, Parameters: args, Refund: h.Copy && tool.Refund);
        }
    }

    /// <summary>Shift on the click that makes the copy: it stays in hand after that.</summary>
    public void KeepCopy() { lock (gate) if (held is { Copy: true, KeepNext: false } h) held = h with { KeepNext = true }; }

    /// <summary>"Select aimed prop" with nothing under the crosshair: the tab says what to do.</summary>
    public void NothingAimed() { lock (gate) if (!disposed) Say(ShaperLocale.Get("props.refusals.aim_prop")); }

    /// <summary>What to do with the object in the hand before anything else.</summary>
    internal static string BusyWords => ShaperLocale.Get("props.hands.busy", ShaperLocale.Key("confirm"), ShaperLocale.Key("back"));
    private string Say(string text) { state = state with { Status = text }; return text; }
    private static PropsToolSettings Restored(PropsToolSettings now, PropsToolSettings was) => now with
    {
        Template = was.Template, Yaw = was.Yaw, Pitch = was.Pitch, Roll = was.Roll, FreeRotation = was.FreeRotation,
        Scale = was.Scale, Refund = was.Refund, FreeHammer = was.FreeHammer, Own = was.Own, Wall = was.Wall, Floor = was.Floor, HoldsWater = was.HoldsWater,
    };
    public void Target(WorldPosition? target, Vector3 normal) => Target(target, normal, null);
    internal void Target(WorldPosition? target, Vector3 normal, PieceAim? aim) { lock (gate) state = state with { Target = target, Normal = normal, Aim = aim }; }
    public void ClearWorld()
    {
        lock (gate)
        {
            tool = Returned(tool, tool with { Template = null, FreeHammer = false, Refund = false, Material = 0, Scale = 1 });
            state = new([], ["All"], [], [], null, Vector3.UnitY);
            listRequest = wallRequest = selectionRequest = lookRequest = 0; materialRequests.Clear();
            held = null; before = null; // a new world: the old one's object can't be put down any more
            lastPropJournal = 0; worldEdited = false;
        }
    }
    public void Load(string search = "", string category = "All", int offset = 0)
    {
        lock (gate) state = state with { Asked = true }; // the tab draws again before the request goes out: ask once
        dispatch(() =>
        {
            if (disposed) return;
            var args = new ShaperArgs().Set("search", search).Set("offset", offset);
            if (category != "All") args.Set("category", category);
            uint id = session.Send("props-list", args);
            lock (gate) { listRequest = id; state = state with { Status = id == 0 ? ShaperLocale.Get("props.panel.no_server") : ShaperLocale.Get("props.panel.loading") }; }
        });
    }
    public void LoadMaterials(int offset = 0) => dispatch(() =>
    {
        if (disposed) return;
        uint id = session.Send("props-materials", new ShaperArgs().Set("offset", offset));
        lock (gate) if (id != 0) materialRequests.Add(id);
    });
    public void Send(string op, ShaperArgs? args = null) => dispatch(() =>
    {
        if (disposed) return;
        uint id = session.Send(op, args);
        lock (gate)
        {
            if (op == "props-walls") wallRequest = id;
            if (op == "props-select") selectionRequest = id;
        }
    });
    private void OnResult(ShaperResult result)
    {
        string? drop = null;
        lock (gate)
        {
            if (disposed) return;
            if (!result.Ok)
            {
                if (IsWallRequest(result.Id)) worldEdited = true;
                if (result.Id != 0 && (result.Id == listRequest || result.Id == selectionRequest || materialRequests.Remove(result.Id)))
                    state = state with { Status = result.Text };
                return;
            }
            var data = result.Data;
            if (result.JournalId != 0) worldEdited = true;
            Answer(result, data, ref drop);
            CountChosen(result, data);
        }
        if (drop is not null) Send("props-held", new ShaperArgs().Set("drop", drop));
    }

    /// <summary>UXB-11: how many props are chosen follows what the server says after a prop edit; an undo or redo of one
    /// brings objects back as new ones, so nothing is chosen then.</summary>
    private void CountChosen(ShaperResult result, ShaperArgs data)
    {
        if (result.Op.StartsWith("prop-", StringComparison.Ordinal))
        {
            if (result.JournalId > lastPropJournal) lastPropJournal = result.JournalId;
            if (data.Has(PropSelection.CountKey)) state = state with { Selected = Math.Max(0, data.GetInt(PropSelection.CountKey)) };
        }
        else if (result.Op is "undo" or "redo" && result.JournalId != 0 && lastPropJournal != 0 &&
            (result.Op == "redo" || result.JournalId <= lastPropJournal)) state = state with { Selected = 0 };
    }

    // UXB-11: another marked area: the previews are about its props now, not the ones chosen before.
    private void OnMarked(ShaperSelectionState marked)
    {
        lock (gate)
        {
            if (disposed || marked.Revision == markedRevision) return;
            markedRevision = marked.Revision;
            state = state with { Selected = 0 };
        }
    }

    private void Answer(ShaperResult result, ShaperArgs data, ref string? drop)
    {
        if (result.Op == "props-list" && result.Id == listRequest)
        {
            var rows = data.Items.Where(p => p.Key.Length > 1 && p.Key[0] == 'p' && int.TryParse(p.Key.AsSpan(1), out _))
                .Select(p => PropChoiceWire.Decode(p.Value)).OfType<PropTemplate>().ToArray();
            string[] categories;
            try { categories = JsonSerializer.Deserialize<string[]>(data.GetString("categories")) ?? []; }
            catch (JsonException) { categories = []; }
            state = state with { Choices = rows, Categories = new[] { "All" }.Concat(categories.Where(s => s is { Length: > 0 and <= 64 })).Distinct().ToArray(),
                Offset = data.GetInt("offset"), Next = data.GetInt("next", -1), Total = data.GetInt("total"),
                CellSize = data.GetDouble("cellSize", .5), Origin = new(data.GetDouble("originX"), data.GetDouble("originY"), data.GetDouble("originZ")), Status = result.Text };
        }
        else if (result.Op == "props-materials" && materialRequests.Remove(result.Id))
        {
            var rows = new List<PropHammerMaterial>();
            foreach (var pair in data.Items.Where(p => p.Key.StartsWith('m')))
            {
                try
                {
                    var m = JsonSerializer.Deserialize<PropHammerMaterial>(pair.Value);
                    if (m is { Material: > 0 and <= 255, DisplayName.Length: > 0 and <= 256 }) rows.Add(m);
                }
                catch (JsonException) { }
            }
            state = state with { Materials = state.Materials.Concat(rows).DistinctBy(m => m.Material).ToArray() };
            int next = data.GetInt("next", -1);
            if (next >= 0 && next <= 255) LoadMaterials(next);
        }
        else if (result.Op == "props-walls" && IsWallRequest(result.Id))
        {
            if (!data.Has(NearbyWallsOperation.LookOnly))
                state = state with { Walls = data.Items.Where(p => p.Key.StartsWith('w')).Select(p => PropWallOutline.Decode(p.Value)).OfType<PropWallOutline>().ToArray() };
            if (result.Id == lookRequest)
                state = state with { Look = PropLook.Decode(data.Get(PropLook.Key)) is { } look ? look with { ClientEntity = lookClientEntity, ClientPoint = lookPoint } : null };
        }
        else if (result.Op is "prop-move" or "prop-duplicate" && data.GetString("kind") == "prop-held")
        {
            // prop-hands: the held object was put down (or a copy placed). A copy stays in hand when asked to.
            if (held is not { } h || data.GetString("held") != h.Token) { state = state with { Status = result.Text }; return; }
            bool keep = h.Copy && (tool.KeepCopying || h.KeepNext);
            if (keep) held = h with { Staged = false, KeepNext = false };
            else
            {
                held = null;
                if (before is { } b)
                {
                    // a size the player changed on the held piece stays the last one picked, and so does the switch for water
                    var (had, has, changed) = (InvisiblePieces.Find(h.Template.Id), tool.Piece, tool);
                    tool = Restored(tool, b);
                    if (had is not null && has is not null)
                    {
                        if ((has.Long, has.Short, changed.Quarter) != (had.Long, had.Short, h.Quarters))
                            tool = changed.IsFloor ? tool with { Floor = changed.Floor } : tool with { Wall = changed.Wall };
                        if (has.Water != had.Water) tool = tool with { HoldsWater = has.Water };
                    }
                }
                before = null;
            }
            state = state with { Status = keep ? result.Text + " " + ShaperLocale.Get("props.hands.still_copying", ShaperLocale.Key("back")) : result.Text };
        }
        else if (result.Op == "props-select" && result.Id == selectionRequest && selectionRequest != 0)
            state = state with { Selected = data.GetInt("count"), Status = result.Text };
        else if (result.Op.StartsWith("prop-", StringComparison.Ordinal)) state = state with { Status = result.Text };
        else if (KilnShaper.Panel.ShaperToolIds.ShapeTools.Contains(result.Op) || result.Op is "brush" or "paste" or "move" or "stack")
        {
            tool = Returned(tool, tool with { Template = null, FreeHammer = false });
            // prop-hands: another edit tool took over: the held object goes back (it never moved).
            if (held is { } h) { if (h.Staged) drop = h.Token; held = null; before = null; }
        }
    }
    private bool IsWallRequest(uint id) => id != 0 && (id == wallRequest || id == lookRequest);

    // Only what this tab asked for: another tool's refusal, or the walls asked for in the background, isn't about the props.
    private void OnRefusal(ShaperRefusal refusal)
    {
        lock (gate)
        {
            if (disposed) return;
            if (IsWallRequest(refusal.Id)) worldEdited = true;
            if (refusal.Op.StartsWith("prop-", StringComparison.Ordinal) || refusal.Op == "props-hammer" ||
                refusal.Id != 0 && (refusal.Id == listRequest || refusal.Id == selectionRequest || materialRequests.Remove(refusal.Id)))
                state = state with { Status = refusal.Text };
        }
    }
    public void Dispose()
    {
        lock (gate) { if (disposed) return; disposed = true; }
        session.Result -= OnResult; session.Refusal -= OnRefusal; session.SelectionChanged -= OnMarked;
    }
}

internal static class PropsClientModels
{
    private static readonly ConditionalWeakTable<IShaperSession, PropsClientModel> models = new();
    public static PropsClientModel For(IShaperSession session) => models.GetValue(session, s => new(s));
    public static void Remove(IShaperSession session) => models.Remove(session);
}
