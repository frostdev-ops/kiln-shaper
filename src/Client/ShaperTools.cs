using Kiln;

namespace KilnShaper.Client;

/// <summary>A tool the panel (or a client feature) arms in Shaper mode: a brush, a shape stamp, paste. While one is armed,
/// the mouse buttons go to it instead of setting corners (corners stay on the Select tool, which arms nothing). It only
/// sends requests through <see cref="IShaperSession"/>; the server checks and runs them. Client main thread.</summary>
public interface IShaperTool
{
    /// <summary>For the HUD: the tool's plain name ("Brush: Add").</summary>
    string Name { get; }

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
}

/// <summary>Where a tool click lands.</summary>
/// <param name="Cell">The aim cell (the hit cell, snapped to the face when the player's setting says so, or the air point).</param>
/// <param name="InAir">The crosshair hit nothing; <paramref name="Cell"/> is the point in the air at the wheel's distance.</param>
/// <param name="Mods">Modifier keys held.</param>
/// <param name="Repeat">A repeat while the button is held (brushes).</param>
public readonly record struct ShaperToolClick(CellPos Cell, bool InAir, KeyMods Mods, bool Repeat);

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
    /// <summary>Leave Shaper mode (the next Esc reaches the game's menu).</summary>
    EndMode,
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

    /// <summary>Which layer Esc peels: the tool, the preview, the window, the selection, then the mode.</summary>
    public static EscapeStep Escape(bool toolArmed, bool panelPreview, bool panelOpen, bool anythingSelected) =>
        toolArmed ? EscapeStep.Disarm
        : panelPreview ? EscapeStep.DropPreview
        : panelOpen ? EscapeStep.ClosePanel
        : anythingSelected ? EscapeStep.ClearSelection
        : EscapeStep.EndMode;

    /// <summary>A mouse button went down. <paramref name="click"/> is null when there is no aim point.</summary>
    public void Press(uint button, ShaperToolClick? click, long now, int strokesPerSecond)
    {
        var tool = armed();
        if (tool is null)
        {
            holding = null;
            corner(button == ShaperInput.Left ? "pos1" : "pos2");
            return;
        }
        if (click is not { } c)
        {
            say("Aim at a spot first.");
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
        if (button == ShaperInput.Left) holding = null;
    }

    /// <summary>Every client tick: repeats a held tool while <paramref name="stillDown"/>, the same tool is armed, and its
    /// interval has passed. At most one repeat per tick.</summary>
    public void Tick(long now, bool stillDown, Func<ShaperToolClick?> click)
    {
        if (holding is null) return;
        if (!stillDown || !ReferenceEquals(armed(), holding))
        {
            holding = null;
            return;
        }
        if (now < nextRepeat) return;
        nextRepeat = Math.Max(nextRepeat + (long)Math.Ceiling(interval), now + 1);
        if (click() is { } c) holding.Primary(c with { Repeat = true });
    }

    /// <summary>Stops a held repeat (mode off, tool put away).</summary>
    public void Stop() => holding = null;
}
