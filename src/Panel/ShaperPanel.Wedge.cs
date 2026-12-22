using System.Globalization;
using Kiln;
using KilnShaper.Core.Ops;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Selections;

namespace KilnShaper.Panel;

/// <summary>The Wedge's card options (HTR and Wulfhram, 12-21): which side is low (Face me, or one of four), the slope (Free or
/// a preset angle), and the slope readout. "Face me" is resolved from the camera when the request is made: an area wedge when
/// its draft is made, an aimed one at the click (<see cref="WedgeFacingNow"/>), so the preview and Enter use the same side.</summary>
public sealed partial class ShaperPanel
{
    // "me" (the default) or a side's word (north, east, south, west); the angle in whole degrees, 0 = Free.
    private string wedgeFacing = WedgeOptions.Me;
    private int wedgeAngle = WedgeSlope.Free;
    private readonly WedgeReadout cardReadout = new(), stripReadout = new();

    /// <summary>The low side toward the viewer from the camera (null without one); tests replace it.</summary>
    internal Func<ShaperFace?> WedgeLook { get; init; } = CameraWedgeLook;

    /// <summary>Turns "Fit the marked area" on or off as its toggle does (tests).</summary>
    internal void FitMarkedArea(bool on) { lock (gate) useSelectionSize = on; }

    /// <summary>The card's facing ("me" or a side's word) and slope (0 = Free), for tests.</summary>
    internal (string Facing, int Angle) WedgeChoice { get { lock (gate) return (wedgeFacing, wedgeAngle); } }

    /// <summary>Sets the card's facing and slope as its pickers do (tests, and the R key while aimed).</summary>
    internal void SetWedge(string facing, int angle)
    {
        lock (gate)
        {
            if (!WedgeOptions.TryFacing(facing, out var low) || !WedgeSlope.Valid(angle)) return;
            string word = low is { } side ? ShaperText.Face(side) : WedgeOptions.Me;
            if (word == wedgeFacing && angle == wedgeAngle) return;
            wedgeFacing = word; wedgeAngle = angle;
            OptionsChanged();
        }
    }

    private static ShaperFace? CameraWedgeLook()
    {
        if (!Render.CameraAvailable) return null;
        var f = Render.Camera.Forward;
        return WedgeOptions.FromLook(f.X, f.Z);
    }

    private ShaperFace? SafeWedgeLook()
    {
        try { return PlanView.PlanViewClientFeature.Looking(session) is { } f ? WedgeOptions.FromLook(f.X, f.Z) : WedgeLook(); }
        catch (Exception e) when (e is not OutOfMemoryException) { return null; }
    }

    /// <summary>The side a facing word means now: the word's side, or for "me" the camera's (null: no camera, so the server
    /// decides from the player's aim).</summary>
    private ShaperFace? WedgeFacingNow(string? word) =>
        WedgeOptions.TryFacing(word, out var low) && low is { } side ? side : SafeWedgeLook();

    /// <summary>The Wedge's request keys. An area wedge resolves "me" now; an aimed one keeps "me" until its click.</summary>
    private void AddWedgeParameters(Dictionary<string, string> p, JobKind kind)
    {
        p[ShaperToolIds.Facing] = kind == JobKind.Area && WedgeFacingNow(wedgeFacing) is { } now ? ShaperText.Face(now) : wedgeFacing;
        p[ShaperToolIds.Angle] = wedgeAngle == WedgeSlope.Free ? WedgeOptions.FreeWord : wedgeAngle.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>An aimed wedge's parameters at its click: "me" becomes the side toward the camera now.</summary>
    private void ResolveWedgeAtClick(Dictionary<string, string> p)
    {
        if (WedgeOptions.TryFacing(p.GetValueOrDefault(ShaperToolIds.Facing), out var low) && low is null && SafeWedgeLook() is { } now)
            p[ShaperToolIds.Facing] = ShaperText.Face(now);
    }

    /// <summary>The strip's readout for an area wedge while it is being sized (no preview on screen); null for anything else.
    /// Made only when the area's size, the side or the slope changes.</summary>
    private string? WedgeAreaReadout()
    {
        if (VariantOf(job) is not { Op: "wedge" } v || KindOf(v) != JobKind.Area || session.Selection.Selection is not { } sel) return null;
        var low = WedgeFacingNow(wedgeFacing) ?? WedgeOperation.FallbackFacing;
        var b = sel.Bounds;
        string text = stripReadout.For(WedgeOptions.Run(low, b.SizeX, b.SizeZ), b.SizeY, wedgeAngle);
        return text.Length == 0 ? null : text;
    }

    /// <summary>The readout the card shows: the marked area's (Fit the marked area) or the aimed size's.</summary>
    private string WedgeCardReadout()
    {
        if (useSelectionSize)
        {
            if (session.Selection.Selection is not { } sel) return "";
            var low = WedgeFacingNow(wedgeFacing) ?? WedgeOperation.FallbackFacing;
            return cardReadout.For(WedgeOptions.Run(low, sel.Bounds.SizeX, sel.Bounds.SizeZ), sel.Bounds.SizeY, wedgeAngle);
        }
        return cardReadout.For(2 * radius + 1, height, wedgeAngle);
    }

    private static readonly string[] wedgeFacingIds = [WedgeOptions.Me, "north", "east", "south", "west"];
    // The pickers' ImGui ids and glyph names, made once (the card is drawn every frame).
    private static readonly string[] wedgeFacingTileIds = wedgeFacingIds.Select(id => "##wedge.facing." + id).ToArray(),
        wedgeFacingGlyphs = wedgeFacingIds.Select(id => "wedge." + id).ToArray(),
        wedgeAngleChipIds = WedgeSlope.Presets.Select(d => "wedge.angle." + d.ToString(CultureInfo.InvariantCulture)).ToArray();

    private static string WedgeFacingLabel(string id) => id switch
    {
        "north" => ShaperLocale.Get("panel.shapes.wedge_north"),
        "east" => ShaperLocale.Get("panel.shapes.wedge_east"),
        "south" => ShaperLocale.Get("panel.shapes.wedge_south"),
        "west" => ShaperLocale.Get("panel.shapes.wedge_west"),
        _ => ShaperLocale.Get("panel.shapes.wedge_face_me"),
    };

    private static string WedgeAngleLabel(int degrees) => degrees == WedgeSlope.Free
        ? ShaperLocale.Get("panel.shapes.wedge_free") : ShaperLocale.Get("panel.shapes.wedge_degrees", degrees);

    /// <summary>The Wedge's rows on the Shapes card: the low side as arrows (Face me first) with the picked one's name after them, the
    /// slope, and how steep it comes out.</summary>
    private void DrawWedgeOptions(UiDraw ui, UiKit k)
    {
        var c = ui.Cursor;
        float text = Client.ShaperTextScale.Of(k), size = Sz(k, CardBody.Text), side = k.U(CardBody.ButtonAt(text)), gap = k.U(CardBody.Gap);
        string label = ShaperLocale.Get("panel.shapes.wedge_low_side"), note = Numbered("wedge.note", default, static _ => ShaperLocale.Get("panel.shapes.wedge_low_side_note", ShaperLocale.Key("rotate")));
        float line = (side - k.LineHeight(GameTextStyle.UiControl, size)) / 2;
        k.Text(c.ScreenX, c.ScreenY + line, label, GameTextStyle.UiControl, size, UiToken.Sub);
        float x = c.ScreenX + k.U(WordsWidth(k, label, GameTextStyle.UiControl, size) + 10), right = c.ScreenX + c.AvailWidth;
        for (int i = 0; i < wedgeFacingIds.Length; i++, x += side + gap)
        {
            string id = wedgeFacingIds[i];
            var tile = FeelDraw.Tile(k, wedgeFacingTileIds[i], x, c.ScreenY, x + side, c.ScreenY + side, wedgeFacing == id);
            float inset = tile.Width * .16f;
            if (GlyphImage(wedgeFacingGlyphs[i], 255, 251, 236) is { } arrow) PanelLayout.Picture(ui, k, arrow, tile.X0 + inset, tile.Y0 + inset, tile.Width - 2 * inset);
            FeelDraw.TileFront(k, tile, badge: false); // so small a tile would lose its arrow under the check mark
            if (Pointed(k, tile.Item)) { k.Tip(x, c.ScreenY - k.U(24), WedgeFacingLabel(id), right); Hint(note); }
            if (tile.Clicked) SetWedge(id, wedgeAngle);
        }
        k.Text(x + k.U(4), c.ScreenY + line, k.Fit(WedgeFacingLabel(wedgeFacing), GameTextStyle.UiControl, size, Math.Max(1, right - x - k.U(4))), GameTextStyle.UiControl, size, UiToken.Ink);
        PanelLayout.Block(ui, k, c.ScreenX, c.ScreenY, right, c.ScreenY + side);

        var presets = WedgeSlope.Presets;
        var slopes = wedgeSlopes;
        for (int i = 0; i < slopes.Length; i++)
            slopes[i] = new(ChipLabel(WedgeAngleText(presets[i]), wedgeAngleChipIds[i]), wedgeAngle == presets[i],
                Hint: presets[i] == WedgeSlope.Free ? ShaperLocale.Get("panel.shapes.wedge_free_note") : ShaperLocale.Get("panel.shapes.wedge_angle_note"));
        int slope = ButtonRow(ui, k, "wedge.angle", slopes, ShaperLocale.Get("panel.shapes.wedge_slope"));
        if (slope >= 0) SetWedge(wedgeFacing, presets[slope]);
        // A typed angle that isn't a button (//wedge angle=20) still shows as itself.
        if (!presets.Contains(wedgeAngle)) Sentence(ui, k, WedgeAngleText(wedgeAngle));
        Sentence(ui, k, WedgeCardReadout());
    }

    private readonly RowButton[] wedgeSlopes = new RowButton[WedgeSlope.Presets.Count]; // filled anew on every draw

    // "45°", made once for each angle and language.
    private readonly Dictionary<(int Degrees, int Words), string> wedgeAngleTexts = [];
    private string WedgeAngleText(int degrees)
    {
        if (wedgeAngleTexts.TryGetValue((degrees, footerWords), out var kept)) return kept;
        if (wedgeAngleTexts.Count >= 64) wedgeAngleTexts.Clear();
        return wedgeAngleTexts[(degrees, footerWords)] = WedgeAngleLabel(degrees);
    }
}
