using System.Numerics;
using Kiln;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Selections;

namespace KilnShaper.Client;

/// <summary>The server's cell grid as the client knows it (from the welcome): world metres to cells and back.</summary>
/// <param name="CellSize">Metres per cell (0.5 on today's game).</param>
/// <param name="Origin">Cell (0,0,0)'s low corner in world metres.</param>
public readonly record struct ShaperGrid(double CellSize, WorldPosition Origin)
{
    /// <summary>The default grid until the server says otherwise: 0.5 m cells from the world's origin.</summary>
    public static ShaperGrid Default => new(0.5, default);

    /// <summary>The cell holding a world point.</summary>
    public CellPos CellOf(WorldPosition p) => new(Index(p.X, Origin.X), Index(p.Y, Origin.Y), Index(p.Z, Origin.Z));

    /// <summary>A cell's low corner.</summary>
    public WorldPosition CornerOf(CellPos c) =>
        new(Origin.X + c.X * CellSize, Origin.Y + c.Y * CellSize, Origin.Z + c.Z * CellSize);

    /// <summary>A cell's centre.</summary>
    public WorldPosition CenterOf(CellPos c) =>
        new(Origin.X + (c.X + 0.5) * CellSize, Origin.Y + (c.Y + 0.5) * CellSize, Origin.Z + (c.Z + 0.5) * CellSize);

    /// <summary>A box's low and high world corners.</summary>
    public (WorldPosition Min, WorldPosition Max) Corners(CellBox b) => (CornerOf(b.Min), CornerOf(b.End));

    private int Index(double v, double origin) =>
        (int)Math.Clamp(Math.Floor((v - origin) / CellSize), int.MinValue + 1, int.MaxValue - 1);
}

/// <summary>Where Shaper mode points: the crosshair's hit, else a point in the air along the camera ray.</summary>
public static class ShaperAim
{
    /// <summary>The nearest air-point distance in metres.</summary>
    public const double MinAirMetres = 2;

    /// <summary>The farthest air-point distance in metres.</summary>
    public const double MaxAirMetres = 64;

    /// <summary>The point <paramref name="metres"/> along the camera ray (clamped to 2–64 m).</summary>
    public static WorldPosition AirPoint(WorldPosition camera, Vector3 forward, double metres)
    {
        double d = Math.Clamp(metres, MinAirMetres, MaxAirMetres);
        var f = forward.LengthSquared() > 1e-12f ? Vector3.Normalize(forward) : Vector3.UnitZ;
        return new WorldPosition(camera.X + f.X * d, camera.Y + f.Y * d, camera.Z + f.Z * d);
    }

    /// <summary>The cell a hit points at: the hit cell, or with <paramref name="faceSide"/> the cell in front of the hit
    /// face (where a new block would go).</summary>
    public static CellPos HitCell(ShaperGrid grid, WorldPosition hit, Vector3? normal, bool faceSide)
    {
        if (faceSide && normal is { } n && n.LengthSquared() > 1e-6f)
        {
            var u = Vector3.Normalize(n);
            double step = grid.CellSize * 0.5 + 0.02;
            return grid.CellOf(new WorldPosition(hit.X + u.X * step, hit.Y + u.Y * step, hit.Z + u.Z * step));
        }
        return grid.CellOf(hit);
    }

    /// <summary>The farthest a brush ray's start moves forward from the camera, in metres.</summary>
    public const double MaxCameraSkipMetres = 16;

    /// <summary>Where a brush's view ray starts: on the view axis about at the character (the third-person camera's distance
    /// from what it looks at), like the game's own crosshair trace, so nothing between the camera and the character catches
    /// it and the camera's distance never moves the landing.</summary>
    public static WorldPosition BrushRayOrigin(WorldPosition camera, Vector3 forward, double cameraDistance)
    {
        double d = double.IsFinite(cameraDistance) ? Math.Clamp(cameraDistance, 0, MaxCameraSkipMetres) : 0;
        var f = forward.LengthSquared() > 1e-12f ? Vector3.Normalize(forward) : Vector3.UnitZ;
        return new WorldPosition(camera.X + f.X * d, camera.Y + f.Y * d, camera.Z + f.Z * d);
    }

    /// <summary>For a crosshair hit on the ground: the cell it met and the cell in front of that face. The game moves its
    /// point 1 cm into the surface or back toward the camera; a step along the normal settles both.</summary>
    public static (CellPos Solid, CellPos Outside) GroundCells(ShaperGrid grid, WorldPosition hit, Vector3 normal)
    {
        var u = normal.LengthSquared() > 1e-6f ? Vector3.Normalize(normal) : Vector3.UnitY;
        double inward = grid.CellSize * 0.25;
        var solid = grid.CellOf(new WorldPosition(hit.X - u.X * inward, hit.Y - u.Y * inward, hit.Z - u.Z * inward));
        return (solid, HitCell(grid, hit, u, faceSide: true));
    }

    /// <summary>The air distance after <paramref name="notches"/> of the wheel (one metre each; two beyond 16 m).</summary>
    public static double Wheel(double metres, int notches)
    {
        double d = metres;
        for (int i = 0; i < Math.Abs(notches); i++) d += Math.Sign(notches) * (d >= 16 ? 2 : 1);
        return Math.Clamp(d, MinAirMetres, MaxAirMetres);
    }
}

/// <summary>Shaper mode's hint row: the clicks and keys that work right now, for what is in the hand (<see cref="HandState"/>),
/// the next thing to do first and in gold. The size, the material and the state are the strip's, the mode is the badge's, what
/// just happened is the toast's. A key belongs here only when pressing it now does something.</summary>
public static class ShaperHud
{
    // How early a key leaves a row that is too long (ShaperHint.Spare; the highest first). The clicks, making it, picking it up
    // and Esc always stay. The tools go first: the strip names their key as well.
    internal const int SpareTools = 9, SpareMaterial = 8, SpareDistance = 7, SpareMirror = 6, SpareCorners = 5, SpareStrength = 4, SpareTurn = 3,
        SpareLift = 2, SpareSize = 1;

    // What a row is made from. The row stays the same object while this does (it is asked for every tick).
    private readonly record struct Now(HandState Hand, bool Pos1, bool Pos2, SelectionShape? Marked, bool Connected, EscapeStep Esc, bool Picking,
        bool PickerHeld, bool CardOpen, AreaForm Area, string Language);
    private sealed record Kept(Now Of, IReadOnlyList<ShaperHint>? Own, ShaperHintRow Row);
    private static volatile Kept? kept;

    /// <summary>The row for this moment.</summary>
    /// <param name="hand">What the player holds.</param>
    /// <param name="selection">The marked area, or its first corner.</param>
    /// <param name="connected">The server has answered.</param>
    /// <param name="esc">What the next Esc does.</param>
    /// <param name="picking">The tool ring is open.</param>
    /// <param name="pickerHeld">Tab is held: letting go picks.</param>
    /// <param name="cardOpen">A card, the side panel or Kiln's menu has the pointer: the clicks are its own and it names its keys
    /// itself, so there is no row.</param>
    /// <param name="area">The shape the two clicks mark.</param>
    public static ShaperHintRow ModeRow(HandState hand, ShaperSelectionState selection, bool connected, EscapeStep esc, bool picking = false,
        bool pickerHeld = false, bool cardOpen = false, AreaForm area = AreaForm.Box)
    {
        var now = new Now(hand, selection.Pos1 is not null, selection.Pos2 is not null, selection.Selection?.Shape, connected, esc, picking,
            pickerHeld, cardOpen, area, HandWords.Language);
        var own = hand.Armed?.Hints; // a tool's own words can change with nothing else (the prop aimed at)
        if (kept is { } same && same.Of == now && SameHints(same.Own, own)) return same.Row;
        var row = Row(now, own);
        kept = new(now, own, row);
        return row;
    }

    private static bool SameHints(IReadOnlyList<ShaperHint>? a, IReadOnlyList<ShaperHint>? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null || a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++) if (a[i] != b[i]) return false;
        return true;
    }

    private static ShaperHintRow Row(in Now now, IReadOnlyList<ShaperHint>? own)
    {
        var row = new List<ShaperHint>();
        var hand = now.Hand;
        if (now.Picking) Picking(row, hand.Shortcuts, now.PickerHeld);
        else if (!now.Connected) return new(row, ShaperLocale.Get("hints.status.waiting"), ShaperHints.ModePriority);
        else if (!now.CardOpen)
        {
            if (hand.Phase != HandPhase.Running)
            {
                if (hand.Armed is null) Marking(row, now);
                else Holding(row, hand, own);
            }
            Leaving(row, hand, now);
        }
        return new(row, Priority: ShaperHints.ModePriority);
    }

    private static void Picking(List<ShaperHint> row, ShortcutMap keys, bool held)
    {
        if (held && keys.Named("tools") is { } tab) row.Add(ShaperHint.Press(tab, ShaperLocale.Get("hints.picker.release")) with { Main = true });
        row.Add(ShaperHint.Left(ShaperLocale.Get("hints.picker.pick")) with { Main = !held });
        if (keys.HasCardKeys) row.Add(ShaperHint.Press(keys.CardKeys, ShaperLocale.Get("hints.picker.cards")));
        if (keys.Named("back", "Esc") is { } close) row.Add(ShaperHint.Press(close, ShaperLocale.Get("hints.picker.close")));
    }

    // No tool armed: the clicks mark the area. With an area there, the tool for it (or choosing one) comes first.
    private static void Marking(List<ShaperHint> row, in Now now)
    {
        var hand = now.Hand;
        var keys = hand.Shortcuts;
        bool marked = now.Marked is not null, tool = hand.Kind == HandKind.AreaTool;
        if (hand.Phase == HandPhase.Ready) Enter(row, hand);
        var (left, right) = AreaGuide.Corners(now.Area);
        if (!marked)
        {
            // The corner still to come is the next thing to do.
            Button(row, keys, ShaperHint.Left(left) with { Main = !now.Pos1 });
            Button(row, keys, ShaperHint.Right(right) with { Main = now.Pos1 });
            Distance(row, hand);
            return;
        }
        if (!tool && hand.Phase != HandPhase.Ready && keys.Named("tools") is { } tab)
            row.Add(ShaperHint.Press(tab, ShaperLocale.Get("hints.choose_tool")) with { Main = true });
        // A tool with an area and no preview still misses something (a material): its settings say what.
        if (tool && hand.Phase is HandPhase.Following or HandPhase.Refused && keys.Named("settings") is { } settings)
            row.Add(ShaperHint.Press(settings, ShaperLocale.Get("hints.tool_settings")) with { Main = true });
        if (hand.WheelSide is { } side)
            Wheel(row, keys, side switch
            {
                ShaperFace.Up => ShaperLocale.Get("hints.taller"),
                ShaperFace.Down => ShaperLocale.Get("hints.deeper"),
                _ => ShaperLocale.Get("hints.longer"),
            }, main: !tool && hand.Phase != HandPhase.Ready); // one thing at a time: a cut that waits needs Enter
        else Distance(row, hand);
        if (hand.Can(HandKeys.Size)) Size(row, keys, ShaperLocale.Get("hints.all_sides"));
        Lift(row, hand);
        // Both corners can be set again. One picture for the pair, unless the player gave a button a key.
        if (keys["primary"].IsNone && keys["secondary"].IsNone)
            row.Add(new(ShaperHintInput.BothClicks, now.Area == AreaForm.Sphere ? ShaperLocale.Get("hints.centre_edge") : ShaperLocale.Get("hints.corners")) { Spare = SpareCorners });
        else
        {
            Button(row, keys, ShaperHint.Left(left) with { Spare = SpareCorners });
            Button(row, keys, ShaperHint.Right(right) with { Spare = SpareCorners });
        }
    }

    // A tool in the hand: what a click does with it where the crosshair is, then its keys.
    private static void Holding(List<ShaperHint> row, HandState hand, IReadOnlyList<ShaperHint>? own)
    {
        var keys = hand.Shortcuts;
        bool taking = false;
        if (own is { Count: > 0 })
        {
            // The tool's own words for its clicks (an Outline's points, the prop aimed at).
            if (hand.Phase == HandPhase.Ready && !own.Any(h => h.Input == ShaperHintInput.Key && h.Key == keys.Named("confirm"))) Enter(row, hand);
            foreach (var hint in own) Button(row, keys, row.Count == 0 ? hint with { Main = true } : hint);
        }
        else if (hand.Kind == HandKind.Brush)
        {
            // What a swap changes comes first; a hold before that only asks for it.
            taking = hand.Tool.WantsChange && Take(hand) is not null;
            if (taking) row.Add(Take(hand)!.Value with { Main = true });
            Button(row, keys, ShaperHint.Left(Hold(hand.Tool.Id)) with { Main = !taking });
            if (hand.Phase == HandPhase.Ready) Enter(row, hand); // a cut waiting while a brush is out
        }
        // With the free hammer the game's own hammer builds: a click previews nothing. The wheel still moves the spot.
        else if (hand.Kind != HandKind.Prop || hand.Tool.Id.Length > 0) Placing(row, hand);
        if (hand.Can(HandKeys.Turn) && hand.KeyFor(HandKeys.Turn) is { } turn) row.Add(ShaperHint.Press(turn, ShaperLocale.Get("hints.turn")) with { Spare = SpareTurn });
        if (hand.Can(HandKeys.FineTurn) && keys.Hint(ShaperHint.Wheel(ShaperLocale.Get("hints.fine_turn"), "Alt")) is { } fine)
            row.Add(fine with { Spare = SpareStrength }); // a prop has no strength: it gives way where that would
        if (hand.Can(HandKeys.Mirror) && hand.KeyFor(HandKeys.Mirror) is { } mirror) row.Add(ShaperHint.Press(mirror, ShaperLocale.Get("hints.mirror")) with { Spare = SpareMirror });
        // An Outline and a Curve name Shift + wheel themselves: it is their height and their thickness.
        if (hand.Can(HandKeys.Size) && own is null) Size(row, keys, ShaperLocale.Get("hints.size"));
        if (hand.Can(HandKeys.Strength) && own is null && keys.Hint(ShaperHint.Wheel(ShaperLocale.Get("hints.strength"), "Alt")) is { } strength)
            row.Add(strength with { Spare = SpareStrength });
        Lift(row, hand);
        Distance(row, hand);
        if (!taking && Take(hand) is { } take) row.Add(take with { Spare = SpareMaterial });
    }

    private static ShaperHint? Take(HandState hand) =>
        hand.Can(HandKeys.TakeMaterial) && hand.KeyFor(HandKeys.TakeMaterial) is { } take ? ShaperHint.Press(take, TerrainSampleText.HintLabel()) : null;

    // Something that is put down: the first click shows it, a click on what it shows makes it, a click elsewhere moves it.
    private static void Placing(List<ShaperHint> row, HandState hand)
    {
        var keys = hand.Shortcuts;
        if (hand.Preview.Id is null)
        {
            Button(row, keys, ShaperHint.Left(hand.Tool.Id == HandWords.Place ? ShaperLocale.Get("hints.place") : ShaperLocale.Get("hints.preview_here")) with { Main = true });
            return;
        }
        bool ready = hand.Phase == HandPhase.Ready;
        if (!hand.Preview.OfHand)
        {
            // Another change waits (Ctrl+X): a click puts this one's preview in its place.
            if (ready) Enter(row, hand);
            Button(row, keys, ShaperHint.Left(ShaperLocale.Get("hints.preview_here")) with { Main = !ready });
            return;
        }
        if (hand.Aim == HandAim.OnPreview)
        {
            // While it is still being built, a click on it does nothing yet.
            if (ready && hand.Make is { } make) Button(row, keys, ShaperHint.Left(make) with { Main = true, Or = keys.Named("confirm") });
        }
        else
        {
            Button(row, keys, ShaperHint.Left(ShaperLocale.Get("hints.move_preview")) with { Main = true });
            if (ready) Enter(row, hand, main: false);
        }
        if (hand.Can(HandKeys.PickUpAgain)) Button(row, keys, ShaperHint.Right(ShaperLocale.Get("hints.pick_up")));
    }

    // The tools and Esc, last.
    private static void Leaving(List<ShaperHint> row, HandState hand, in Now now)
    {
        var keys = hand.Shortcuts;
        if (!row.Any(h => h.Label == ShaperLocale.Get("hints.choose_tool")) && keys.Named("tools") is { } tools)
            row.Add(ShaperHint.Press(tools, ShaperLocale.Get("hints.tools")) with { Spare = SpareTools });
        string? next = now.Esc switch
        {
            EscapeStep.DropPreview => ShaperLocale.Get("hints.escape.drop_preview"),
            EscapeStep.ClearSelection => ShaperLocale.Get("hints.unmark"),
            _ => ShaperEscape.Short(now.Esc),
        };
        if (next is not null && keys.Named("back", "Esc") is { } back) row.Add(ShaperHint.Press(back, next));
    }

    private static void Enter(List<ShaperHint> row, HandState hand, bool main = true)
    {
        if (hand.Make is { } make && hand.Shortcuts.Named("confirm") is { } key) row.Add(ShaperHint.Press(key, make) with { Main = main });
    }

    // A mouse button, or the key the player gave it.
    private static void Button(List<ShaperHint> row, ShortcutMap keys, ShaperHint hint)
    {
        if (keys.Hint(hint) is { } mine) row.Add(mine);
    }

    // The wheel, alone or with a key held; the player's keys for up and down when they changed them.
    private static void Wheel(List<ShaperHint> row, ShortcutMap keys, string label, string held = "", bool main = false, int spare = 0)
    {
        if (keys.Hint(ShaperHint.Wheel(label) with { Main = main, Spare = spare }) is not { } wheel) return;
        if (held.Length == 0) row.Add(wheel);
        else row.Add(wheel with { Key = wheel.Input == ShaperHintInput.Key ? held + " + " + wheel.Key : held });
    }

    private static void Size(List<ShaperHint> row, ShortcutMap keys, string label)
    {
        if (keys.Hint(ShaperHint.Wheel(label, "Shift")) is { } size) row.Add(size with { Spare = SpareSize });
    }

    private static void Lift(List<ShaperHint> row, HandState hand)
    {
        if (hand.Can(HandKeys.Lift) && hand.KeyFor(HandKeys.Lift) is { } key) Wheel(row, hand.Shortcuts, ShaperLocale.Get("hints.lift"), key, spare: SpareLift);
    }

    private static void Distance(List<ShaperHint> row, HandState hand)
    {
        if (hand.Can(HandKeys.Distance)) Wheel(row, hand.Shortcuts, ShaperLocale.Get("hints.distance"), spare: SpareDistance);
    }

    // What holding the left button does with a brush.
    private static string Hold(string brush) => brush switch
    {
        "brush.add" => ShaperLocale.Get("hints.hold.raise"),
        "brush.dig" => ShaperLocale.Get("hints.hold.dig"),
        "brush.smooth" => ShaperLocale.Get("hints.hold.smooth"),
        "brush.flatten" => ShaperLocale.Get("hints.hold.level"),
        "brush.paint" => ShaperLocale.Get("hints.hold.paint"),
        "brush.replace" => ShaperLocale.Get("hints.hold.swap"),
        _ => ShaperLocale.Get("hints.shape"),
    };
}

/// <summary>The player's Kiln Shaper settings (<c>kiln-shaper-client.json</c>). The mode key is on Kiln's Keys page.</summary>
public sealed class ShaperClientSettings
{
    /// <summary>How far the aim point sits in the air when the crosshair hits nothing.</summary>
    [Comment("How far the aim point sits in the air when the crosshair hits nothing, in metres (the wheel changes it)."), Range(2, 64)]
    public double AirDistance { get; set; } = 8;

    /// <summary>Clicks pick the cell in front of the face you look at, instead of the cell you look at.</summary>
    [Comment("Clicks pick the cell in front of the face you look at (where a block would go), instead of the cell itself.")]
    public bool SnapToFace { get; set; }

    /// <summary>Shaper's own Text size in percent for the tool ring, the Shaper HUD and Shaper's cards: 80, 100, 120 or 140;
    /// 0 (the default) follows Kiln's Text size. Set on the Settings card (<see cref="ShaperTextScale"/>).</summary>
    [Comment("Text size for Kiln Shaper only (the tool ring, its labels and Shaper's cards): 80, 100, 120 or 140 percent. 0 follows Kiln's Text size."), Range(0, 140, 20)]
    public int TextSize { get; set; }

    /// <summary>Show the hint row (Shaper mode, wand, brush), and in Shaper mode the badge and the crosshair ring.</summary>
    [Comment("Show Shaper's hint row at the bottom of the screen, and in Shaper mode the badge at the top and the ring on the crosshair.")]
    public bool ShowHud { get; set; } = true;

    /// <summary>Show the strip's "Tab · Pick tools" and the first-use tip beside the ring (the Settings card's "Show control
    /// reminders").</summary>
    [Comment("Show the small control reminders: the tools key on the bottom line, and the first tip beside the tool ring.")]
    public bool ControlReminders { get; set; } = true;

    /// <summary>side-panel: show the side panel in Shaper mode (the common ground tools, always on screen). On by default, so
    /// new players see it (Panel.SidePanelSettings).</summary>
    [Comment("Show the side panel in Shaper mode: the common ground tools and your blueprints, always on screen.")]
    public bool SidePanel { get; set; } = true;

    /// <summary>side-panel: the side panel docks to the screen's left edge instead of its right.</summary>
    [Comment("Dock the side panel to the left edge of the screen instead of the right.")]
    public bool SidePanelLeft { get; set; }

    /// <summary>side-panel: the side panel is folded to a small tab at the screen's edge.</summary>
    [Comment("The side panel is folded to a small tab at the edge of the screen (click the tab to open it again).")]
    public bool SidePanelFolded { get; set; }

    /// <summary>Show a see-through preview of what a held Shaper Brush would do where it lands (s5-holo draws it).</summary>
    [Comment("Show a see-through preview of what your Shaper Brush would do where you aim it.")]
    public bool ShowBrushHologram { get; set; } = true;

    /// <summary>Show the block grid in the marked area (the Area card's "Show block grid").</summary>
    [Comment("Show a grid of blocks in the marked area, with its middle in gold. It stays while you build by hand nearby.")]
    public bool ShowBlockGrid { get; set; }

    /// <summary>Line up the next copy or blueprint with the one placed last (Copy &amp; paste and Blueprints cards' "Line up with
    /// the last piece").</summary>
    [Comment("Put the next copy or blueprint right beside or on top of the one you placed last.")]
    public bool LineUpPieces { get; set; }

    /// <summary>Show the outlines of the walls nearby all the time, not only with the Props tool (the Settings and Props cards'
    /// "Always show wall outlines").</summary>
    [Comment("Always show the outlines of the walls near you, not only while you use the Props tool.")]
    public bool AlwaysShowWallOutlines { get; set; }

    /// <summary>The Shaper Brush's settings, kept across sessions (s3-brush; written by the game, not meant for editing).</summary>
    [Comment("Your Shaper Brush's settings, as //brush last set them. Kiln Shaper keeps this up to date; type //brush to change it.")]
    public string Brush { get; set; } = "";

    /// <summary>The settings of Shaper Brush 2 and up, the same way (<see cref="Ops.BrushPreset.ParseNumbered"/>).</summary>
    [Comment("Your other Shaper Brushes' settings. Kiln Shaper keeps this up to date; hold one and type //brush to change it.")]
    public string Brushes { get; set; } = "";

    /// <summary>Projected faces drawn per frame when depth-tested world faces are unavailable.</summary>
    [Comment("Preview detail without see-through faces. Lower this if the game feels slower while a preview is showing."), Range(100, 10000)]
    public int FallbackFaceBudget { get; set; } = 2000;
}
