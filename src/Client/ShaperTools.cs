using Kiln;
using KilnShaper.Protocol;
using KilnShaper.Selections;

namespace KilnShaper.Client;

/// <summary>A tool the panel (or a client feature) arms in Shaper mode: a brush, a shape stamp, paste. While one is armed,
/// the mouse buttons go to it instead of setting corners (corners stay on the Select tool, which arms nothing). It only
/// sends requests through <see cref="IShaperSession"/>; the server checks and runs them. Client main thread.</summary>
public interface IShaperTool
{
    /// <summary>For the HUD: the tool's plain name ("Brush: Add").</summary>
    string Name { get; }

    /// <summary>The actual live settings for the badge (wheel changes included). Features without settings use their name.</summary>
    string Summary => Name;

    /// <summary>For the HUD: what a left click does ("add ground where you aim").</summary>
    string ClickHint { get; }

    /// <summary>While the left button is held, <see cref="Primary"/> repeats this many times a second (brushes), capped by the
    /// player's strokes per second; 0: once per press.</summary>
    double RepeatPerSecond => 0;

    /// <summary>Left click at the aim point (and its repeats while held: <see cref="ShaperToolClick.Repeat"/>).</summary>
    void Primary(ShaperToolClick click);

    /// <summary>Right click at the aim point. False: the tool has no secondary action, and the click sets corner 2.</summary>
    bool Secondary(ShaperToolClick click) => false;

    /// <summary>The wheel while armed, after the features had it and before Shaper's own handling: <paramref name="mods"/>
    /// held (Shift: brush size), <paramref name="vertical"/> while Q is held (paste and masonry offset). True: consumed.</summary>
    bool TryWheel(int steps, KeyMods mods, bool vertical) => false;

    /// <summary>The wheel moved the aim point in the air from cell <paramref name="from"/> to <paramref name="to"/> while the crosshair is
    /// on this tool's own preview: the preview goes along.</summary>
    void Push(CellPos from, CellPos to) { }

    /// <summary>s7-curve: the held left button came up (or the hold ended: mode off, tool put away, a new press). Only for a
    /// tool that repeats (<see cref="RepeatPerSecond"/> above 0), once per press. The curve tool sends its swept path here.</summary>
    void Released() { }

    /// <summary>s7-curve: the tool's own hint row words (null: Shaper's usual "Shape"/"Place" on the left button).</summary>
    IReadOnlyList<ShaperHint>? Hints => null;

    /// <summary>What the tool is, with its values and keys, for the badge, the strip and the hint row (<see cref="HandState"/>).
    /// Read every tick: keep it until a value changes. Null: it is read by its type.</summary>
    HandTool? InHand => null;

    /// <summary>The panel's preview (<paramref name="preview"/>), with what only this tool knows of it: that it set it down, where, and the
    /// cells it covers. The panel's own tools leave it as it is. Read every tick.</summary>
    HandPreview Own(in HandPreview preview) => preview;

    /// <summary>A feature's tool that is about to make way for another (a middle click goes to Paint): what takes it up again just as it
    /// is now. Null: it can't come back.</summary>
    Action? ComeBack() => null;
}

/// <summary>Where a tool click lands.</summary>
/// <param name="Cell">The aim cell (the hit cell, snapped to the face when the player's setting says so, or the air point).</param>
/// <param name="InAir">The crosshair hit nothing; <paramref name="Cell"/> is the point in the air at the wheel's distance.</param>
/// <param name="Mods">Modifier keys held.</param>
/// <param name="Repeat">A repeat while the button is held (brushes).</param>
public readonly record struct ShaperToolClick(CellPos Cell, bool InAir, KeyMods Mods, bool Repeat)
{
    /// <summary>The view ray behind the click, for tools that find their own landing (brushes: the server follows it to the
    /// first ground or block, <see cref="Ops.BrushAim"/>). Null where the camera isn't known.</summary>
    public AimRay? Ray { get; init; }

    /// <summary>Whether <see cref="Cell"/> lies in front of the ground the click met (its bottom face is the ground's level where that is
    /// level), or is the ground's own cell (then its top face is). The game's point is a centimetre to either side of the surface, so with
    /// "snap to face" off it can be both. Null: the click met no ground.</summary>
    public bool? InFront => Ray?.Outside is { } outside ? Cell == outside : null;

    /// <summary>How long ago the button went down, in milliseconds. A game that hangs hands its clicks on late.</summary>
    public long AgoMs { get; init; }
}

/// <summary>The view ray behind a click: it starts about at the character (<see cref="ShaperAim.BrushRayOrigin"/>).
/// <paramref name="Solid"/> and <paramref name="Outside"/>: the game's crosshair met the ground (no prop or creature) in reach,
/// in that cell, through the face in front of which <paramref name="Outside"/> lies; null past its reach.</summary>
public readonly record struct AimRay(WorldPosition Origin, System.Numerics.Vector3 Direction, CellPos? Solid = null, CellPos? Outside = null);

/// <summary>Shows a hint that would repeat (each refused dab of a held stroke) once: again only for other words, or after
/// <paramref name="quietMs"/> without it (a new stroke). Times are milliseconds.</summary>
public sealed class HintOnce(long quietMs)
{
    private string? last;
    private long lastAt;

    /// <summary>Whether to show <paramref name="text"/> now.</summary>
    public bool Show(string text, long now)
    {
        bool show = last is null || text != last || now - lastAt >= quietMs;
        last = text;
        lastAt = now;
        return show;
    }
}

/// <summary>What Esc does in Shaper mode: one layer per press.</summary>
public enum EscapeStep
{
    /// <summary>Put the armed tool away (back to selecting).</summary>
    Disarm,
    /// <summary>Drop the panel's preview.</summary>
    DropPreview,
    /// <summary>Close the panel window.</summary>
    ClosePanel,
    /// <summary>Clear the selection and corners.</summary>
    ClearSelection,
    /// <summary>Nothing of Shaper's to peel: Shaper mode leaves Esc to the game (panel-fix: T leaves the mode).</summary>
    None,
    /// <summary>Cancel an in-flight terrain sample request without disarming the current tool.</summary>
    CancelSample,
    /// <summary>level-grass: a sample just switched the tool to Paint; go back to the tool (and material) from before it.</summary>
    BackToTool,
    /// <summary>Stop the change being made (<see cref="IShaperPanel.Stoppable"/>).</summary>
    StopChange,
}

/// <summary>Esc's words (panel-fix): the short toast after a step, and what the next press will do for the glance card and
/// the hint row. Null for <see cref="EscapeStep.None"/>: Esc is the game's and Shaper shows nothing.</summary>
public static class ShaperEscape
{
    /// <summary>Esc pressed with nothing left to peel, before Shaper let Esc go back to the game (a tick later).</summary>
    public static string Nothing => ShaperLocale.Get("toasts.escape.nothing");

    /// <summary>What Esc just did after going back from a sample: "Back to Raise" (<paramref name="tool"/>), else the plain
    /// words for <see cref="EscapeStep.BackToTool"/>.</summary>
    public static string BackTo(string? tool) =>
        string.IsNullOrWhiteSpace(tool) ? ShaperLocale.Get("toasts.escape.back_to_tool") : ShaperLocale.Get("toasts.escape.back_to", tool);

    /// <summary>What Esc just did to the running change (<paramref name="id"/>: <see cref="HandTool.Id"/>): a cut and a move are put
    /// back whole, everything else keeps what it wrote. The server's answer says how much that was, and whether Undo takes it back.</summary>
    public static string Stopping(string? id) => id switch
    {
        "cut" or "move" => ShaperLocale.Get("toasts.escape.stopping_puts_back"),
        "undo" or "redo" or "prop-move" => ShaperLocale.Get("toasts.escape.stopping"),
        _ => ShaperLocale.Get("toasts.escape.stopping_keeps"),
    };

    /// <summary>What Esc just did ("Preview dropped").</summary>
    public static string? Done(EscapeStep step) => step switch
    {
        EscapeStep.CancelSample => TerrainSampleText.EscapeDone(),
        EscapeStep.BackToTool => ShaperLocale.Get("toasts.escape.back_to_tool"),
        EscapeStep.StopChange => ShaperLocale.Get("toasts.escape.stopping"),
        EscapeStep.Disarm => ShaperLocale.Get("toasts.escape.tool_put_away"),
        EscapeStep.DropPreview => ShaperLocale.Get("toasts.escape.preview_dropped"),
        EscapeStep.ClosePanel => ShaperLocale.Get("toasts.escape.panel_closed"),
        EscapeStep.ClearSelection => ShaperLocale.Get("toasts.escape.selection_cleared"),
        _ => null,
    };

    /// <summary>What the next Esc will do ("Drop preview").</summary>
    public static string? Next(EscapeStep step) => step switch
    {
        EscapeStep.CancelSample => TerrainSampleText.EscapeNext(),
        EscapeStep.BackToTool => ShaperLocale.Get("hints.escape.back_to_tool"),
        EscapeStep.StopChange => ShaperLocale.Get("hints.escape.stop_change"),
        EscapeStep.Disarm => ShaperLocale.Get("hints.escape.put_tool_away"),
        EscapeStep.DropPreview => ShaperLocale.Get("hints.escape.drop_preview"),
        EscapeStep.ClosePanel => ShaperLocale.Get("hints.escape.close_panel"),
        EscapeStep.ClearSelection => ShaperLocale.Get("hints.escape.clear_selection"),
        _ => null,
    };

    /// <summary>The hint row's one word for the next Esc ("Drop").</summary>
    public static string? Short(EscapeStep step) => step switch
    {
        EscapeStep.CancelSample => TerrainSampleText.EscapeShort(),
        EscapeStep.BackToTool => ShaperLocale.Get("hints.escape.short.back"),
        EscapeStep.StopChange => ShaperLocale.Get("hints.escape.short.stop"),
        EscapeStep.Disarm => ShaperLocale.Get("hints.escape.short.put_away"),
        EscapeStep.DropPreview => ShaperLocale.Get("hints.escape.short.drop"),
        EscapeStep.ClosePanel => ShaperLocale.Get("hints.escape.short.close"),
        EscapeStep.ClearSelection => ShaperLocale.Get("hints.escape.short.clear"),
        _ => null,
    };
}

/// <summary>The row of cells an area was marked at. The ground is there, so what a preview shows below it is in the ground.</summary>
internal static class MarkedRows
{
    /// <summary><paramref name="corner"/>: a corner click made <paramref name="now"/>, so it is the lower corner. The wheel or a card button
    /// that makes the area taller or deeper keeps the row, and a move takes it along.</summary>
    public static int? After(int? row, ShaperSelectionState was, ShaperSelectionState now, bool corner)
    {
        if (now.Selection is not { } area) return null;
        var b = area.Bounds;
        if (corner && now.Pos1 is { } p1 && now.Pos2 is { } p2) return Math.Min(p1.Y, p2.Y);
        if (corner || row is not { } at || was.Selection is not { } old || old.Polygon.Count != area.Polygon.Count) return b.Y;
        if (old.Bounds.SizeY == b.SizeY) at += b.Y - old.Bounds.Y;
        return Math.Clamp(at, b.Y, b.Y + b.SizeY - 1);
    }
}

/// <summary>One stray click must not throw away an outline or a curve somebody drew point by point: the first click that would says
/// so and does nothing, a second one does it. Client main thread.</summary>
internal sealed class ReplaceDrawnArea(Func<long> clock, Action<string> say)
{
    internal const int Points = 3;
    /// <summary>How long the question stands.</summary>
    internal const long AskMs = 10_000;
    private (uint Revision, long At)? asked;

    /// <summary>Whether a click that starts a new area may go on.</summary>
    public bool Allows(ShaperSelectionState marked)
    {
        int points = marked.Selection switch
        {
            { Shape: SelectionShape.Curve, Curve: { } curve } => curve.Points.Count,
            { Shape: SelectionShape.PolygonPrism } outline => outline.Polygon.Count,
            _ => 0,
        };
        return Allows(marked.Revision, points);
    }

    /// <summary>The same for the <paramref name="points"/> drawn so far, which a click too far away from them would drop
    /// (<see cref="AreaShapes.TooFar(CellPos, IReadOnlyList{CellPos}, double)"/>).</summary>
    public bool Allows(uint revision, int points)
    {
        long now = clock();
        if (points < Points || asked is { } was && was.Revision == revision && now - was.At <= AskMs)
        {
            asked = null;
            return true;
        }
        asked = (revision, now);
        say(ShaperLocale.Get("toasts.replace_points", points));
        return false;
    }
}

/// <summary>Routes Shaper mode's mouse buttons: to the armed tool (with held repeats at the brush rate), else to the
/// corners. Pure logic, driven by <see cref="ShaperClient"/>; times are milliseconds.</summary>
public sealed class ShaperClickRouter(Func<IShaperTool?> armed, Action<string> corner, Action<string> say)
{
    private IShaperTool? holding;
    private long nextRepeat;
    private double interval;

    /// <summary>Whether a held tool is repeating.</summary>
    public bool Holding => holding is not null;

    /// <summary>The armed tool: the panel's, else the first feature's.</summary>
    public static IShaperTool? Armed(IShaperPanel? panel, IEnumerable<IShaperClientFeature> features, Action<Type, Exception>? failed)
    {
        try
        {
            if (panel?.ArmedTool is { } t) return t;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            failed?.Invoke(panel!.GetType(), e);
        }
        foreach (var f in features)
        {
            try
            {
                if (f.ArmedTool is { } t) return t;
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                failed?.Invoke(f.GetType(), e);
            }
        }
        return null;
    }

    /// <summary>Which layer Esc peels: the preview, the tool, the window, the selection; then none (Esc is the game's).</summary>
    public static EscapeStep Escape(bool toolArmed, bool panelPreview, bool panelOpen, bool anythingSelected) =>
        Escape(sampling: false, making: false, backFromSample: false, toolArmed, panelPreview, panelOpen, anythingSelected);

    /// <summary>As above, after what is under way: an in-flight terrain sample, then the change being made. The way back from a sample
    /// (level-grass) comes next: while the Paint tool a sample switched to is still in hand and unused, Esc goes back to the tool before
    /// it instead of putting Paint away.</summary>
    public static EscapeStep Escape(bool sampling, bool making, bool backFromSample, bool toolArmed, bool panelPreview, bool panelOpen, bool anythingSelected) =>
        sampling ? EscapeStep.CancelSample
        : making ? EscapeStep.StopChange
        : backFromSample ? EscapeStep.BackToTool
        : panelPreview ? EscapeStep.DropPreview
        : toolArmed ? EscapeStep.Disarm
        : panelOpen ? EscapeStep.ClosePanel
        : anythingSelected ? EscapeStep.ClearSelection
        : EscapeStep.None;

    /// <summary>A mouse button went down. <paramref name="click"/> is null when there is no aim point.</summary>
    public void Press(uint button, ShaperToolClick? click, long now, int strokesPerSecond)
    {
        // A left press while a hold is still open (its release never came) ends that hold first.
        if (button == ShaperInput.Left) EndHold();
        var tool = armed();
        if (tool is null)
        {
            holding = null;
            corner(button == ShaperInput.Left ? "pos1" : "pos2");
            return;
        }
        if (click is not { } c)
        {
            say(ShaperLocale.Get("toasts.aim_first"));
            return;
        }
        if (button == ShaperInput.Right)
        {
            if (!tool.Secondary(c)) corner("pos2");
            return;
        }
        tool.Primary(c);
        double rate = tool.RepeatPerSecond;
        if (strokesPerSecond > 0) rate = Math.Min(rate, strokesPerSecond);
        if (rate > 0 && double.IsFinite(rate))
        {
            holding = tool;
            interval = 1000.0 / Math.Min(rate, 60);
            nextRepeat = now + (long)Math.Ceiling(interval);
        }
    }

    /// <summary>A mouse button came up.</summary>
    public void Release(uint button)
    {
        if (button == ShaperInput.Left) EndHold();
    }

    // The hold is over: the tool hears it once (s7-curve's sweep ends here).
    private void EndHold()
    {
        var was = holding;
        holding = null;
        was?.Released();
    }

    /// <summary>Every client tick: repeats a held tool while <paramref name="stillDown"/>, the same tool is armed, and its
    /// interval has passed. At most one repeat per tick.</summary>
    public void Tick(long now, bool stillDown, Func<ShaperToolClick?> click)
    {
        if (holding is null) return;
        if (!stillDown || !ReferenceEquals(armed(), holding))
        {
            EndHold();
            return;
        }
        if (now < nextRepeat) return;
        nextRepeat = Math.Max(nextRepeat + (long)Math.Ceiling(interval), now + 1);
        if (click() is { } c) holding.Primary(c with { Repeat = true });
    }

    /// <summary>Stops a held repeat (mode off, tool put away).</summary>
    public void Stop() => EndHold();
}

/// <summary>An armed tool the rotate key (R) turns itself: the Wedge turns which side is low a quarter at a time, a prop itself.
/// With Paste or a Blueprint in the hand R turns the copy; what can't be turned says so.</summary>
public interface IShaperTurnTool
{
    /// <summary>Turns the tool <paramref name="quarters"/> quarter turns; false when it has nothing to turn.</summary>
    bool Turn(int quarters);

    /// <summary>Why it can't be turned here, in the player's words. Null: it has no sides to turn.</summary>
    string? WhyNot => null;
}
