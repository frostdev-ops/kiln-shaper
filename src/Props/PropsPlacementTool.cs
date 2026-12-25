using System.Globalization;
using System.Numerics;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Operations;
using KilnShaper.Panel;
using KilnShaper.Protocol;

namespace KilnShaper.Props;

/// <summary>In-world prop tool, with the gesture of every other tool that is put down: a click sets it down as a preview, a click on
/// that preview (or Enter) makes it, a click elsewhere moves it there, a right click picks it up again. The preview itself is the
/// panel's. prop-hands: a held object (picked up or copied) is put down the same way, with the tool's grid, snap, lift and turn.
/// <paramref name="keyName"/>: the key in use for a hands-on key (null: unbound), for the hint row.</summary>
public sealed class PropsPlacementTool(PropsClientModel model, IShaperSession session, Func<PanelDraft, bool> stage,
    Func<PropHandKey, string?>? keyName = null) : IShaperTool, IShaperTurnTool
{
    /// <summary>A preview is asked for again at most this often while the wheel, R or the tab's settings change the prop.</summary>
    internal const long RebuildGapMs = 350;

    /// <summary>What a notch of Alt + wheel turns it by, and with Shift too.</summary>
    private const int NotchDegrees = 5, FineDegrees = 1;

    /// <summary>What was set down and with what. Never changed in place: the render thread draws it while it is being built.</summary>
    /// <param name="Preview">The panel's preview of it.</param>
    /// <param name="Cell">The cell the crosshair was on.</param>
    /// <param name="Point">Where it stands, without the tool's lift and before the grid. For an invisible piece the spot aimed at,
    /// which its size and turn put its middle from.</param>
    /// <param name="Tool">The tool's settings it was asked for with.</param>
    /// <param name="Asked">Where that preview stands: <paramref name="Point"/> on the grid, lifted.</param>
    /// <param name="Held">The object from the world it is, or null: a new prop.</param>
    internal sealed record SetDown(uint Preview, CellPos Cell, WorldPosition Point, PropsToolSettings Tool, WorldPosition Asked, PropHeld? Held)
    {
        /// <summary>For an invisible piece: which way the surface at <see cref="Point"/> faces; null: in the air.</summary>
        public Vector3? Normal { get; init; }
    }

    private readonly Func<PropHandKey, string?> keyName = keyName ?? DefaultKey;
    private volatile SetDown? down;
    private long? rebuiltAt;
    private sealed record Line(PropsToolSettings Tool, PropHeld? Held, bool Floats, double CellSize, ShortcutMap Keys, string Language, HandTool Is);
    private Line? line;

    /// <summary>The panel whose preview this is; null: none (nothing is ever set down then).</summary>
    internal Func<IPreviewHost?> Host { get; init; } = () => null;
    /// <summary>The size of a prop's model by its template's name, once known.</summary>
    internal Func<string, PropModelBox?> Bounds { get; init; } = _ => null;
    internal Func<long> Clock { get; init; } = () => Environment.TickCount64;

    /// <summary>The keys Shaper registers (Kiln's Keys page may change them).</summary>
    public static string DefaultKey(PropHandKey key) => key switch { PropHandKey.PickUp => "F", PropHandKey.Copy => "C", _ => "E" };

    public string Name => NameOf(model.Tool, model.Held);
    private static string NameOf(PropsToolSettings tool, PropHeld? held)
    {
        // an invisible piece is named with the size it has in the hand, held or new
        string? sized = PropNames.InHand(tool, held);
        if (held is not null)
            return held.Copy ? ShaperLocale.Get("props.tool.copying", sized ?? held.Name) : ShaperLocale.Get("props.tool.moving", sized ?? held.Name);
        return tool.FreeHammer ? ShaperLocale.Get("props.tool.free_hammer")
            : sized ?? (tool.Template is { } chosen ? PropNames.Of(chosen) : ShaperLocale.Get("props.tool.name"));
    }
    public string ClickHint => ClickOf(model.Tool, model.Held);
    private static string ClickOf(PropsToolSettings tool, PropHeld? held) => held is not null ? ShaperLocale.Get("props.tool.click_held", ShaperLocale.Key("confirm"), ShaperLocale.Key("back"))
        : tool.FreeHammer ? ShaperLocale.Get("props.tool.click_hammer", ShaperLocale.Key("height"), ShaperLocale.Key("direction_pair"), ShaperLocale.Key("direction_pair")) : ShaperLocale.Get("props.tool.click");
    public double RepeatPerSecond => 0;

    /// <inheritdoc/>
    public HandTool? InHand
    {
        get
        {
            var (snapshot, tool, held) = model.ReadPreviewState();
            bool floats = Floats(tool);
            var keys = ShaperShortcuts.Display;
            string language = HandWords.Language;
            if (Volatile.Read(ref line) is { } kept && ReferenceEquals(kept.Tool, tool) && ReferenceEquals(kept.Held, held) && kept.Floats == floats &&
                kept.CellSize == snapshot.CellSize && ReferenceEquals(kept.Keys, keys) && kept.Language == language) return kept.Is;
            var made = new HandTool(held is null ? HandKind.Prop : HandKind.HeldObject, held is not null ? "prop-move" : tool.Template is null ? "" : "prop-place", NameOf(tool, held))
            {
                Click = ClickOf(tool, held),
                Keys = HandKeys.Lift | (floats ? HandKeys.Distance : 0) | (tool.FreeHammer ? 0 : HandKeys.Turn | HandKeys.FineTurn),
                Yaw = tool.FreeHammer ? 0 : tool.FreeRotation ? tool.Yaw : PropGeometry.SnapDegrees(tool.Yaw),
                Lift = snapshot.CellSize > 0 ? (int)Math.Round(tool.Height / snapshot.CellSize) : 0,
                Distance = floats ? tool.Distance : null,
            };
            Volatile.Write(ref line, new(tool, held, floats, snapshot.CellSize, keys, language, made));
            return made;
        }
    }

    // It hangs at its own distance; on a surface only where the crosshair meets none.
    private bool Floats(PropsToolSettings tool) => tool.Snap != PropSnap.Surface || session.Target is { IsAvailable: true, InAir: true };

    /// <inheritdoc/>
    public HandPreview Own(in HandPreview preview) => Shown is { } it
        ? preview with { OfHand = true, Box = BoxOf(it), SetDownAt = it.Cell } : preview;

    /// <inheritdoc/>
    public Action? ComeBack() => model.Keep();

    /// <summary>What it set down, while the panel shows that preview; null: the prop follows the crosshair.</summary>
    internal SetDown? Shown => down is { } it && Host()?.PreviewShown == it.Preview ? it : null;
    /// <summary>For the frame: what is set down, the settings its ghost is drawn with and where it stands with them (the tool's of now,
    /// so that it goes with the wheel before the server has been asked again), and whether its preview is there to be seen.</summary>
    internal (SetDown? Down, PropsToolSettings Tool, WorldPosition At, bool Ready) Drawn
    {
        get
        {
            var (snapshot, tool, _) = model.ReadPreviewState();
            return Shown is { } it ? (it, tool, Moved(it, tool, it.Held, snapshot) ?? it.Asked, Host()?.PreviewReady == true) : (null, tool, default, false);
        }
    }
    /// <summary>Whether the crosshair is on what it set down (<see cref="HandPreview.IsAimedAt"/>).</summary>
    internal bool AimedAt(SetDown it) => session.Target is { IsAvailable: true } aim && Own(it).IsAimedAt(aim.Cell, aim.Ray, session.Grid, aim.InAir);
    private HandPreview Own(SetDown it) => new(HandPhase.Ready, Box: BoxOf(it), OfHand: true) { SetDownAt = it.Cell };

    public void Primary(ShaperToolClick click)
    {
        if (click.Repeat) return;
        var panel = Host();
        if (panel?.Making == true) { panel.SayStillMaking(); return; }
        bool keep = (click.Mods & KeyMods.Shift) != 0;
        if (Shown is { } it && Own(it).IsAimedAt(click.Cell, click.Ray, session.Grid, click.InAir))
        {
            bool ready = panel!.PreviewReady;
            if (ready && !panel.PreviewSeen(click)) return;
            if (keep && ready) model.KeepCopy();
            panel.Apply(); // says so while the preview is still being built
            return;
        }
        var (snapshot, tool, held) = model.ReadPreviewState();
        var aimed = snapshot.Target;
        var aim = snapshot.Aim;
        // Plan View: this click's own spot, not the last tick's.
        if (PlanView.PlanViewClientFeature.TryPointed(session, out var pointed))
        {
            aim = pointed is { } there ? new(there.Point, there.InAir ? null : there.Normal) : null;
            aimed = pointed is { } on ? PropsClientRuntime.Pointed(tool, snapshot.Origin, snapshot.CellSize, on.Point, on.InAir, on.Normal, held) : null;
        }
        if (aimed is not { } point) return;
        var from = new WorldPosition(point.X, point.Y - tool.Height, point.Z);
        Vector3? facing = null;
        if (tool.Piece is not null)
        {
            // its middle for the size it has now; the spot itself is kept, for another size or turn
            if (aim is not { } spot) return;
            try { point = PiecePlacing.At(spot, tool, held, snapshot.Origin, snapshot.CellSize); }
            catch (ArgumentException) { return; }
            (from, facing) = (spot.Point, spot.Normal);
        }
        if (Stage(new(0, click.Cell, from, tool, point, held) { Normal = facing }, keep) && held is null) model.Tool = model.Tool with { Refund = false };
    }

    /// <summary>Asks the panel for its preview, with the tool as it is in <paramref name="it"/>.</summary>
    private bool Stage(SetDown it, bool keep)
    {
        PanelDraft draft;
        if (it.Held is not null)
        {
            if (model.HeldDraft(it.Asked, keep, session.Temporary) is not { } put) return false;
            draft = put;
        }
        else
        {
            var tool = it.Tool;
            if (tool.Actual is not { } kind) return false;
            var args = new Dictionary<string, string>
            {
                ["template"] = kind.Id.ToString("D"), ["free"] = tool.FreeRotation ? "1" : "0",
            };
            if (tool.Quarter != 0) args["quarter"] = "1";
            void Number(string key, double value) => args[key] = value.ToString("R", CultureInfo.InvariantCulture);
            Number("x", it.Asked.X); Number("y", it.Asked.Y); Number("z", it.Asked.Z);
            Number("yaw", tool.Yaw); Number("pitch", tool.Pitch); Number("roll", tool.Roll);
            if (!PropScales.IsNormal(tool.Scale)) Number("scale", tool.Scale);
            draft = new("prop-place", Temporary: session.Temporary, Parameters: args, Refund: tool.Refund);
        }
        if (!stage(draft)) return false;
        uint shown = Host()?.PreviewShown ?? 0;
        down = shown == 0 ? null : it with { Preview = shown };
        if (shown != 0) Host()?.AskedBy(shown, () => Again(it));
        return true;
    }

    /// <summary>Asks once more for what was set down there, after its preview was refused and went: with the turn and the lift it has now, while
    /// it is still in the hand.</summary>
    private bool Again(SetDown it)
    {
        var (snapshot, tool, held) = model.ReadPreviewState();
        return !Other(it, tool, held) && Moved(it, tool, held, snapshot) is { } at &&
            Stage(it with { Tool = tool with { Refund = it.Tool.Refund }, Asked = at, Held = held }, held?.KeepNext == true);
    }

    /// <summary>What was set down is no longer in the hand.</summary>
    private static bool Other(SetDown it, PropsToolSettings tool, PropHeld? held) =>
        held?.Token != it.Held?.Token || held is null && tool.Template?.Id != it.Tool.Template?.Id;

    /// <summary>Where it stands with the tool as it is now; null: lifted or pushed out of the world.</summary>
    private static WorldPosition? Moved(SetDown it, PropsToolSettings tool, PropHeld? held, PropsClientSnapshot grid)
    {
        try
        {
            return tool.Piece is not null ? PiecePlacing.At(new(it.Point, it.Normal), tool, held, grid.Origin, grid.CellSize)
                : Placed(it.Point, tool, grid);
        }
        catch (ArgumentException) { return null; }
    }

    /// <summary>Right click: picks up again what it set down. With nothing set down it chooses the prop aimed at.</summary>
    public bool Secondary(ShaperToolClick click)
    {
        if (Shown is not null) { PickUp(); return true; }
        var grid = model.Snapshot;
        var aimed = model.Aimed;
        // Plan View: this click's own spot, not the last tick's.
        if (PlanView.PlanViewClientFeature.TryPointed(session, out var pointed)) aimed = pointed is { InAir: false } on ? (on.Point, 0u) : null;
        var (point, entity) = aimed ?? (new WorldPosition(grid.Origin.X + (click.Cell.X + .5) * grid.CellSize,
            grid.Origin.Y + (click.Cell.Y + .5) * grid.CellSize, grid.Origin.Z + (click.Cell.Z + .5) * grid.CellSize), 0u);
        model.Send("props-select", PropAim.Ask(point, entity != 0));
        return true;
    }

    /// <summary>Takes its preview away; the prop follows the crosshair again.</summary>
    internal void PickUp()
    {
        if (Shown is not null) Host()?.Drop();
        down = null;
    }

    /// <summary>Each client tick. The preview goes when what was set down is no longer in the hand (put back, another prop chosen). When
    /// the wheel, R or the tab changed the prop it is asked for again where it stands, and Enter waits for that.</summary>
    internal void Tick()
    {
        if (down is not { } it) return;
        if (Shown is null || Host() is not { } panel) { down = null; return; } // made, dropped, or another preview's turn
        var (snapshot, tool, held) = model.ReadPreviewState();
        if (Other(it, tool, held)) { PickUp(); return; }
        var at = Moved(it, tool, held, snapshot);
        if (at == it.Asked && Turn(tool) == Turn(it.Tool)) { panel.OutOfDate(0); return; }
        panel.OutOfDate(it.Preview);
        long now = Clock();
        if (rebuiltAt is { } was && now - was < RebuildGapMs) return;
        rebuiltAt = now;
        if (at is not { } point || !Stage(it with { Tool = tool with { Refund = it.Tool.Refund }, Asked = point, Held = held }, held?.KeepNext == true)) PickUp();
        static (double, double, double, bool, float, InvisiblePiece?, int) Turn(PropsToolSettings t) =>
            (t.Yaw, t.Pitch, t.Roll, t.FreeRotation, t.Scale, t.Piece, t.Quarter);
    }

    private static WorldPosition Placed(WorldPosition point, PropsToolSettings tool, PropsClientSnapshot grid)
    {
        if (tool.Snap == PropSnap.Grid) point = PropGeometry.Snap(point, PropSnap.Grid, grid.Origin, grid.CellSize, null);
        var at = new WorldPosition(point.X, point.Y + tool.Height, point.Z);
        PropGeometry.Validate(at);
        return at;
    }

    /// <summary>The cells its model covers there; before the model's size is known, the one cell it stands in. An invisible wall always counts
    /// as that one cell: who puts it down often stands inside the box round a turned one, where every click would then place it. For one
    /// of Shaper's pieces it is the cell of the spot it was put at: its own point is its middle, metres above or beside that.</summary>
    private CellBox? BoxOf(SetDown it)
    {
        var grid = session.Grid;
        if (it.Tool.IsPiece) return CellBox.FromCorners(grid.CellOf(it.Point), grid.CellOf(it.Point));
        var turn = it.Held?.Turned(it.Tool) ?? PropGeometry.Rotation(it.Tool.Yaw, it.Tool.Pitch, it.Tool.Roll, it.Tool.FreeRotation);
        string? model = (it.Held?.Template ?? it.Tool.Template)?.Name;
        if (model is null || PropCatalogue.IsWall(model) || Bounds(model) is not { } bounds || !bounds.TryPlace(it.Asked, turn, new Vector3(it.Held?.Size ?? it.Tool.Scale), out var center, out var size))
            return CellBox.FromCorners(grid.CellOf(it.Asked), grid.CellOf(it.Asked));
        // Half the box its turned edges span.
        var x = Vector3.Abs(Vector3.Transform(Vector3.UnitX * size.X, turn));
        var y = Vector3.Abs(Vector3.Transform(Vector3.UnitY * size.Y, turn));
        var z = Vector3.Abs(Vector3.Transform(Vector3.UnitZ * size.Z, turn));
        var half = (x + y + z) * .5f;
        return CellBox.FromCorners(grid.CellOf(new(center.X - half.X, center.Y - half.Y, center.Z - half.Z)),
            grid.CellOf(new(center.X + half.X, center.Y + half.Y, center.Z + half.Z)));
    }

    /// <summary>Q + wheel: up and down. Alt + wheel: turns it about the world's upright axis in fine steps, wheel up as the card's
    /// Counterclockwise. The wheel: nearer and farther where it hangs in the air; set down and aimed at, the preview goes with it.
    /// Shift + wheel does nothing: a prop has its own size. An invisible wall or floor has two: Shift + wheel steps its width, and with
    /// Q held too its height or length.</summary>
    public bool TryWheel(int steps, KeyMods mods, bool vertical)
    {
        if ((mods & KeyMods.Ctrl) != 0) return false;
        bool shift = (mods & KeyMods.Shift) != 0;
        if ((mods & KeyMods.Alt) != 0 && !vertical)
        {
            TurnBy(steps * (shift ? FineDegrees : NotchDegrees));
            return true; // with the free hammer too: the notch then moves nothing
        }
        var tool = model.Tool;
        if (shift && tool.IsPiece && !tool.FreeHammer)
        {
            var sides = tool.Sides;
            model.Tool = tool.Sized(vertical ? sides with { Second = InvisiblePieces.Step(sides.Second, steps) }
                : sides with { Width = InvisiblePieces.Step(sides.Width, steps) });
            return true;
        }
        if (shift && !vertical) return true;
        if (vertical)
        {
            model.Tool = tool with { Height = Math.Clamp(tool.Height + steps * .5, -64, 64) };
            return true;
        }
        if (!Floats(tool)) return true;
        double distance = Math.Clamp(tool.Distance + steps * .5, 2, 64), by = distance - tool.Distance;
        model.Tool = tool with { Distance = distance };
        if (by != 0 && Shown is { } it && session.Target?.Ray is { } ray && AimedAt(it))
            down = it with { Point = new(it.Point.X + ray.Direction.X * by, it.Point.Y + ray.Direction.Y * by, it.Point.Z + ray.Direction.Z * by) };
        return true;
    }

    /// <summary>R: a quarter turn. The free hammer turns with the game's own keys.</summary>
    public bool Turn(int quarters) => TurnBy(quarters * 90);

    // About the upright axis: the yaw comes after the pitch and the roll, and on top of a held object's own turn.
    private bool TurnBy(double degrees)
    {
        var tool = model.Tool;
        if (tool.FreeHammer || tool.Template is null && model.Held is null) return false;
        model.Tool = PropTurn.By(tool, 0, degrees);
        return true;
    }

    /// <summary>prop-hands: the hint row, for the clicks and the hands-on keys together. Null: nothing but the clicks, which Shaper says.</summary>
    public IReadOnlyList<ShaperHint>? Hints
    {
        get
        {
            var (snapshot, tool, held) = model.ReadPreviewState();
            var now = new HintsOf(tool, held, snapshot.Look, Shown is not { } it ? HandAim.None : AimedAt(it) ? HandAim.OnPreview : HandAim.Elsewhere,
                keyName(PropHandKey.PickUp), keyName(PropHandKey.Copy), keyName(PropHandKey.PlaceMore), HandWords.Language, ShaperShortcuts.Display);
            if (Volatile.Read(ref hintsKept) is { } kept && kept.Of.Same(now)) return kept.Row;
            var row = Hint(model, keyName, now.Aim);
            Volatile.Write(ref hintsKept, new(now, row));
            return row;
        }
    }
    // What the row's words are made from: it is asked for every tick, and made again only when one of these changed.
    private readonly record struct HintsOf(PropsToolSettings Tool, PropHeld? Held, PropLook? Look, HandAim Aim, string? PickUp, string? Copy, string? More,
        string Language, ShortcutMap Keys)
    {
        public bool Same(in HintsOf o) => ReferenceEquals(Tool, o.Tool) && ReferenceEquals(Held, o.Held) && ReferenceEquals(Look, o.Look) && Aim == o.Aim &&
            PickUp == o.PickUp && Copy == o.Copy && More == o.More && Language == o.Language && ReferenceEquals(Keys, o.Keys);
    }
    private sealed record HintsKept(HintsOf Of, IReadOnlyList<ShaperHint>? Row);
    private HintsKept? hintsKept;

    /// <summary>The hint row for <paramref name="model"/>'s state. <paramref name="aim"/>: with a preview set down, whether the crosshair is
    /// on it; <see cref="HandAim.None"/> with nothing set down.</summary>
    public static IReadOnlyList<ShaperHint>? Hint(PropsClientModel model, Func<PropHandKey, string?>? keyName = null, HandAim aim = HandAim.None)
    {
        keyName ??= DefaultKey;
        var (snapshot, tool, held) = model.ReadPreviewState();
        var hints = new List<ShaperHint>();
        if (held is not null || tool.Template is not null)
        {
            hints.Add(ShaperHint.Left(aim switch
            {
                HandAim.None => ShaperLocale.Get("props.hints.preview_here"),
                HandAim.OnPreview => ShaperLocale.Get("props.hints.place_it"),
                _ => ShaperLocale.Get("props.hints.move_preview"),
            }));
            if (held?.Copy == true) hints.Add(ShaperHint.Left(ShaperLocale.Get("props.hints.keep_copying"), "Shift"));
            if (aim != HandAim.None) hints.Add(ShaperHint.Right(ShaperLocale.Get("props.hints.pick_up_again")));
            if (tool.IsPiece && !tool.FreeHammer) Sizes(hints, tool, held);
        }
        else if (tool.FreeHammer) hints.Add(ShaperHint.Left(ShaperLocale.Get("props.hints.place")));
        // a held invisible piece has its sizes to say, moved or copied
        if (held is not null) return held.Copy || tool.IsPiece ? hints : null;
        if (snapshot.Look is not { } look) return tool.IsPiece ? hints : null;
        string name = look.Name; // whole: the hint row gets smaller when it needs more room
        if (keyName(PropHandKey.PickUp) is { } pick)
            hints.Add(ShaperHint.Press(pick, look.CanMove ? ShaperLocale.Get("props.hints.pick_up", name)
                : look.MoveBrief is { } why ? ShaperLocale.Get("props.hints.cant_pick_up_why", name, why) : ShaperLocale.Get("props.hints.cant_pick_up", name)));
        if (look.CanCopy && keyName(PropHandKey.Copy) is { } copy) hints.Add(ShaperHint.Press(copy, ShaperLocale.Get("props.hints.copy")));
        if (look.CanPlace && keyName(PropHandKey.PlaceMore) is { } more) hints.Add(ShaperHint.Press(more, ShaperLocale.Get("props.hints.place_more")));
        return hints.Count == 0 ? null : hints;
    }

    // Shift + wheel the width, with the height key held too the height or length (the player's own keys where they changed them).
    private static void Sizes(List<ShaperHint> hints, PropsToolSettings tool, PropHeld? held)
    {
        var keys = ShaperShortcuts.Display;
        if (keys.Hint(ShaperHint.Wheel(ShaperLocale.Get("props.hints.width"), "Shift")) is not { } wheel) return;
        hints.Add(wheel with { Spare = ShaperHud.SpareSize });
        if (keys.Named("height") is not { } key) return;
        hints.Add(wheel with
        {
            Label = PiecePlacing.Flat(PiecePlacing.Turn(tool, held)) ? ShaperLocale.Get("props.hints.length") : ShaperLocale.Get("props.hints.height"),
            Key = wheel.Input == ShaperHintInput.Key ? key + " + " + wheel.Key : "Shift + " + key,
            Spare = ShaperHud.SpareSize,
        });
    }
}
