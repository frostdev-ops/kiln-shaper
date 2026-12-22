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
/// knows). Pure: the panel hands it this frame's rect and the layout it would choose, both in pixels.
/// <para>The card is as tall as its content (<paramref name="fitsContent"/>, <see cref="ForCard"/>), so one the player only
/// moved keeps their place, its top left corner, and still takes each tool's size; one they resized is all theirs.</para></summary>
/// <param name="movedOnly">The player moved it and never resized it (<see cref="PanelPlacedFile.CardMoved"/>).</param>
internal sealed class PanelPlacement(PanelSpot first, bool playerPlaced = false, bool fitsContent = false, bool movedOnly = false)
{
    /// <summary>The card's placement, from what Shaper's file says about it.</summary>
    internal static PanelPlacement ForCard(PanelSpot first, string? placed) =>
        new(first, PanelPlacedFile.Has(placed, PanelPlacedFile.Card), fitsContent: true, PanelPlacedFile.Has(placed, PanelPlacedFile.CardMoved));

    /// <summary>Pixels: ImGui rounds a window's position, and Kiln's remembered placement is kept to half a pixel.</summary>
    private const float Slack = 2;

    private ShaperRect? ours;           // what Shaper last gave the window; null once the player moved or resized it
    private ShaperRect? tried;          // the layout Shaper last asked for: asked once, never every frame
    private (float X, float Y, bool Inside)? corner; // where the player moved the card, and whether they left it wholly on screen
    private ShaperRect? held;           // that card as it was drawn last
    private bool opened, settling;
    private (float W, float H, float S) display;

    /// <summary>Shaper still lays the window out (the player has not moved or resized it).</summary>
    internal bool Following => opened ? ours is not null : !playerPlaced;

    /// <summary>The player moved the window and left its size to Shaper (the card only).</summary>
    internal bool Moved => opened ? corner is not null : playerPlaced && fitsContent && movedOnly;

    /// <summary>Shaper gives the window its size: the player has not resized it.</summary>
    internal bool GivesSize => Following || Moved;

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
            if (ours is null && fitsContent && (movedOnly || FixedSize(drawn, scale))) Hold(drawn, width, height);
        }
        else if (newDisplay)
        {
            // Kiln placed it again for this display, or ImGui kept its pixels: not the player's doing
            tried = null;
            if (ours is not null) ours = drawn;
            else if (corner is not null) Hold(OnScreen(drawn, width, height), width, height);
        }
        if (playerHolds) { settling = false; return null; }
        if (settling)
        {
            // the frame after Shaper placed it: what Kiln drew (kept inside the display, ImGui's minimum size) is Shaper's
            settling = false;
            if (ours is not null) { ours = drawn; return null; }
            if (corner is not null) { held = drawn; return null; }
        }
        if (ours is { } o && !Near(drawn, o))
        {
            ours = null;
            if (fitsContent && SameSize(drawn, o)) Hold(drawn, width, height);
        }
        else if (corner is not null && held is { } h && !newDisplay && !Near(drawn, h))
        {
            if (SameSize(drawn, h)) Hold(drawn, width, height); // moved again
            else corner = null;                                 // resized: all theirs
        }
        // back at the window's options with nobody holding it: Kiln forgot its place ("Clear UI placement" in Shaper's settings,
        // since 0.2.0-dev.33.14). Shaper's again, and the layout it asked for before is gone with it.
        if (ours is null && Near(drawn, first.Pixels(width, height, scale))) { ours = drawn; tried = null; corner = null; }
        // exactly where Shaper would put it (the player never moved it, also before this game start): Shaper's to lay out
        if (ours is null && Near(drawn, wanted)) { ours = drawn; corner = null; }
        if (ours is not null)
        {
            if (Near(drawn, wanted) || tried is { } t && Near(t, wanted)) return null;
            ours = tried = wanted; settling = true;
            return wanted;
        }
        if (corner is { } at)
        {
            // their corner, the tool's size: a tall tool near the bottom edge goes up only while it needs to
            var theirs = new ShaperRect(at.X, at.Y, wanted.Width, wanted.Height);
            if (at.Inside) theirs = OnScreen(theirs, width, height);
            if (Near(drawn, theirs) || tried is { } t && Near(t, theirs)) return null;
            held = tried = theirs; settling = true;
            return theirs;
        }
        return newDisplay && !Inside(drawn, width, height) ? OnScreen(drawn, width, height) : null;
    }

    private void Hold(ShaperRect drawn, float width, float height)
    {
        corner = (drawn.X, drawn.Y, Inside(drawn, width, height));
        held = drawn;
        tried = null;
    }

    private static bool Near(ShaperRect a, ShaperRect b) =>
        MathF.Abs(a.X - b.X) <= Slack && MathF.Abs(a.Y - b.Y) <= Slack && SameSize(a, b);

    private static bool SameSize(ShaperRect a, ShaperRect b) =>
        MathF.Abs(a.Width - b.Width) <= Slack && MathF.Abs(a.Height - b.Height) <= Slack;

    /// <summary>One of the sizes the cards had up to 1.7: Shaper's file from then says only that the player placed the card, and
    /// this size says they never resized it.</summary>
    private static bool FixedSize(ShaperRect r, float scale)
    {
        float s = SafeScale(scale);
        return FixedWidths.Any(w => MathF.Abs(r.Width - w * s) <= Slack) && FixedHeights.Any(h => MathF.Abs(r.Height - h * s) <= Slack);
    }
    private static readonly float[] FixedWidths = [488, 640, 900, 940], FixedHeights = [440, 560, 576];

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
    /// <summary>Beside <see cref="Card"/>: the player moved the card and never resized it. Older versions read only the other.</summary>
    internal const string CardMoved = "card-moved";

    internal static bool Has(string? text, string id) =>
        text is not null && text.Split('\n').Any(line => line.Trim() == id);

    /// <param name="cardMoved">The player moved the card and left its size to Shaper.</param>
    internal static string Text(bool card, bool materials, bool cardMoved = false) =>
        (card ? Card + "\n" : "") + (card && cardMoved ? CardMoved + "\n" : "") + (materials ? Materials + "\n" : "");
}
