using System.Numerics;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Protocol;

namespace KilnShaper.Props;

/// <summary>M1 owns this beside Shaper mode. All queries go through the session; the client never calls Build.
/// When HammerActive, M1 must let the game's placement buttons through rather than consuming them as wand clicks.</summary>
public sealed class PropsClientRuntime : IShaperClientFeature
{
    private readonly IShaperSession session;
    private readonly Func<bool> modeActive;
    private readonly PropHammerCursor cursor = new(new KilnPropCursorHost());
    private readonly PropsPlacementTool placementTool;
    private readonly PropPreviewLookup preview = new();
    private readonly IDisposable drawing;
    private readonly PropHandKeys keys;
    private string? heldToken;
    private uint? heldHand;
    private volatile bool modeOn;
    private uint world;
    private long nextMaterial;
    private readonly WallAsk ask = new();
    private bool materialSent;
    private volatile bool disposed;
    private volatile bool showWalls;
    public PropsClientModel Model { get; }
    public bool HammerActive => cursor.Active;
    private bool Permitted => session.Connected && session.Grant.CanUse && session.Grant.Props && (session.Grant.Tabs & ShaperTabs.Props) != 0;
    public bool YieldsPointer => Permitted && HammerActive;
    public IShaperTool? ArmedTool => Permitted && (Model.Tool.Template is not null || Model.Tool.FreeHammer || Model.Held is not null) ? placementTool : null;
    public void Disarm()
    {
        placementTool.PickUp(); // its preview too: Enter must not make what is no longer in the hand
        // prop-hands: Esc while holding puts the object back (it never moved) and the tool goes back to what it was.
        if (Model.PutBack()) return;
        Model.Tool = Model.Tool with { Template = null, FreeHammer = false, Refund = false, Material = 0, Scale = 1 };
        cursor.Update(false, false, world, default, Vector3.UnitY);
        ClearMaterial();
    }
    public void Deselect()
    {
        Model.PutBack(restore: false);
        Disarm();
    }

    public PropsClientRuntime(ModContext context, IShaperSession session, Func<bool> modeActive)
    {
        _ = context; // ownership is explicit even though Kiln.Client/Events infer the calling mod
        tickGuard = TickGuard.For(context);
        this.session = session; this.modeActive = modeActive;
        Model = PropsClientModels.For(session);
        keys = new PropHandKeys(key => Kiln.Client.Post(() => tickGuard.Run("props keys", () => Pressed(key))));
        placementTool = new PropsPlacementTool(Model, session, Panel.ShaperPanelStaging.TryStage, keys.Name)
        {
            Host = static () => Panel.ShaperPanelStaging.Host, Bounds = preview.Read,
        };
        Model.KeyName = keys.Name;
        Model.Bounds = preview.Read;
        Model.ToolChosen += TakeTheMouse;
        Kiln.Client.Tick += OnTick;
        drawing = Events.On<RenderFrameEvent>(OnFrame, EventPriority.High); // before the ring and the strip are drawn, so they lie over it
    }

    /// <summary>A prop was picked, copied or picked up: the placement tool has the mouse alone. Every other tool goes away,
    /// the panel's brush or shape too, or the click router (the panel's tool first) would keep raising ground underneath while
    /// the prop's ghost shows and the hints talk about the prop.</summary>
    private void TakeTheMouse()
    {
        if (!disposed && ArmedTool is not null) session.PutOtherToolsAway(this);
    }

    // hotfix-101: a failure is logged once and never makes Kiln drop the handler.
    private void OnTick(in TickInfo _) => tickGuard.Run("props", TickProps);
    private readonly TickGuard tickGuard;

    private void TickProps()
    {
        if (disposed) return;
        uint currentWorld = Kiln.Client.ClientWorldSession;
        if (currentWorld != world)
        {
            ClearMaterial();
            preview.Clear();
            Model.ClearWorld(); world = currentWorld; nextMaterial = 0; ask.Reset();
        }
        bool permitted = Permitted;
        var tool = Model.Tool;
        bool playing = permitted && currentWorld != 0 && Ui.Screens.Current.Kind == ScreenKind.InGame && !Ui.MenuOpen;
        var local = Kiln.Client.LocalPlayer;
        bool alive = PlayerStates.Available && PlayerStates.Check(local, PlayerStateId.Dead) == false;
        bool mode = playing && alive && modeActive();
        // What's in the player's hand is read only while something here depends on it.
        bool hammer = mode && (tool.FreeHammer || tool.Material != 0) && HammerHeld(local);
        var camera = Render.Camera;
        WorldPosition? target = null;
        (WorldPosition Point, uint Entity)? aimed = null;
        Vector3 normal = Vector3.UnitY;
        PieceAim? aim = null;
        var carried = Model.Held;
        if (mode && PlanView.PlanViewClientFeature.TryPointed(session, out var pointed))
        {
            // Plan View: its pointer aims, not the character's crosshair.
            if (pointed is { } on)
            {
                normal = on.Normal;
                aim = new(on.Point, on.InAir ? null : on.Normal);
                target = tool.OnTheLine ? Model.OnLine(tool, carried, on.Point)?.At
                    : Pointed(tool, Model.Snapshot.Origin, Model.Snapshot.CellSize, on.Point, on.InAir, aim.Value.Normal, carried);
                if (!on.InAir) aimed = (on.Point, 0u); // a pick names no object: the server finds the nearest
            }
        }
        else if (mode && camera.Valid)
        {
            WorldPosition? hit = null;
            if (Crosshair.Available && Crosshair.TryGet(out var crosshair))
            {
                hit = crosshair.Position; normal = crosshair.Normal ?? Vector3.UnitY;
                // Any hit: some objects may not report an entity to the crosshair; the server finds the nearest object.
                aimed = crosshair.Position is { } on ? (on, crosshair.HasEntity ? crosshair.Entity.Value : 0u) : null;
            }
            if (tool.OnTheLine) (aim, target) = AlongLine(tool, carried, hit, camera.Position, camera.Forward);
            else try
            {
                var p = PropGeometry.AirTarget(camera.Position, camera.Forward, tool.Distance);
                // On a surface, with none in sight: it hangs at the wheel's distance, as every other tool does. (The free hammer
                // with "Along the line" picked builds on a surface.)
                var snap = tool.Snap == PropSnap.Line ? PropSnap.Surface : tool.Snap;
                if (snap == PropSnap.Surface && hit is null) snap = PropSnap.Free;
                aim = snap == PropSnap.Surface && hit is { } surface ? new(surface, normal) : new(p, null);
                p = PropGeometry.Snap(p, snap, Model.Snapshot.Origin, Model.Snapshot.CellSize, hit);
                target = tool.Piece is not null && !tool.FreeHammer
                    ? PiecePlacing.At(aim.Value, tool, carried, Model.Snapshot.Origin, Model.Snapshot.CellSize)
                    : new WorldPosition(p.X, p.Y + tool.Height, p.Z);
                PropGeometry.Validate(target.Value);
            }
            catch (ArgumentException) { target = null; }
        }
        Model.Target(target, normal, aim);
        Model.Aimed = aimed;
        placementTool.Tick();
        // A game screen or menu over the world doesn't put a held object back; leaving Shaper mode, dying or losing the
        // right to use props does.
        var lookAt = Hands(mode, permitted && alive && currentWorld != 0 && modeActive(), aimed, local);
        cursor.Update(mode && tool.FreeHammer && target is not null, hammer, currentWorld, target ?? default, normal);
        long now = Environment.TickCount64;
        // PERF-5: the walls are looked for and drawn while the Props tool or tab is in use, or always when the player asks for
        // that; with a brush in hand the server isn't asked at all.
        showWalls = permitted && alive && (mode && (ArmedTool is not null || Model.TabShowing(now)) || tool.AlwaysShowWalls);
        modeOn = mode;
        var (_, selected, heldNow) = Model.ReadPreviewState();
        // along a line the model's size is needed before there is a target
        preview.Update(session, mode && (target is not null || selected.OnTheLine) && !selected.FreeHammer
            ? selected.Piece?.Name ?? heldNow?.Template.Name ?? selected.Template?.Name : null, now);
        // prop-hands: the aimed object's name rides on this request (no extra reads).
        var due = ask.Due(now, showWalls, camera.Valid ? camera.Position : default, lookAt, Model.TakeEdited());
        if (due != WallAskKind.None) Model.SendWalls(lookAt?.Point, lookAt?.Entity ?? 0, walls: due == WallAskKind.Walls);
        if (mode && hammer && tool.Material != 0)
        {
            if (now >= nextMaterial)
            {
                session.Send("props-hammer", new ShaperArgs().Set("material", tool.Material));
                materialSent = true; nextMaterial = now + 1000;
            }
        }
        else ClearMaterial();
    }

    // "Along the line": the place nearest what the crosshair is on, or nearest the view with nothing under it. What is aimed at is
    // kept as that place's middle, so that a click and a later change find the same one.
    private (PieceAim?, WorldPosition?) AlongLine(PropsToolSettings tool, PropHeld? held, WorldPosition? hit, WorldPosition eye, Vector3 forward)
    {
        var row = Model.Row(tool, held);
        if (row.Problem != RowProblem.None) return (null, null);
        int at = hit is { } on ? LineAlong.Nearest(row.Places, on) : LineAlong.Nearest(row.Places, eye, forward);
        var place = row.Places[at];
        return (new PieceAim(new(place.X, place.Mid, place.Z), null), Model.StandAt(row, at, tool, held)?.At);
    }

    /// <summary>Where the tool puts a prop when Plan View's pointer is on <paramref name="point"/>; null when it can't.</summary>
    /// <param name="normal">Which way the surface there faces, for an invisible piece.</param>
    internal static WorldPosition? Pointed(PropsToolSettings tool, WorldPosition origin, double cellSize, WorldPosition point, bool inAir,
        Vector3? normal = null, PropHeld? held = null)
    {
        try
        {
            if (tool.Piece is not null && !tool.FreeHammer) return PiecePlacing.At(new(point, inAir ? null : normal), tool, held, origin, cellSize);
            // on a surface with none under the pointer: it hangs there, as at the crosshair
            var snap = tool.Snap == PropSnap.Line ? PropSnap.Surface : tool.Snap;
            var p = PropGeometry.Snap(point, inAir && snap == PropSnap.Surface ? PropSnap.Free : snap, origin, cellSize, inAir ? null : point);
            p = new WorldPosition(p.X, p.Y + tool.Height, p.Z);
            PropGeometry.Validate(p);
            return p;
        }
        catch (ArgumentException) { return null; }
    }

    /// <summary>prop-hands, each tick: the keys work while the Props tool is out in Shaper mode (armed, or the Props tab shown);
    /// a held object goes back when it can't be held any more (<paramref name="canHold"/>: Shaper mode on, alive, in a world,
    /// allowed props), another prop or the free hammer is chosen, or the item in hand changes; the aimed object is asked about
    /// while the tool is out and nothing is held. Returns the crosshair's hit to ask about.</summary>
    private (WorldPosition Point, uint Entity)? Hands(bool mode, bool canHold, (WorldPosition Point, uint Entity)? aimed, EntityId player)
    {
        long now = Environment.TickCount64;
        bool toolOut = mode && (ArmedTool is not null || Model.TabShowing(now));
        keys.Enable(toolOut);
        if (Model.Held is { } held)
        {
            uint? hand = HeldItemOf(player);
            if (held.Token != heldToken) { heldToken = held.Token; heldHand = hand; }
            var tool = Model.Tool;
            if (!canHold) Model.PutBack(words: ShaperLocale.Get("props.hands.put_back_mode_ended", held.Name));
            else if (tool.Template?.Id != held.Carried.Id || tool.FreeHammer)
                Model.PutBack(restore: false, words: ShaperLocale.Get("props.hands.put_back_chose_other", held.Name));
            else if (hand != heldHand) Model.PutBack(words: ShaperLocale.Get("props.hands.put_back_switched", held.Name));
        }
        else heldToken = null;
        if (!toolOut || Model.Held is not null || aimed is not { } on)
        {
            Model.ClearLook();
            ask.Forget();
            return null;
        }
        // An answer about another object (or, without a crosshair entity, a point a metre away) is dropped at once; the next
        // answer names what the crosshair is on now (also when it is back on the first one before that request went out).
        if (Model.Snapshot.Look is { } look && (look.ClientEntity != on.Entity ||
            on.Entity == 0 && SelectPropsOperation.DistanceSquared(look.ClientPoint, on.Point) > 1))
        {
            Model.ClearLook();
            ask.Forget();
        }
        return on;
    }

    /// <summary>prop-hands: a hands-on key (client thread). Refusals show as a toast and in the Props tab.</summary>
    private void Pressed(PropHandKey key)
    {
        if (disposed || !modeOn) return;
        string? refused = key switch
        {
            PropHandKey.PickUp => Model.PickUp(copy: false),
            PropHandKey.Copy => Model.PickUp(copy: true),
            _ => Model.PlaceMore(),
        };
        if (refused is not null) KilnShaper.Client.ShaperToasts.Refuse(refused);
    }

    private static uint? HeldItemOf(EntityId player) =>
        PlayerStates.Available && PlayerStates.EquipmentOf(player) is { } equipment ? equipment.Held.Id : null;

    private static bool HammerHeld(EntityId player)
    {
        if (!PlayerStates.Available || PlayerStates.EquipmentOf(player) is not { } equipment) return false;
        var item = new ItemId(equipment.Held.Id);
        var shown = Items.ShownAs(item);
        return new PlayerItem(shown.Value).Name.StartsWith("Tool_Quickbuilder_Hammer", StringComparison.Ordinal);
    }
    private void ClearMaterial()
    {
        if (!materialSent) return;
        if (session.Connected) session.Send("props-hammer", new ShaperArgs().Set("material", 0));
        materialSent = false; nextMaterial = 0;
    }
    private void OnFrame(RenderFrameEvent frame)
    {
        var world = KilnShaper.Preview.WorldCanvas.Of(frame);
        if (disposed || !world.Ready) return;
        var (snapshot, tool, held) = Model.ReadPreviewState();
        if (showWalls) foreach (var wall in snapshot.Walls) DrawOutline(world, wall.Position, wall.Rotation, wall.Size, Color.Cyan);
        if (modeOn && held is null && snapshot.Look is { } look) DrawLook(world, look, snapshot.Walls, Environment.TickCount64);
        if (!modeOn) return;
        // every place of the row, set down or not
        if (tool.WholeRow(held)) { DrawRow(world, snapshot, tool); return; }
        // Set down, it stands there: as this ghost until its preview shows, and at the crosshair only where a click would move it.
        var (down, now, place, ready) = placementTool.Drawn;
        if (down is not null && !ready) Ghost(place, now, down.Held);
        if (snapshot.Target is { } at && (down is null || !placementTool.AimedAt(down)))
        {
            if (!tool.OnTheLine) Ghost(at, tool, held);
            else if (snapshot.Aim is { } aim && Model.OnLine(tool, held, aim.Point) is { } on) Ghost(on.At, on.Tool, held);
        }

        void Ghost(WorldPosition at, PropsToolSettings tool, PropHeld? held)
        {
            if (tool.FreeHammer || (tool.Piece?.Template ?? held?.Template ?? tool.Template) is not { } template ||
                !double.IsFinite(tool.Yaw) || !double.IsFinite(tool.Pitch) || !double.IsFinite(tool.Roll)) return;
            var turn = PiecePlacing.Turn(tool, held);
            PropPreviewLookup.Draw(world, at, turn, new Vector3(held?.Size ?? tool.Scale), preview.Read(template.Name), KilnShaper.Preview.TargetLook.Gold);
        }
    }
    /// <summary>The most places of a row drawn at once, the nearest ones; all of them are placed.</summary>
    internal const int RowDrawn = 256;
    private sealed record Shown(LineRow Of, double Lift, long X, long Z, (WorldPosition At, Quaternion Turn)[] Places);
    private Shown? nearest;

    private void DrawRow(KilnShaper.Preview.WorldCanvas draw, PropsClientSnapshot grid, PropsToolSettings tool)
    {
        var row = Model.Row(tool, null);
        if (row.Problem != RowProblem.None || (tool.Actual ?? tool.Template) is not { } template) return;
        // worked out again only for another row, another height, or, with more places than are drawn, a player who went somewhere else
        bool some = row.Places.Length > RowDrawn;
        var eye = some ? Render.Camera.Position : default;
        long x = (long)Math.Floor(eye.X / 4), z = (long)Math.Floor(eye.Z / 4);
        if (nearest is not { } shown || !ReferenceEquals(shown.Of, row) || shown.Lift != tool.Height || shown.X != x || shown.Z != z)
        {
            var near = !some ? row.Places : row.Places.OrderBy(p => (p.X - eye.X) * (p.X - eye.X) + (p.Z - eye.Z) * (p.Z - eye.Z)).Take(RowDrawn);
            var places = new List<(WorldPosition, Quaternion)>();
            foreach (var place in near)
            {
                try { places.Add(LineAlong.Stand(place, row.Thing, grid.CellSize, tool.Height)); }
                catch (ArgumentException) { } // past the edge of the world
            }
            nearest = shown = new(row, tool.Height, x, z, [.. places]);
        }
        var model = preview.Read(template.Name);
        foreach (var (at, turn) in shown.Places)
            PropPreviewLookup.Draw(draw, at, turn, new Vector3(tool.Scale), model, KilnShaper.Preview.TargetLook.Gold);
    }

    /// <summary>ui-target: the object under the crosshair that the hands-on keys would act on, highlighted: its outline when
    /// it is a building piece Shaper knows, the box round its body when it is large, else a ring at its foot; gold when it can
    /// be picked up, copied or placed again, warm when it can't (the hint row says why).</summary>
    internal static void DrawLook(KilnShaper.Preview.WorldCanvas draw, PropLook look, PropWallOutline[] walls, long now)
    {
        if (!double.IsFinite(look.Position.X) || !double.IsFinite(look.Position.Y) || !double.IsFinite(look.Position.Z)) return;
        var colour = LookColour(look);
        colour = KilnShaper.Preview.TargetLook.Fade(colour, .75f + .25f * ShaperUiMotion.Breathe(now, KilnShaper.Preview.TargetLook.PropBreathMs));
        foreach (var wall in walls)
        {
            if (wall.Entity.Value != look.Entity) continue;
            DrawOutline(draw, wall.Position, wall.Rotation, wall.Size, colour, KilnShaper.Preview.TargetLook.PropLine);
            return;
        }
        if (look.Body is { } body)
        {
            var middle = Vector3.Transform((body.Low + body.High) / 2, look.Rotation);
            DrawOutline(draw, new(look.Position.X + middle.X, look.Position.Y + middle.Y, look.Position.Z + middle.Z), look.Rotation,
                body.High - body.Low, colour, KilnShaper.Preview.TargetLook.PropLine);
            return;
        }
        double radius = .75 * (float.IsFinite(look.Size) && look.Size > 0 ? Math.Clamp(look.Size, .25f, 8f) : 1);
        draw.Circle(look.Position, radius, colour, KilnShaper.Preview.TargetLook.PropLine, 40);
        draw.Marker(look.Position, colour, 6, MarkerShape.Diamond);
    }

    /// <summary>Gold when the hands-on keys can do something with <paramref name="look"/>, warm when not.</summary>
    internal static Color LookColour(PropLook look) =>
        look.CanMove || look.CanCopy || look.CanPlace ? KilnShaper.Preview.TargetLook.Gold : KilnShaper.Preview.TargetLook.Warm;

    public static void DrawOutline(KilnShaper.Preview.WorldCanvas draw, WorldPosition center, Quaternion rotation, Vector3 size, Color color) =>
        DrawOutline(draw, center, rotation, size, color, 2);

    internal static void DrawOutline(KilnShaper.Preview.WorldCanvas draw, WorldPosition center, Quaternion rotation, Vector3 size, Color color, float thickness)
    {
        Span<WorldPosition> points = stackalloc WorldPosition[8];
        for (int i = 0; i < 8; i++)
        {
            var p = Vector3.Transform(new Vector3((i & 1) == 0 ? -.5f : .5f, (i & 2) == 0 ? -.5f : .5f, (i & 4) == 0 ? -.5f : .5f) * size, rotation);
            points[i] = new(center.X + p.X, center.Y + p.Y, center.Z + p.Z);
        }
        for (int i = 0; i < 8; i++) for (int bit = 1; bit <= 4; bit <<= 1) if ((i & bit) == 0) draw.Line(points[i], points[i | bit], color, thickness);
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Kiln.Client.Tick -= OnTick; Model.ToolChosen -= TakeTheMouse; drawing.Dispose(); cursor.Dispose(); keys.Dispose(); ClearMaterial();
        preview.Clear(); Model.Dispose(); PropsClientModels.Remove(session);
    }
}

/// <summary>prop-hands: the three hands-on keys as Kiln key bindings (Kiln's Keys page rebinds them; keybinds.json keeps the
/// choice). They are switched on only while the Props tool is out in Shaper mode, so the rest of the time the game keeps F
/// (take all), C (sneak) and E (use); while on, Kiln keeps the press from the game. None of the three is one of Shaper mode's
/// own keys (Tab, Enter, Esc, Delete, Q, R, M, T and the Ctrl chords; plain C is not Ctrl+C).</summary>
internal sealed class PropHandKeys : IDisposable
{
    public const string PickUpId = "kiln-shaper.props.pickup", CopyId = "kiln-shaper.props.copy", PlaceMoreId = "kiln-shaper.props.placemore";
    private readonly KeyBinding?[] bindings;
    private bool enabled = true;

    public PropHandKeys(Action<PropHandKey> pressed)
    {
        KeyBinding? Register(string id, PropHandKey key, string words)
        {
            try { return KeyBindings.Register(id, PropsPlacementTool.DefaultKey(key), () => pressed(key), words, "Kiln Shaper"); }
            catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException or ArgumentException) { return null; }
        }
        bindings =
        [
            Register(PickUpId, PropHandKey.PickUp, ShaperLocale.Get("props.keys.pick_up")),
            Register(CopyId, PropHandKey.Copy, ShaperLocale.Get("props.keys.copy")),
            Register(PlaceMoreId, PropHandKey.PlaceMore, ShaperLocale.Get("props.keys.place_more")),
        ];
        Enable(false);
    }

    /// <summary>Switches the keys on or off (client tick).</summary>
    public void Enable(bool on)
    {
        if (on == enabled) return;
        enabled = on;
        foreach (var b in bindings) if (b is not null) b.Enabled = on;
    }

    /// <summary>The key in use for <paramref name="key"/> ("F"), or null when the player unbound it.</summary>
    public string? Name(PropHandKey key)
    {
        if (bindings[(int)key] is not { } b) return PropsPlacementTool.DefaultKey(key);
        var chord = b.Key;
        if (chord.IsNone) return null;
        // Asked every tick: a chord's name is a new text each time it is made.
        if (names[(int)key] is not { } kept || kept.Of != chord) names[(int)key] = kept = new(chord, chord.ToString());
        return kept.Name;
    }
    private sealed record Named(KeyChord Of, string Name);
    private readonly Named?[] names = new Named?[3];

    public void Dispose()
    {
        foreach (var b in bindings) b?.Dispose();
    }
}
