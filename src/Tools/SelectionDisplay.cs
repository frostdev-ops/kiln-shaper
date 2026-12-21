using System.Globalization;
using Kiln;
using KilnShaper.Client;

namespace KilnShaper.Tools;

/// <summary>How the selection's outline is drawn this frame.</summary>
public enum SelectionStyle
{
    /// <summary>Not drawn.</summary>
    Hidden,
    /// <summary>The Shaper Wand in hand: full colour, with the size label and the corners.</summary>
    Bright,
}

/// <summary>One frame's display: the area's style, and whether the tools' own targeting draws.</summary>
/// <param name="Area">How the area, its corners and points and the next corner's ghost draw.</param>
/// <param name="Targeting">Whether the tools' aim markers draw (brush footprint, aimed and paste ghosts).</param>
public readonly record struct SelectionFrame(SelectionStyle Area, bool Targeting);

/// <summary>When the selection shows in the world. Pure rules, read by <see cref="ShaperClient"/> every frame: the area, its
/// corners and points (a curve's, an outline's) and the ghost of the next corner show only while the player holds the Shaper
/// Wand (owner 2026-12-21). Shaper mode without the wand and leaving the mode show none of it. Tool targeting that is not the
/// area (brush footprints, aimed and paste ghosts, the prop highlight, the crosshair) and edit previews follow their own
/// rules; Plan View draws its own overlay of the area while it is on, so its corner picking is never blind.</summary>
public static class SelectionDisplay
{
    /// <summary>The style for this frame: bright with the wand in hand, else hidden (the card, a game menu or no play HUD hide
    /// it too: <c>PanelChrome.Outline</c>).</summary>
    public static SelectionStyle For(bool wandHeld) => wandHeld ? SelectionStyle.Bright : SelectionStyle.Hidden;

    /// <summary>This frame's whole rule: how the area shows (<see cref="For"/>, hidden while the card or a game menu is up or the
    /// play HUD is not), and whether the tools' own targeting draws (Shaper mode or the wand, under the same conditions; a
    /// Shaper Brush in hand out of the mode with the play HUD up).</summary>
    public static SelectionFrame Frame(bool modeOn, bool wandHeld, bool brushHeld, bool cardOpen, bool menuOpen, bool playHudShown)
    {
        var area = Panel.PanelChrome.Outline(For(wandHeld), cardOpen, menuOpen, playHudShown);
        var tools = Panel.PanelChrome.Outline(modeOn || wandHeld ? SelectionStyle.Bright : SelectionStyle.Hidden, cardOpen, menuOpen, playHudShown);
        return new(area, tools != SelectionStyle.Hidden || (brushHeld && !modeOn && playHudShown));
    }

    /// <summary>A colour for a style: as it is when bright, clear when hidden.</summary>
    public static Color Tint(Color c, SelectionStyle style) => style == SelectionStyle.Bright ? c : new Color(c.R, c.G, c.B, 0);

    /// <summary>"12 × 4 × 9 cells", in the game's language (client).</summary>
    public static string Label(CellBox b) => b.Count == 1
        ? ShaperLocale.Get("ops.held.size_one", b.SizeX, b.SizeY, b.SizeZ)
        : ShaperLocale.Get("ops.held.size_other", b.SizeX, b.SizeY, b.SizeZ);
}
