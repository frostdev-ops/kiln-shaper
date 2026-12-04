using Kiln;

namespace KilnShaper.Panel;

/// <summary>The glance card: with the panel closed in Shaper mode, a look-only card under the minimap (right 72, top 398,
/// width 452 at 1920 × 1080) with the tool, its material(s), the area, what Enter will do and Esc · Drop. Drawn on the play
/// HUD layer, so the game's menus hide it.</summary>
public sealed partial class ShaperPanel
{
    private bool showTips = true;

    private void DrawGlance(RenderDraw d, float width, float height)
    {
        var v = VariantOf(job);
        if (v is null && armedTool is null) return;
        float u = UiGameLook.Available ? UiGameLook.Scale.Scale : Math.Min(width / 1920f, height / 1080f);
        if (u <= 0) return;
        float w = 452 * u, x1 = width - 72 * u, x0 = x1 - w, y0 = 398 * u, pad = 16 * u;
        var line = v is not null ? EnterLineFor(v) : new PanelEnterLine("Left click where you aim", "", true);
        var s = session.Selection;
        bool area = v is not null && KindOf(v) == JobKind.Area;
        string? tip = !showTips ? null : (v?.Kind, armedTool) switch
        {
            (JobKind.Brush, _) or (null, Ops.BrushDabTool) => "Shift + wheel: size · Alt + wheel: strength.",
            (JobKind.Aimed, _) or (null, not null) => "R turns it, M mirrors it, Q + wheel moves it up or down.",
            _ when area && State.Phase == PreviewPhase.Ready => "Look at a side and turn the wheel to grow or shrink the area.",
            _ when area && job is not null => "Ctrl + wheel switches between " + job.Title.ToLowerInvariant() + " tools.",
            _ => null,
        };
        float h = 112 * u + (area ? 28 * u : 0) + (tip is null ? 0 : 40 * u);
        d.FillRect(x0, y0, x1, y0 + h, Slate);
        d.Rect(x0, y0, x1, y0 + h, Edge, 0, 1.5f * u);
        float y = y0 + pad;
        if (GlyphImage(job?.Icon ?? "wand", 255, 255, 255) is { } icon)
        {
            d.Rect(x0 + pad, y, x0 + pad + 44 * u, y + 44 * u, Edge, 0, 1 * u);
            d.Image(icon, x0 + pad + 8 * u, y + 8 * u, x0 + pad + 36 * u, y + 36 * u, Ink);
        }
        float tx = x0 + pad + 58 * u;
        d.GameText(tx, y, (job?.Caption ?? "Kiln Shaper").ToUpperInvariant(), GameTextStyle.UiCaption, 12, TextAlign.Left);
        d.GameText(tx, y + 14 * u, Fit(armedTool?.Name ?? v?.Label ?? "", 24), GameTextStyle.UiSubsection, 22, TextAlign.Left);
        DrawGlanceMaterials(d, u, x1 - pad, y);
        y += 56 * u;
        if (area)
        {
            string size = s.Selection is { } sel ? $"{sel.Bounds.SizeX} × {sel.Bounds.SizeY} × {sel.Bounds.SizeZ} cells" : "No area marked";
            string metres = s.Selection is { } m && cellSize > 0 ? $"   {m.Bounds.SizeX * cellSize:0.#} × {m.Bounds.SizeY * cellSize:0.#} × {m.Bounds.SizeZ * cellSize:0.#} m" : "";
            d.Text(x0 + pad, y, size + metres, Ink, 16 * u, TextAlign.Left);
            y += 28 * u;
        }
        d.Rule(x0 + pad, x1 - pad, y - 6 * u, u);
        Keycap(d, x0 + pad, y, "ENTER", u);
        bool ready = State.Phase == PreviewPhase.Ready;
        string enter = line.Ready ? line.Text : line.Reason;
        d.Text(x0 + pad + 64 * u, y + 2 * u, Fit(enter, 30) + (ready ? "  ◆" : ""), line.Ready ? (ready ? Good : Ink) : Warm, 16 * u, TextAlign.Left);
        if (HasPreview || armedTool is not null)
        {
            Keycap(d, x1 - pad - 92 * u, y, "ESC", u);
            d.Text(x1 - pad - 50 * u, y + 2 * u, armedTool is not null && !HasPreview ? "Put away" : "Drop", Sub, 15 * u, TextAlign.Left);
        }
        if (tip is null) return;
        y += 36 * u;
        d.Rule(x0 + pad, x1 - pad, y - 6 * u, u);
        d.Text(x0 + pad, y, Fit(tip, 58), Sub, 14 * u, TextAlign.Left);
    }

    private void DrawGlanceMaterials(RenderDraw d, float u, float right, float y)
    {
        if (VariantOf(job) is not { } v || !v.NeedsMaterial && v.Op is not ("replace" or "tapestry")) return;
        var into = Materials.Choices.FirstOrDefault(c => c.Material == material);
        var from = v.Op is "replace" or "tapestry" || v.Op == "brush" && v.Value == "replace" ? Materials.Choices.FirstOrDefault(c => c.Material == fromMaterial) : null;
        float side = 40 * u, x = right - side;
        if (into is not null) { d.FillRect(x, y, x + side, y + side, SlateDark); if (Ui.ItemImage(into.Icon) is { } icon) d.ImageTrimmed(icon, x + 3 * u, y + 3 * u, x + side - 3 * u, y + side - 3 * u, null); }
        if (from is null) return;
        d.Arrow(new(x - 8 * u, y + side / 2), 0, 10 * u, Ink);
        x -= side + 24 * u;
        d.FillRect(x, y, x + side, y + side, SlateDark);
        if (Ui.ItemImage(from.Icon) is { } fromIcon) d.ImageTrimmed(fromIcon, x + 3 * u, y + 3 * u, x + side - 3 * u, y + side - 3 * u, null);
    }

    private static void Keycap(RenderDraw d, float x, float y, string key, float u)
    {
        float w = (key.Length * 9 + 14) * u;
        d.FillRect(x, y, x + w, y + 24 * u, Cream, 3 * u);
        d.Text(x + w / 2, y + 4 * u, key, DarkInk, 13 * u, TextAlign.Center);
    }

    private static string Fit(string text, int max) => text.Length <= max ? text : text[..(max - 1)].TrimEnd() + "…";
}

internal static class RenderDrawRule
{
    public static void Rule(this RenderDraw d, float x0, float x1, float y, float u) => d.Line(x0, y, x1, y, new Color(90, 92, 112, 255), Math.Max(1, u));
}
