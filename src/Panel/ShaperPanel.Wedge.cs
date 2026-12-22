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

    /// <summary>The Wedge's pickers in the Shapes card: the low side as arrow tiles (Face me first), the slope as chips, the
    /// readout and how to sink it.</summary>
    private void DrawWedgeOptions(UiDraw ui, UiKit k)
    {
        ui.SectionDivider(ShaperLocale.Get("panel.shapes.wedge_low_side"));
        if (CompactCard)
        {
            int at = Math.Max(0, Array.IndexOf(wedgeFacingIds, wedgeFacing));
            if (TabCardControls.Pages(ui, k, "wedge.facing", wedgeFacingIds.Select(WedgeFacingLabel).ToArray(), ref at))
                SetWedge(wedgeFacingIds[at], wedgeAngle);
        }
        else
        {
            var c = ui.Cursor;
            float x0 = c.ScreenX, y0 = c.ScreenY, side = k.U(52), gap = k.U(8), label = k.U(20) * Client.ShaperTextScale.Grow(k);
            // Room for the widest side's name ("Face me", "나를 향해") under its tile, so none is cut at a bigger Text size.
            float widest = 0;
            for (int i = 0; i < wedgeFacingIds.Length; i++)
                widest = Math.Max(widest, k.Measure(WedgeFacingLabel(wedgeFacingIds[i]), GameTextStyle.UiControl, Sz(k, 14)).Width);
            float pitch = PanelLayout.TilePitch(side, gap, widest, c.AvailWidth), inset = (pitch - gap - side) / 2;
            int columns = Math.Max(1, (int)((c.AvailWidth + gap) / pitch));
            for (int i = 0; i < wedgeFacingIds.Length; i++)
            {
                string id = wedgeFacingIds[i];
                float x = x0 + i % columns * pitch + inset, y = y0 + i / columns * (side + label + gap);
                bool picked = wedgeFacing == id;
                var tile = FeelDraw.Tile(k, wedgeFacingTileIds[i], x, y, x + side, y + side, picked);
                if (GlyphImage(wedgeFacingGlyphs[i], 255, 251, 236) is { } arrow)
                    PanelLayout.Picture(ui, k, arrow, tile.X0 + k.U(10), tile.Y0 + k.U(10), tile.Width - k.U(20));
                FeelDraw.TileFront(k, tile);
                string name = WedgeFacingLabel(id);
                k.Text(x + side / 2, y + side + k.U(2), k.Fit(name, GameTextStyle.UiControl, Sz(k, 14), pitch), GameTextStyle.UiControl, Sz(k, 14),
                    picked ? UiToken.Gold : null, TextAlign.Center);
                if (Pointed(k, tile.Item)) Hint(name);
                if (tile.Clicked) SetWedge(id, wedgeAngle);
            }
            int rows = (wedgeFacingIds.Length + columns - 1) / columns;
            PanelLayout.Block(ui, k, x0, y0, x0 + Math.Min(c.AvailWidth, columns * pitch - gap), y0 + rows * (side + label + gap) - gap);
        }
        PanelLayout.Note(ui, ShaperLocale.Get("panel.shapes.wedge_low_side_note", ShaperLocale.Key("rotate")));

        ui.SectionDivider(ShaperLocale.Get("panel.shapes.wedge_slope"));
        var presets = WedgeSlope.Presets;
        if (CompactCard)
        {
            int at = 0;
            for (int i = 0; i < presets.Count; i++) if (presets[i] == wedgeAngle) at = i;
            if (TabCardControls.Pages(ui, k, "wedge.angle", presets.Select(WedgeAngleLabel).ToArray(), ref at)) SetWedge(wedgeFacing, presets[at]);
        }
        else
        {
            for (int i = 0; i < presets.Count; i++)
                if (Chip(ui, wedgeAngleChipIds[i], WedgeAngleLabel(presets[i]), wedgeAngle == presets[i], beside: i > 0)) SetWedge(wedgeFacing, presets[i]);
        }
        // A typed angle that isn't a chip (//wedge angle=20) still shows as itself.
        if (!presets.Contains(wedgeAngle)) PanelLayout.Note(ui, WedgeAngleLabel(wedgeAngle));
        PanelLayout.Note(ui, wedgeAngle == WedgeSlope.Free ? ShaperLocale.Get("panel.shapes.wedge_free_note") : ShaperLocale.Get("panel.shapes.wedge_angle_note"));
        if (WedgeCardReadout() is { Length: > 0 } readout) PanelLayout.Note(ui, readout);
        PanelLayout.Note(ui, ShaperLocale.Get("panel.shapes.wedge_sink_note", ShaperLocale.Get("panel.shapes.wedge_wheel", ShaperLocale.Key("height"))));
    }
}
