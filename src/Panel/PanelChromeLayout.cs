namespace KilnShaper.Panel;

/// <summary>Window rectangles in screen pixels. Unlike the ring's art, reading surfaces must not be fitted with one
/// scale while their fonts and widgets keep another. Limit the viewport, not the font; long bodies can scroll.</summary>
internal static class PanelChromeLayout
{
    /// <summary>The gap between the card and the material picker, and the least margin to the screen's edge, in pixels.</summary>
    internal const float Gap = 24;

    /// <summary>The card's margin to the screen's edge in UI units, where the screen has room for it.</summary>
    internal const float SideMargin = 96;

    /// <summary>How far Kiln's status box at the top right reaches from the screen's edge, with a gap, in HUD units (its lower end:
    /// <see cref="ShaperPanel.TopRightHudBottom"/>).</summary>
    internal const float StatusBox = 272 + 8;

    /// <summary>The card and the material picker in their own place: at the side across from the side panel
    /// (<paramref name="dock"/>: the panel's edge), so the change in the middle of the screen stays in view, tops lined up, the
    /// picker on the card's inner side. A card taller than <see cref="FreeHeight"/> is cut to it (its body scrolls).</summary>
    internal static (ShaperRect Card, ShaperRect Flyout) Options(float width, float height, float scale,
        float cardWidth, float cardHeight, bool flyout, SideDock dock = SideDock.Right)
    {
        float u = Unit(scale), available = Math.Max(1, width - 2 * Gap);
        var (top, bottom) = FreeHeight(width, height, scale, cardWidth);
        float maxHeight = Math.Max(1, bottom - top);
        float cw = Math.Min(cardWidth * u, available), fw = flyout ? 476 * u : 0;
        if (flyout && cw + fw + Gap > available)
        {
            float fraction = (available - Gap) / (cw + fw);
            cw *= fraction; fw *= fraction;
        }
        // The usual margin, less for a wide card (it stays clear of the crosshair) and beside the picker.
        float margin = Math.Min(SideMargin * u, width / 2 - Gap - cw);
        if (flyout) margin = Math.Min(margin, width - Gap - cw - Gap - fw);
        margin = Math.Clamp(margin, Math.Min(Gap, Math.Max(0, (width - cw) / 2)), Math.Max(Gap, SideMargin * u));
        // On the right it stands beside Kiln's status box, where that leaves the crosshair (and the picker) their room.
        float clear = StatusBox * new ShaperUiLayout(width, height, scale).HudUnit;
        if (dock == SideDock.Left && clear <= width / 2 - Gap - cw && (!flyout || clear <= width - Gap - cw - Gap - fw)) margin = Math.Max(margin, clear);
        ShaperRect Place(float fromEdge, float w, float h) => new(dock == SideDock.Right ? fromEdge : width - fromEdge - w, top, w, h);
        var card = Place(margin, cw, Math.Min(cardHeight * u, maxHeight));
        return (card, flyout ? Place(margin + cw + Gap, fw, Math.Min(520 * u, maxHeight)) : default);
    }

    /// <summary>The rows a card may use, in pixels: from 14 % of the screen (a wide card, which reaches under the mode badge:
    /// from under its toast) down to the row of key hints, both as tall as they get at Shaper's largest Text size, so the card
    /// keeps its place when the player changes it. A very short screen gives the card all but its edges.</summary>
    internal static (float Top, float Bottom) FreeHeight(float width, float height, float scale, float cardWidth)
    {
        if (height / Unit(scale) < 600) return (Math.Min(72, height * .2f), Math.Max(height * .8f, height - 48));
        const float largest = Client.ShaperTextScale.Max;
        float hud = new ShaperUiLayout(width, height, scale).HudUnit;
        float top = Math.Max(72, height * .14f);
        if (cardWidth > 488) top = Math.Max(top, (Client.ShaperModeHud.ToastBottom(largest) + 8) * hud);
        return (top, height - (Client.ShaperHintBoard.RowFromBottom + Client.ShaperHintBoard.RowHeight * largest / 2 + 8) * hud);
    }

    /// <summary>The material picker beside a card wherever the player put it: on the side with more room, tops lined up, else on
    /// the other side, else on the roomier side kept on screen.</summary>
    internal static ShaperRect FlyoutBeside(ShaperRect card, float width, float height, float scale)
    {
        float u = Unit(scale);
        float w = Math.Min(476 * u, Math.Max(1, width)), h = Math.Min(520 * u, Math.Max(1, height));
        float left = card.X - Gap - w, right = card.Right + Gap;
        bool roomRight = width - card.Right >= card.X, fitsRight = right + w <= width, fitsLeft = left >= 0;
        float x = fitsRight && (roomRight || !fitsLeft) ? right : fitsLeft ? left : roomRight ? width - w : 0;
        return new(Math.Clamp(x, 0, Math.Max(0, width - w)), Math.Clamp(card.Y, 0, Math.Max(0, height - h)), w, h);
    }

    /// <summary>The room kept for the world tools beside the ring; <see cref="WorldTools"/> is the box drawn in it.
    /// <paramref name="scale"/>: the display's or the game look's, whichever is larger (Kiln draws the box's buttons at the second).</summary>
    internal static ShaperRect Navigation(float width, float height, float scale)
    {
        // Reserve the largest possible ring envelope, so a game-scale change cannot put it over these buttons.
        var envelope = ShaperUiLayout.RingEnvelope(width, height, Math.Min(width / 1200, height / 1080));
        float right = envelope.X - 24, w = Math.Min(Math.Max(190, 220 * Unit(scale)), right - 24);
        float h = Math.Min(360 * Unit(scale), height * .6f);
        return new(right - w, envelope.Y + (envelope.Height - h) / 2, w, h);
    }

    /// <summary>Between the world tools' box and what is in it, in units.</summary>
    internal const float WorldToolsPad = 14;

    /// <summary>The world tools' caption, in units at Text size 100 %.</summary>
    internal const float WorldToolsCaption = 13;

    /// <summary>The box of the world tools: as tall as its caption and its <paramref name="entries"/> buttons, in the middle of
    /// <see cref="Navigation"/>'s room, so nothing in it scrolls.</summary>
    /// <param name="scale">The display's scale.</param>
    /// <param name="unit">Pixels per unit of the buttons: the game look's scale.</param>
    internal static (ShaperRect Box, ShaperRect Buttons) WorldTools(float width, float height, float scale, float unit, float text, int entries)
    {
        unit = Unit(unit);
        var room = Navigation(width, height, Math.Max(Unit(scale), unit));
        float pad = WorldToolsPad * unit, top = pad + (WorldToolsCaption * text * BlueprintText.LineEm + CardRowRules.RowGapUnits) * unit;
        // each button with the space under it: the last one's lies in the box's lower edge
        float buttons = MathF.Ceiling(entries * (CardRowRules.RowHeight(text) + CardRowRules.RowGapUnits) * unit) + 1;
        float h = Math.Min(room.Height, top + buttons + pad - CardRowRules.RowGapUnits * unit);
        ShaperRect box = new(room.X, room.Y + (room.Height - h) / 2, room.Width, h);
        return (box, new(box.X + pad, box.Y + top, box.Width - 2 * pad, Math.Min(buttons, h - top)));
    }

    /// <summary>Too little height for the whole card (a big Kiln size on a small screen): one-line header, menus for rows of
    /// buttons. At 1920 × 1080 a card has about 710 units, at Kiln's size 1.5 about 455.</summary>
    internal static bool Compact(float availableHeight, float scale) => availableHeight / Unit(scale) < 450;

    private static float Unit(float scale) => float.IsFinite(scale) && scale > 0 ? scale : 1;
}
