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

/// <summary>How the marked area's block grid is drawn this frame.</summary>
public enum BlockGridStyle
{
    /// <summary>Not drawn (switch off, covered by a card or menu, no play HUD, or out of range outside Shaper mode).</summary>
    Hidden,
    /// <summary>Level grid, gold middle lines and upright centre post only (building by hand outside Shaper mode, within 64 m).</summary>
    FloorOnly,
    /// <summary>Level grid, gold middle lines, centre post and far walls (while the area itself is shown).</summary>
    WithWalls,
}

/// <summary>One frame's display: the area's style, whether the tools' own targeting draws, and the block grid's style.</summary>
/// <param name="Area">How the area, its corners and points and the next corner's ghost draw.</param>
/// <param name="Targeting">Whether the tools' aim markers draw (brush footprint, aimed and paste ghosts).</param>
/// <param name="Grid">How the block grid draws inside the marked area.</param>
public readonly record struct SelectionFrame(SelectionStyle Area, bool Targeting, BlockGridStyle Grid = BlockGridStyle.Hidden);

/// <summary>When the selection and its block grid show in the world. Pure rules, read by <see cref="ShaperClient"/> every
/// frame: the area, its corners and points (a curve's, an outline's) and the ghost of the next corner show in Shaper mode, and
/// out of it only while the player holds the Shaper Wand (owner 2026-12-21: "the player has to be holding the wand", then "I
/// cannot see selections in shaper mode"). Leaving the mode without the wand shows none of the area outline, corners or label.
/// <para>When the player turns on the block grid switch, it draws with its far walls whenever the area itself is shown, and
/// stays as a building guide outside Shaper mode without the wand (level grid, gold middle lines and centre post only, no
/// walls) while the camera is within 64 m of the area. It hides for the same reasons as the area otherwise: a card that covers
/// it, a game menu or Kiln's menu, or no play HUD.</para>
/// <para>Tool targeting that is not the area (brush footprints, aimed and paste ghosts, the prop highlight, the crosshair) and
/// edit previews follow their own rules; Plan View draws its own overlay of the area and level grid while it is on.</para></summary>
public static class SelectionDisplay
{
    /// <summary>The style for this frame: bright in Shaper mode or with the wand in hand, else hidden (the card, a game menu or
    /// no play HUD hide it too: <c>PanelChrome.Outline</c>).</summary>
    public static SelectionStyle For(bool modeOn, bool wandHeld) => modeOn || wandHeld ? SelectionStyle.Bright : SelectionStyle.Hidden;

    /// <summary>This frame's whole rule: how the area shows (<see cref="For"/>, hidden while the card or a game menu is up or the
    /// play HUD is not), whether the tools' own targeting draws (under the same conditions, or a Shaper Brush in hand out of
    /// the mode with the play HUD up), and whether the block grid shows (with far walls while the area itself shows, else level
    /// grid, middle lines and post only while <paramref name="gridInRange"/> is true, hidden whenever a covering card, menu or
    /// absent play HUD hides the area). A card that is about the area leaves it to see behind it (<paramref name="cardCovers"/>
    /// false): the card has the mouse then, so nothing is aimed at and <paramref name="captured"/> says nothing of a menu.</summary>
    public static SelectionFrame Frame(bool modeOn, bool wandHeld, bool brushHeld, bool cardOpen, bool cardCovers, bool kilnMenu,
        bool captured, bool playHudShown, bool showBlockGrid = false, bool gridInRange = false)
    {
        bool hiddenByUi = (cardOpen && cardCovers) || kilnMenu || (captured && !cardOpen) || !playHudShown;
        var area = Panel.PanelChrome.Outline(For(modeOn, wandHeld), cardOpen && cardCovers, kilnMenu || captured && !cardOpen, playHudShown);
        bool targeting = area != SelectionStyle.Hidden && !cardOpen || (brushHeld && !modeOn && playHudShown);
        var grid = !showBlockGrid || hiddenByUi ? BlockGridStyle.Hidden
            : area != SelectionStyle.Hidden ? BlockGridStyle.WithWalls
            : gridInRange ? BlockGridStyle.FloorOnly
            : BlockGridStyle.Hidden;
        return new(area, targeting, grid);
    }

    /// <summary>A colour for a style: as it is when bright, clear when hidden.</summary>
    public static Color Tint(Color c, SelectionStyle style) => style == SelectionStyle.Bright ? c : new Color(c.R, c.G, c.B, 0);

    /// <summary>"12 × 4 × 9 cells", in the game's language (client).</summary>
    public static string Label(CellBox b) => b.Count == 1
        ? ShaperLocale.Get("ops.held.size_one", b.SizeX, b.SizeY, b.SizeZ)
        : ShaperLocale.Get("ops.held.size_other", b.SizeX, b.SizeY, b.SizeZ);
}
