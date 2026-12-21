using System.Globalization;
using System.Numerics;
using Kiln;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Selections;

namespace KilnShaper.Client;

/// <summary>The server's cell grid as the client knows it (from the welcome): world metres to cells and back.</summary>
/// <param name="CellSize">Metres per cell (0.5 on today's game).</param>
/// <param name="Origin">Cell (0,0,0)'s low corner in world metres.</param>
public readonly record struct ShaperGrid(double CellSize, WorldPosition Origin)
{
    /// <summary>The default grid until the server says otherwise: 0.5 m cells from the world's origin.</summary>
    public static ShaperGrid Default => new(0.5, default);

    /// <summary>The cell holding a world point.</summary>
    public CellPos CellOf(WorldPosition p) => new(Index(p.X, Origin.X), Index(p.Y, Origin.Y), Index(p.Z, Origin.Z));

    /// <summary>A cell's low corner.</summary>
    public WorldPosition CornerOf(CellPos c) =>
        new(Origin.X + c.X * CellSize, Origin.Y + c.Y * CellSize, Origin.Z + c.Z * CellSize);

    /// <summary>A cell's centre.</summary>
    public WorldPosition CenterOf(CellPos c) =>
        new(Origin.X + (c.X + 0.5) * CellSize, Origin.Y + (c.Y + 0.5) * CellSize, Origin.Z + (c.Z + 0.5) * CellSize);

    /// <summary>A box's low and high world corners.</summary>
    public (WorldPosition Min, WorldPosition Max) Corners(CellBox b) => (CornerOf(b.Min), CornerOf(b.End));

    private int Index(double v, double origin) =>
        (int)Math.Clamp(Math.Floor((v - origin) / CellSize), int.MinValue + 1, int.MaxValue - 1);
}

/// <summary>Where Shaper mode points: the crosshair's hit, else a point in the air along the camera ray.</summary>
public static class ShaperAim
{
    /// <summary>The nearest air-point distance in metres.</summary>
    public const double MinAirMetres = 2;

    /// <summary>The farthest air-point distance in metres.</summary>
    public const double MaxAirMetres = 64;

    /// <summary>The point <paramref name="metres"/> along the camera ray (clamped to 2–64 m).</summary>
    public static WorldPosition AirPoint(WorldPosition camera, Vector3 forward, double metres)
    {
        double d = Math.Clamp(metres, MinAirMetres, MaxAirMetres);
        var f = forward.LengthSquared() > 1e-12f ? Vector3.Normalize(forward) : Vector3.UnitZ;
        return new WorldPosition(camera.X + f.X * d, camera.Y + f.Y * d, camera.Z + f.Z * d);
    }

    /// <summary>The cell a hit points at: the hit cell, or with <paramref name="faceSide"/> the cell in front of the hit
    /// face (where a new block would go).</summary>
    public static CellPos HitCell(ShaperGrid grid, WorldPosition hit, Vector3? normal, bool faceSide)
    {
        if (faceSide && normal is { } n && n.LengthSquared() > 1e-6f)
        {
            var u = Vector3.Normalize(n);
            double step = grid.CellSize * 0.5 + 0.02;
            return grid.CellOf(new WorldPosition(hit.X + u.X * step, hit.Y + u.Y * step, hit.Z + u.Z * step));
        }
        return grid.CellOf(hit);
    }

    /// <summary>The farthest a brush ray's start moves forward from the camera, in metres.</summary>
    public const double MaxCameraSkipMetres = 16;

    /// <summary>Where a brush's view ray starts: on the view axis about at the character (the third-person camera's distance
    /// from what it looks at), like the game's own crosshair trace, so nothing between the camera and the character catches
    /// it and the camera's distance never moves the landing.</summary>
    public static WorldPosition BrushRayOrigin(WorldPosition camera, Vector3 forward, double cameraDistance)
    {
        double d = double.IsFinite(cameraDistance) ? Math.Clamp(cameraDistance, 0, MaxCameraSkipMetres) : 0;
        var f = forward.LengthSquared() > 1e-12f ? Vector3.Normalize(forward) : Vector3.UnitZ;
        return new WorldPosition(camera.X + f.X * d, camera.Y + f.Y * d, camera.Z + f.Z * d);
    }

    /// <summary>For a crosshair hit on the ground: the cell it met and the cell in front of that face. The game moves its
    /// point 1 cm into the surface or back toward the camera; a step along the normal settles both.</summary>
    public static (CellPos Solid, CellPos Outside) GroundCells(ShaperGrid grid, WorldPosition hit, Vector3 normal)
    {
        var u = normal.LengthSquared() > 1e-6f ? Vector3.Normalize(normal) : Vector3.UnitY;
        double inward = grid.CellSize * 0.25;
        var solid = grid.CellOf(new WorldPosition(hit.X - u.X * inward, hit.Y - u.Y * inward, hit.Z - u.Z * inward));
        return (solid, HitCell(grid, hit, u, faceSide: true));
    }

    /// <summary>The air distance after <paramref name="notches"/> of the wheel (one metre each; two beyond 16 m).</summary>
    public static double Wheel(double metres, int notches)
    {
        double d = metres;
        for (int i = 0; i < Math.Abs(notches); i++) d += Math.Sign(notches) * (d >= 16 ? 2 : 1);
        return Math.Clamp(d, MinAirMetres, MaxAirMetres);
    }
}

/// <summary>The HUD line's words.</summary>
public static class ShaperHud
{
    /// <summary>"Shaper · Box 4 × 3 × 2 cells (2 × 1.5 × 1 m) · 24 cells · Left click: corner 1 · Right click: corner 2".</summary>
    public static string Line(ShaperSelectionState selection, bool temporary, bool connected, bool canUse, ShaperGrid grid,
        double? airMetres, string? tool = null)
    {
        if (!connected) return "Shaper · waiting for the server";
        if (!canUse) return "Shaper · you can't use Kiln Shaper on this server";
        string what;
        if (selection.Selection is { } w)
        {
            var (mx, my, mz) = w.Bounds.Metres(grid.CellSize);
            what = string.Create(CultureInfo.InvariantCulture,
                $"{SelectionFactory.Describe(w.Shape)} {w.Bounds.SizeX} × {w.Bounds.SizeY} × {w.Bounds.SizeZ} cells ({M(mx)} × {M(my)} × {M(mz)} m) · {selection.Cells:N0} cells");
        }
        else if (selection.Pos1 is not null || selection.Pos2 is not null) what = "one corner set";
        else what = "nothing selected";
        string next = tool is not null ? $"{tool} · Esc: put it away"
            : selection.Pos1 is null ? "Left click: corner 1" : selection.Pos2 is null ? "Right click: corner 2"
            : "Left/right click: move a corner · Tab: panel";
        string air = airMetres is { } a ? string.Create(CultureInfo.InvariantCulture, $" · aim {a:0} m") : "";
        return $"Shaper · {what} · {next}{air}{(temporary ? " · Temporary" : "")}";
    }

    private static string M(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>Shaper mode's hint row (panel-fix, <see cref="ShaperHints"/>): what the buttons and keys do in a word or two
    /// (the armed tool's click, else the corners; Tab for the tools; Esc when it has a layer to peel), and the status apart:
    /// "Box 6 × 4 × 10 cells · aim 12 m · Temporary".</summary>
    public static ShaperHintRow ModeRow(ShaperSelectionState selection, bool temporary, bool connected, bool canUse, ShaperGrid grid,
        double? airMetres, IShaperTool? tool, EscapeStep esc, bool picking = false, bool pickerHeld = false, bool confirm = false,
        string? areaTool = null, Selections.AreaForm area = Selections.AreaForm.Box) =>
        ModeRow(selection, temporary, connected, canUse, grid, airMetres, tool, esc, picking, pickerHeld, confirm, areaTool, ShortcutMap.Default, area);

    internal static ShaperHintRow ModeRow(ShaperSelectionState selection, bool temporary, bool connected, bool canUse, ShaperGrid grid,
        double? airMetres, IShaperTool? tool, EscapeStep esc, bool picking, bool pickerHeld, bool confirm, string? areaTool, ShortcutMap keys,
        Selections.AreaForm area = Selections.AreaForm.Box)
    {
        if (picking)
        {
            var pickingHints = new List<ShaperHint>();
            if (pickerHeld && !keys["tools"].IsNone) pickingHints.Add(ShaperHint.Press(keys.Label("tools"), ShaperLocale.Get("hints.picker.release")));
            pickingHints.Add(ShaperHint.Left(ShaperLocale.Get("hints.picker.pick")));
            if (keys.CardKeys.Length > 0) pickingHints.Add(ShaperHint.Press(keys.CardKeys, ShaperLocale.Get("hints.picker.cards")));
            if (!keys["back"].IsNone) pickingHints.Add(ShaperHint.Press(keys.Label("back", "Esc"), ShaperLocale.Get("hints.picker.close")));
            return new(pickingHints, Priority: ShaperHints.ModePriority);
        }
        if (!connected) return new([], ShaperLocale.Get("hints.status.waiting"), ShaperHints.ModePriority);
        if (!canUse) return new([], ShaperLocale.Get("hints.status.no_access"), ShaperHints.ModePriority);
        var hints = new List<ShaperHint>();
        if (tool?.Hints is { Count: > 0 } own) hints.AddRange(own);
        else if (tool is not null) hints.Add(ShaperHint.Left(tool.RepeatPerSecond > 0 ? ShaperLocale.Get("hints.shape") : ShaperLocale.Get("hints.place")));
        else
        {
            // the two clicks for the chosen shape: corner 1 and 2, or a sphere's centre and edge
            var (left, right) = Selections.AreaGuide.Corners(area);
            hints.Add(ShaperHint.Left(left));
            hints.Add(ShaperHint.Right(right));
        }
        for (int i = hints.Count - 1; i >= 0; i--)
        {
            if (keys.Hint(hints[i]) is { } mapped) hints[i] = mapped;
            else hints.RemoveAt(i);
        }
        if (tool is Ops.BrushDabTool && !keys["sample"].IsNone && keys["sample"].VirtualKey <= 0x103)
            hints.Add(ShaperHint.Press(keys.Label("sample"), TerrainSampleText.HintLabel()));
        if (!keys["tools"].IsNone) hints.Add(ShaperHint.Press(keys.Label("tools"), ShaperLocale.Get("hints.tools")));
        if (!keys["settings"].IsNone) hints.Add(ShaperHint.Press(keys.Label("settings"), ShaperLocale.Get("hints.settings")));
        if (confirm && !keys["confirm"].IsNone) hints.Add(ShaperHint.Press(keys.Label("confirm"), ShaperLocale.Get("hints.make_change")));
        if (ShaperEscape.Short(esc) is { } next && !keys["back"].IsNone) hints.Add(ShaperHint.Press(keys.Label("back", "Esc"), next));
        string what = selection.Selection is { } w
            ? ShaperLocale.Get("hints.status.size", Selections.AreaGuide.Label(Selections.AreaGuide.ShapeOf(w)), w.Bounds.SizeX, w.Bounds.SizeY, w.Bounds.SizeZ)
            : selection.Pos1 is not null || selection.Pos2 is not null ? ShaperLocale.Get("hints.status.one_corner") : ShaperLocale.Get("hints.status.nothing");
        if ((tool?.Name ?? areaTool) is { } name) what = name + " · " + what;
        if (airMetres is { } a) what += " · " + ShaperLocale.Get("hints.status.aim", a);
        if (temporary) what += " · " + ShaperLocale.Get("hints.status.temporary");
        return new(hints, what, ShaperHints.ModePriority);
    }
}

/// <summary>The player's Kiln Shaper settings (<c>kiln-shaper-client.json</c>). The mode key is on Kiln's Keys page.</summary>
public sealed class ShaperClientSettings
{
    /// <summary>How far the aim point sits in the air when the crosshair hits nothing.</summary>
    [Comment("How far the aim point sits in the air when the crosshair hits nothing, in metres (the wheel changes it)."), Range(2, 64)]
    public double AirDistance { get; set; } = 8;

    /// <summary>Clicks pick the cell in front of the face you look at, instead of the cell you look at.</summary>
    [Comment("Clicks pick the cell in front of the face you look at (where a block would go), instead of the cell itself.")]
    public bool SnapToFace { get; set; }

    /// <summary>Shaper's own Text size in percent for the tool ring, the Shaper HUD and Shaper's cards: 80, 100, 120 or 140;
    /// 0 (the default) follows Kiln's Text size. Set on the Settings card (<see cref="ShaperTextScale"/>).</summary>
    [Comment("Text size for Kiln Shaper only (the tool ring, its labels and Shaper's cards): 80, 100, 120 or 140 percent. 0 follows Kiln's Text size."), Range(0, 140, 20)]
    public int TextSize { get; set; }

    /// <summary>Show the HUD line in Shaper mode.</summary>
    [Comment("Show the Shaper line at the bottom of the screen in Shaper mode.")]
    public bool ShowHud { get; set; } = true;

    /// <summary>side-panel: show the side panel in Shaper mode (the common ground tools, always on screen). On by default, so
    /// new players see it (Panel.SidePanelSettings).</summary>
    [Comment("Show the side panel in Shaper mode: the common ground tools and your blueprints, always on screen.")]
    public bool SidePanel { get; set; } = true;

    /// <summary>side-panel: the side panel docks to the screen's left edge instead of its right.</summary>
    [Comment("Dock the side panel to the left edge of the screen instead of the right.")]
    public bool SidePanelLeft { get; set; }

    /// <summary>side-panel: the side panel is folded to a small tab at the screen's edge.</summary>
    [Comment("The side panel is folded to a small tab at the edge of the screen (click the tab to open it again).")]
    public bool SidePanelFolded { get; set; }

    /// <summary>Show a see-through preview of what a held Shaper Brush would do where it lands (s5-holo draws it).</summary>
    [Comment("Show a see-through preview of what your Shaper Brush would do where you aim it.")]
    public bool ShowBrushHologram { get; set; } = true;

    /// <summary>The Shaper Brush's settings, kept across sessions (s3-brush; written by the game, not meant for editing).</summary>
    [Comment("Your Shaper Brush's settings, as //brush last set them. Kiln Shaper keeps this up to date; type //brush to change it.")]
    public string Brush { get; set; } = "";

    /// <summary>Projected faces drawn per frame when depth-tested world faces are unavailable.</summary>
    [Comment("Preview detail without see-through faces. Lower this if the game feels slower while a preview is showing."), Range(100, 10000)]
    public int FallbackFaceBudget { get; set; } = 2000;
}
