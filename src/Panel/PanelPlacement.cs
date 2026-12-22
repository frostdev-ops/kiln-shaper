using Kiln;

namespace KilnShaper.Panel;

/// <summary>A window's place in Kiln's units (UiWindowOptions.Position, Width, Height; UiPlacement): the centre as fractions
/// of the viewport, the size in pixels at UI scale 1.</summary>
internal readonly record struct PanelSpot(float X, float Y, float Width, float Height)
{
    internal static PanelSpot Of(ShaperRect r, float width, float height, float scale) =>
        new((r.X + r.Width / 2) / width, (r.Y + r.Height / 2) / height, r.Width / Unit(scale), r.Height / Unit(scale));

    /// <summary>Where Kiln draws a window with these options on a display of this size (pixels).</summary>
    internal ShaperRect Pixels(float width, float height, float scale)
    {
        float w = Width * Unit(scale), h = Height * Unit(scale);
        return new(X * width - w / 2, Y * height - h / 2, w, h);
    }

    private static float Unit(float scale) => float.IsFinite(scale) && scale > 0 ? scale : 1;
}

/// <summary>Where one of Shaper's windows sits (the card, the material picker; Nexus 484, 1.4.1). Kiln remembers both
/// windows (RememberPlacement) and shows them where the player left them, at their size, across closing, tool changes and
/// game starts. Shaper places a window itself only while the player has not moved or resized it since Shaper last did:
/// the first open (Kiln drew the window's options, nothing was remembered yet), a tool that wants another size, a new
/// display. A window the player placed is left alone, except that a display change pulls it back on screen (at most the
/// display's size), never back to Shaper's layout. While the player holds the window (WindowMovedByUser,
/// WindowResizedByUser) Shaper leaves it be, and the bounds tell after: what differs from what Shaper last gave it is the
/// player's (a click that does not move it is not). Not the player's doing: a new display (Kiln shows a closed window again
/// from what it remembers, in its own units; ImGui keeps an open one's pixels), Kiln's "Clear UI placement" (the window is
/// back at its options), and a game start, where Kiln shows the window where it was last: Shaper's layout of the tool open
/// then, unless <paramref name="playerPlaced"/> (PanelPlacedFile; Kiln remembers Shaper's own rects too, so only Shaper
/// knows). Pure: the panel hands it this frame's rect and the layout it would choose, both in pixels.</summary>
internal sealed class PanelPlacement(PanelSpot first, bool playerPlaced = false)
{
    /// <summary>Pixels: ImGui rounds a window's position, and Kiln's remembered placement is kept to half a pixel.</summary>
    private const float Slack = 2;

    private ShaperRect? ours;           // what Shaper last gave the window; null once the player moved or resized it
    private ShaperRect? tried;          // the layout Shaper last asked for: asked once, never every frame
    private bool opened, settling;
    private (float W, float H, float S) display;

    /// <summary>Shaper still lays the window out (the player has not moved or resized it).</summary>
    internal bool Following => opened ? ours is not null : !playerPlaced;

    /// <summary>One frame of the window: the rect to give it (pixels: MoveTo and Resize), or null to leave it where it is.</summary>
    /// <param name="drawn">Where Kiln drew it this frame (pixels).</param>
    /// <param name="wanted">Where Shaper's layout puts it now (pixels).</param>
    /// <param name="playerHolds">The player drags it or holds a resize grip or border this frame.</param>
    internal ShaperRect? Decide(ShaperRect drawn, ShaperRect wanted, float width, float height, float scale, bool playerHolds)
    {
        bool starting = !opened, newDisplay = starting || display != (width, height, scale);
        display = (width, height, scale);
        if (starting)
        {
            // Kiln drew the options (nothing remembered: still Shaper's) or where the window was last
            opened = true;
            ours = playerPlaced && !Near(drawn, first.Pixels(width, height, scale)) ? null : drawn;
        }
        else if (newDisplay)
        {
            // Kiln placed it again for this display, or ImGui kept its pixels: not the player's doing
            tried = null;
            if (ours is not null) ours = drawn;
        }
        if (playerHolds) { settling = false; return null; }
        if (settling)
        {
            // the frame after Shaper placed it: what Kiln drew (kept inside the display, ImGui's minimum size) is Shaper's
            settling = false;
            if (ours is not null) { ours = drawn; return null; }
        }
        if (ours is { } o && !Near(drawn, o)) ours = null;
        // back at the window's options with nobody holding it: Kiln forgot its place ("Clear UI placement" in Shaper's settings,
        // since 0.2.0-dev.33.14). Shaper's again, and the layout it asked for before is gone with it.
        if (ours is null && Near(drawn, first.Pixels(width, height, scale))) { ours = drawn; tried = null; }
        // exactly where Shaper would put it (the player never moved it, also before this game start): Shaper's to lay out
        if (ours is null && Near(drawn, wanted)) ours = drawn;
        if (ours is not null)
        {
            if (Near(drawn, wanted) || tried is { } t && Near(t, wanted)) return null;
            ours = tried = wanted; settling = true;
            return wanted;
        }
        return newDisplay && !Inside(drawn, width, height) ? OnScreen(drawn, width, height) : null;
    }

    private static bool Near(ShaperRect a, ShaperRect b) =>
        MathF.Abs(a.X - b.X) <= Slack && MathF.Abs(a.Y - b.Y) <= Slack &&
        MathF.Abs(a.Width - b.Width) <= Slack && MathF.Abs(a.Height - b.Height) <= Slack;

    private static bool Inside(ShaperRect r, float width, float height) =>
        r.X >= -Slack && r.Y >= -Slack && r.Right <= width + Slack && r.Bottom <= height + Slack;

    /// <summary>Where Kiln drew a window this frame, in pixels (its placement is set before its draw callback runs).</summary>
    internal static ShaperRect? Drawn(UiPlacement? placement, float width, float height, float scale)
    {
        if (placement is not { } p || !(width > 0 && height > 0)) return null;
        float s = SafeScale(scale);
        return new(p.Left * width, p.Top * height, p.Width * s, p.Height * s);
    }

    /// <summary>Gives a window a rect in pixels (Kiln applies it on the window's next frame).</summary>
    internal static void Give(UiWindow window, ShaperRect r, float width, float height, float scale)
    {
        float s = SafeScale(scale);
        window.Resize(r.Width / s, r.Height / s);
        window.MoveTo(r.X / width, r.Y / height, 0, 0);
    }

    private static float SafeScale(float scale) => float.IsFinite(scale) && scale > 0 ? scale : 1;

    /// <summary>The same window moved (and shrunk only if it is bigger than the display) to be wholly on screen.</summary>
    internal static ShaperRect OnScreen(ShaperRect r, float width, float height)
    {
        float w = Math.Min(r.Width, width), h = Math.Min(r.Height, height);
        return new(Math.Clamp(r.X, 0, Math.Max(0, width - w)), Math.Clamp(r.Y, 0, Math.Max(0, height - h)), w, h);
    }
}

/// <summary>Which of Shaper's windows the player placed (Nexus 484, 1.4.1): kiln-shaper/ui-windows.txt beside Kiln's
/// ui-placement.json, one window id per line. Kiln remembers every rect a window had, Shaper's own layouts too, so at a game
/// start only this tells a place the player chose from the layout of the tool that was open last.</summary>
internal static class PanelPlacedFile
{
    internal const string Card = "card", Materials = "materials";

    internal static bool Has(string? text, string id) =>
        text is not null && text.Split('\n').Any(line => line.Trim() == id);

    internal static string Text(bool card, bool materials) => (card, materials) switch
    {
        (true, true) => "card\nmaterials\n",
        (true, false) => "card\n",
        (false, true) => "materials\n",
        _ => "",
    };
}
