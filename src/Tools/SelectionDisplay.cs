using System.Globalization;
using Kiln;
using KilnShaper.Client;

namespace KilnShaper.Tools;

/// <summary>How the selection's outline is drawn this frame.</summary>
public enum SelectionStyle
{
    /// <summary>Not drawn.</summary>
    Hidden,
    /// <summary>Shaper mode or the Shaper Wand in hand: full colour, with the size label and the corners.</summary>
    Bright,
}

/// <summary>One frame's display: the area's style, whether the tools' own targeting draws, and whether the block grid does.</summary>
/// <param name="Area">How the area, its corners and points and the next corner's ghost draw.</param>
/// <param name="Targeting">Whether the tools' aim markers draw (brush footprint, aimed and paste ghosts).</param>
/// <param name="Grid">Whether the marked area's block grid draws (its walls only while the area itself does).</param>
public readonly record struct SelectionFrame(SelectionStyle Area, bool Targeting, bool Grid = false);

/// <summary>When the selection shows in the world. Pure rules, read by <see cref="ShaperClient"/> every frame: the area, its
/// corners and points (a curve's, an outline's) and the ghost of the next corner show in Shaper mode, and out of it only while
/// the player holds the Shaper Wand (owner 2026-12-21: "the player has to be holding the wand", then "I cannot see selections
/// in shaper mode"). Leaving the mode without the wand shows none of it. Only the block grid, a guide the player turned on, stays
/// then while the camera is within 64 m of the area: it is there to build by hand. Tool targeting that is not the area (brush
/// footprints, aimed and paste ghosts, the prop highlight, the crosshair) and edit previews follow their own rules; Plan View draws
/// its own overlay of the area while it is on, so its corner picking is never blind.</summary>
public static class SelectionDisplay
{
    /// <summary>The style for this frame: bright in Shaper mode or with the wand in hand, else hidden (the card, a game menu or
    /// no play HUD hide it too: <c>PanelChrome.Outline</c>).</summary>
    public static SelectionStyle For(bool modeOn, bool wandHeld) => modeOn || wandHeld ? SelectionStyle.Bright : SelectionStyle.Hidden;

    /// <summary>This frame's whole rule: how the area shows (<see cref="For"/>, hidden while the card or a game menu is up or the
    /// play HUD is not), whether the tools' own targeting draws (under the same conditions, or a Shaper Brush in hand out of the mode
    /// with the play HUD up), and whether the block grid does (<paramref name="grid"/>: it is on and there is an area for it; hidden
    /// with the area, but <paramref name="gridNear"/> it stays outside the mode). A card that is about the area leaves it to see
    /// behind it (<paramref name="cardCovers"/> false): the card has the mouse then, so nothing is aimed at and
    /// <paramref name="captured"/> says nothing of a menu.</summary>
    public static SelectionFrame Frame(bool modeOn, bool wandHeld, bool brushHeld, bool cardOpen, bool cardCovers, bool kilnMenu,
        bool captured, bool playHudShown, bool grid = false, bool gridNear = false)
    {
        bool open = Panel.PanelChrome.Outline(SelectionStyle.Bright, cardOpen && cardCovers, kilnMenu || captured && !cardOpen, playHudShown) != SelectionStyle.Hidden;
        var area = open ? For(modeOn, wandHeld) : SelectionStyle.Hidden;
        return new(area, area != SelectionStyle.Hidden && !cardOpen || (brushHeld && !modeOn && playHudShown),
            open && grid && (area != SelectionStyle.Hidden || gridNear));
    }

    /// <summary>A colour for a style: as it is when bright, clear when hidden.</summary>
    public static Color Tint(Color c, SelectionStyle style) => style == SelectionStyle.Bright ? c : new Color(c.R, c.G, c.B, 0);

    /// <summary>"12 × 4 × 9 cells", in the game's language (client).</summary>
    public static string Label(CellBox b) => b.Count == 1
        ? ShaperLocale.Get("ops.held.size_one", b.SizeX, b.SizeY, b.SizeZ)
        : ShaperLocale.Get("ops.held.size_other", b.SizeX, b.SizeY, b.SizeZ);
}
