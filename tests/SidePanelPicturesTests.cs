using System.Globalization;
using System.Text;
using KilnShaper.Client;
using KilnShaper.Panel;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>Opt-in pictures of the side panel drawn from the real layout code (SidePanelLayout, ShaperUiLayout,
/// PanelChromeLayout) with Liberation Sans standing in for the game's font (RingTextFont). Not a game screenshot. The tool icons
/// are Shaper's own art (PanelArt, the ring's icons, drawn as the panel draws them); the material tiles are flat colours, as
/// their pictures are the game's item icons, which only the game can load. Set SHAPER_SIDE_PICTURES to a directory (relative: under the checkout) to write SVGs;
/// never commit the output.</summary>
public sealed class SidePanelPicturesTests
{
    private static (float, float) M(string text, float size) => RingTextFont.Measure(text, size);
    private static string N(float n) => n.ToString("0.##", CultureInfo.InvariantCulture);
    private static string X(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");

    private sealed record Scene(string File, string Caption, SideTab Tab, SideTool Tool, bool Folded = false, bool Card = false,
        SideDock Dock = SideDock.Right, bool Blueprints = false);

    private static readonly string[] BlueprintNames = ["My hill", "Gatehouse with stairs", "Bridge", "Watchtower", "Garden walls", "Hut"];

    [Fact]
    public void Export_side_panel_pictures_when_requested()
    {
        if (Environment.GetEnvironmentVariable("SHAPER_SIDE_PICTURES") is not { Length: > 0 } output) return;
        if (!Path.IsPathRooted(output)) output = Path.Combine(TuningTests.FindRoot(), output);
        Directory.CreateDirectory(output);
        string other = ShaperJobs.ById("fill")!.Variants[0].Label ?? ShaperJobs.ById("fill")!.Title;
        Scene[] scenes =
        [
            new("raise", "Terrain tab, Raise picked", SideTab.Terrain, new(false, 0, false)),
            new("paint", "Terrain tab, Paint picked (materials)", SideTab.Terrain, new(false, 4, false)),
            new("other-tool", $"Terrain tab while another tool ({other}) is in hand", SideTab.Terrain, new(false, -1, true)),
            new("area", "Terrain tab, Area: Level area picked", SideTab.Terrain, new(true, 1, false)),
            new("blueprints", "Blueprints tab", SideTab.Blueprints, SideTool.None, Blueprints: true),
            new("blueprints-empty", "Blueprints tab, nothing saved yet", SideTab.Blueprints, SideTool.None),
            new("folded", "Folded to its edge tab", SideTab.Terrain, new(false, 0, false), Folded: true),
            new("beside-card", "Beside an open Ground card (clickable)", SideTab.Terrain, new(false, 4, false), Card: true),
            new("left-dock", "Docked left, Raise picked", SideTab.Terrain, new(false, 0, false), Dock: SideDock.Left),
        ];
        (float W, float H, float Ts)[] screens = [(1920, 1080, 1f), (1920, 1080, 1.4f), (1280, 720, 1.4f)];
        var index = new StringBuilder("# Side panel pictures\n\nDrawn from the real layout code (SidePanelLayout), not game screenshots.\n\n");
        foreach (var s in scenes)
        foreach (var (w, h, ts) in screens)
        {
            string name = $"{s.File}-{N(w)}x{N(h)}-text{N(ts * 100)}";
            string caption = $"Side panel: {s.Caption} · Text size {N(ts * 100)} % · {N(w)}×{N(h)} · real layout code, not a game screenshot";
            File.WriteAllText(Path.Combine(output, name + ".svg"), Render(s, w, h, ts, other, caption));
            index.Append(CultureInfo.InvariantCulture, $"- {name}.png — {caption}\n");
        }
        File.WriteAllText(Path.Combine(output, "INDEX.md"), index.ToString());
    }

    private static string Render(Scene s, float w, float h, float ts, string other, string caption)
    {
        float scale = Math.Min(w / 1920f, h / 1080f);
        var words = SideWords.Read("F2");
        string[] names = s.Blueprints ? BlueprintNames : [];
        var input = new SideLayoutInput(w, h, scale, ts, s.Dock, s.Folded, s.Tab, s.Tool, s.Card, 8, names.Length, 1);
        string? otherLine = s.Tool.Other ? ShaperLocale.Get("side_panel.other_tool", other) : null;
        var l = SidePanelLayout.Build(input, words, names, otherLine, M);
        var hud = new ShaperUiLayout(w, h, scale, ShaperTextScale.Of(ts));
        var svg = new StringBuilder();
        svg.Append(CultureInfo.InvariantCulture, $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{N(w)}\" height=\"{N(h)}\" viewBox=\"0 0 {N(w)} {N(h)}\" font-family=\"Liberation Sans, Arial, sans-serif\">\n");
        svg.Append("<defs><linearGradient id=\"sky\" x1=\"0\" y1=\"0\" x2=\"0\" y2=\"1\"><stop offset=\"0\" stop-color=\"#5b6f7c\"/><stop offset=\".55\" stop-color=\"#7d8a6a\"/><stop offset=\"1\" stop-color=\"#4a4a35\"/></linearGradient></defs>\n");
        svg.Append(CultureInfo.InvariantCulture, $"<rect width=\"{N(w)}\" height=\"{N(h)}\" fill=\"url(#sky)\"/>\n");

        // Shaper's own HUD around the panel: the mode badge, the ring (or a card), the tool strip and the hint row.
        float hu = hud.HudUnit;
        var badge = hud.BadgeZone;
        float bw = 220 * hu, bh = 34 * hu;
        Box(svg, badge.X + (badge.Width - bw) / 2, badge.Y + 6 * hu, bw, bh, "#1d1a14", .85f, "#c9a75a", 6 * hu);
        Label(svg, "SHAPER MODE", badge.X + badge.Width / 2, badge.Y + 6 * hu + bh / 2 + 5 * hu, 15 * hu, "#f2d28a", true);
        if (s.Card)
        {
            var c = PanelChromeLayout.Options(w, h, scale, 488, 576, false).Card;
            Box(svg, c.X, c.Y, c.Width, c.Height, "#1d1a14", .92f, "#8b7a55", 8 * scale);
            Label(svg, "Ground card", c.X + 18 * scale, c.Y + 32 * scale, 20 * scale, "#f2d28a");
            Label(svg, "(Shaper's card, open: the pointer is free)", c.X + 18 * scale, c.Y + 58 * scale, 14 * scale, "#bfb5a0");
        }
        else
        {
            var r = hud.Menu;
            float cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2, outer = r.Width / 2 * .78f, inner = r.Width / 2 * .34f;
            svg.Append(CultureInfo.InvariantCulture, $"<circle cx=\"{N(cx)}\" cy=\"{N(cy)}\" r=\"{N((outer + inner) / 2)}\" fill=\"none\" stroke=\"#1d1a14\" stroke-opacity=\".35\" stroke-width=\"{N(outer - inner)}\"/>\n");
            svg.Append(CultureInfo.InvariantCulture, $"<rect x=\"{N(r.X)}\" y=\"{N(r.Y)}\" width=\"{N(r.Width)}\" height=\"{N(r.Height)}\" fill=\"none\" stroke=\"#ffffff\" stroke-opacity=\".35\" stroke-dasharray=\"6 6\"/>\n");
            Label(svg, "tool ring's space (Tab)", cx, cy + 5 * hu, 16 * hu, "#ffffff", true, .7f);
        }
        var strip = hud.Strip;
        Box(svg, strip.X, strip.Y, strip.Width, strip.Height, "#1d1a14", .75f, "#8b7a55", 6 * hu);
        Label(svg, "tool strip", strip.X + strip.Width / 2, strip.Y + strip.Height / 2 + 5 * hu, 14 * hu, "#bfb5a0", true);
        var hint = hud.Hint;
        Label(svg, "hint row: Hold left click on the ground · Tab: tools · G: cards", hint.X + hint.Width / 2, hint.Y + hint.Height / 2 + 5 * hu, 14 * hu, "#ffffff", true, .8f);

        DrawPanel(svg, l);
        Label(svg, caption, 12 * scale, h - 10 * scale, 14 * scale, "#ffffff", false, .95f);
        svg.Append("</svg>\n");
        return svg.ToString();
    }

    private static void DrawPanel(StringBuilder svg, SidePanelLayout l)
    {
        var w = l.Window;
        float u = l.Unit;
        Box(svg, w.X, w.Y, w.Width, w.Height, "#17140f", .9f, "#8b7a55", 6 * u);
        const string ink = "#efe6d2", sub = "#bfb5a0", gold = "#f2d28a";
        if (l.Input.Folded)
        {
            Icon(svg, l.TabIcon.X, l.TabIcon.Y, l.TabIcon.Width, "ground");
            Lines(svg, l.TabLabel, l.SmallSize, ink);
            return;
        }
        foreach (var (t, i) in l.Tabs.Select((t, i) => (t, i)))
        {
            bool on = (int)l.Input.Tab == i;
            Box(svg, t.Box.X, t.Box.Y, t.Box.Width, t.Box.Height, on ? "#3a301c" : "#231f17", 1, on ? "#c9a75a" : "#4a4030", 4 * u);
            Lines(svg, t.Lines, l.TitleSize, on ? gold : ink, 0, 4 * u);
        }
        var f = l.FoldButton;
        Box(svg, f.X, f.Y, f.Width, f.Height, "#231f17", 1, "#4a4030", 4 * u);
        float fx = f.X + f.Width / 2, fy = f.Y + f.Height / 2, fs = f.Width * .18f, dir = l.Input.Dock == SideDock.Right ? 1 : -1;
        svg.Append(CultureInfo.InvariantCulture, $"<polyline points=\"{N(fx - fs * dir)},{N(fy - fs * 1.4f)} {N(fx + fs * dir)},{N(fy)} {N(fx - fs * dir)},{N(fy + fs * 1.4f)}\" fill=\"none\" stroke=\"{ink}\" stroke-width=\"{N(Math.Max(1.5f, 2 * u))}\"/>\n");

        float ox = l.Body.X, oy = l.Body.Y;
        svg.Append(CultureInfo.InvariantCulture, $"<clipPath id=\"body\"><rect x=\"{N(l.Body.X)}\" y=\"{N(l.Body.Y)}\" width=\"{N(l.Body.Width)}\" height=\"{N(l.Body.Height)}\"/></clipPath><g clip-path=\"url(#body)\">\n");
        foreach (var (b, i) in l.Switch.Select((b, i) => (b, i)))
        {
            bool on = l.Input.Tool.Picked && l.Input.Tool.Area == (i == 1);
            Box(svg, ox + b.Box.X, oy + b.Box.Y, b.Box.Width, b.Box.Height, on ? "#3a301c" : "#231f17", 1, on ? "#c9a75a" : "#4a4030", 10 * u);
            Lines(svg, b.Lines, l.SmallSize, on ? gold : ink, ox, oy);
        }
        Lines(svg, l.OtherNote, l.TextSize, gold, ox, oy);
        foreach (var (b, i) in l.Tools.Select((b, i) => (b, i)))
        {
            bool on = l.Input.Tool.Picked && l.Input.Tool.Index == i;
            Box(svg, ox + b.Box.X, oy + b.Box.Y, b.Box.Width, b.Box.Height, on ? "#3a301c" : "#231f17", 1, on ? "#c9a75a" : "#4a4030", 4 * u);
            Icon(svg, ox + b.Box.X + (b.Box.Width - l.ToolIcon) / 2, oy + b.Box.Y + 6 * u, l.ToolIcon,
                ShaperJobs.ById("ground")!.Group(l.Input.Tool.Area ? "area" : "")[i].Icon);
            Lines(svg, b.Lines, l.SmallSize, on ? gold : ink, ox, oy);
        }
        Lines(svg, l.AreaNote, l.TextSize, sub, ox, oy);
        int[] values = [12, 60, 4, 3];
        foreach (var (n, i) in l.Numbers.Select((n, i) => (n, i)))
        {
            Lines(svg, n.Label, l.TextSize, ink, ox, oy);
            foreach (var (r, sign) in new[] { (n.Less, "−"), (n.More, "+") })
            {
                Box(svg, ox + r.X, oy + r.Y, r.Width, r.Height, "#231f17", 1, "#4a4030", 4 * u);
                Label(svg, sign, ox + r.X + r.Width / 2, oy + r.Y + r.Height / 2 + l.TextSize * .35f, l.TextSize * 1.1f, ink, true);
            }
            var s = n.Slider;
            Box(svg, ox + s.X, oy + s.Y, s.Width, s.Height, "#0f0d0a", 1, "#4a4030", 3 * u);
            float fill = s.Width * (n.Key == "strength" ? .6f : .3f);
            Box(svg, ox + s.X, oy + s.Y, fill, s.Height, "#6b5a32", .8f, "none", 3 * u);
            Label(svg, values[Math.Min(i, values.Length - 1)].ToString(CultureInfo.InvariantCulture), ox + s.X + s.Width / 2, oy + s.Y + s.Height / 2 + l.SmallSize * .35f, l.SmallSize, ink, true);
        }
        Lines(svg, l.MaterialHeading, l.TextSize, sub, ox, oy);
        string[] swatches = ["#7a5a3a", "#8e8a80", "#5f7d3a", "#b9a27a", "#4f4f55", "#a0643a", "#c9c2b0", "#3e5a6e"];
        foreach (var (r, i) in l.MaterialTiles.Select((r, i) => (r, i)))
            Box(svg, ox + r.X, oy + r.Y, r.Width, r.Height, swatches[i % swatches.Length], 1, i == 0 ? "#f2d28a" : "#2a251c", 4 * u, i == 0 ? 2 * u : 1);
        foreach (var b in new[] { l.MoreMaterials, l.Eyedropper, l.BlueprintsButton })
            if (b is not null) Button(svg, b, l.SmallSize, ox, oy, u);
        foreach (var b in l.BlueprintTiles)
        {
            Box(svg, ox + b.Box.X, oy + b.Box.Y, b.Box.Width, b.Box.Height, "#231f17", 1, "#4a4030", 4 * u);
            float p = b.Box.Width - 8 * u;
            Box(svg, ox + b.Box.X + 4 * u, oy + b.Box.Y + 4 * u, p, p, "#3c4a3a", 1, "none", 3 * u);
            Lines(svg, b.Lines, l.SmallSize, ink, ox, oy);
        }
        Lines(svg, l.BlueprintsEmpty, l.TextSize, sub, ox, oy);
        Lines(svg, l.BodyHints, l.TextSize, sub, ox, oy);
        svg.Append("</g>\n");
        if (l.BodyHeight > l.Body.Height + .5f)
        {
            // the body scrolls: a thin bar at its edge
            float track = l.Body.Height, thumb = track * l.Body.Height / l.BodyHeight;
            Box(svg, l.Body.Right + 3 * u, l.Body.Y, 3 * u, thumb, "#c9a75a", .7f, "none", 1.5f * u);
        }

        svg.Append(CultureInfo.InvariantCulture, $"<line x1=\"{N(l.Footer.X + SidePanelLayout.Pad * u)}\" y1=\"{N(l.Footer.Y)}\" x2=\"{N(l.Footer.Right - SidePanelLayout.Pad * u)}\" y2=\"{N(l.Footer.Y)}\" stroke=\"#4a4030\"/>\n");
        foreach (var b in new[] { l.Undo, l.Redo }) if (b is not null) Button(svg, b, l.SmallSize, 0, 0, u);
        Lines(svg, l.Hints, l.SmallSize, sub);
        Lines(svg, l.KeyLine, l.SmallSize, gold);
    }

    private static void Button(StringBuilder svg, SideBox b, float size, float ox, float oy, float u)
    {
        Box(svg, ox + b.Box.X, oy + b.Box.Y, b.Box.Width, b.Box.Height, "#231f17", 1, "#4a4030", 4 * u);
        Lines(svg, b.Lines, size, "#efe6d2", ox, oy);
    }

    private static void Box(StringBuilder svg, float x, float y, float w, float h, string fill, float opacity, string stroke, float radius, float strokeWidth = 1) =>
        svg.Append(CultureInfo.InvariantCulture, $"<rect x=\"{N(x)}\" y=\"{N(y)}\" width=\"{N(Math.Max(0, w))}\" height=\"{N(Math.Max(0, h))}\" rx=\"{N(radius)}\" fill=\"{fill}\" fill-opacity=\"{N(opacity)}\" stroke=\"{stroke}\" stroke-width=\"{N(strokeWidth)}\"/>\n");

    // the panel's own icon: the PanelArt line icon in the panel's ink (ShaperPanel.SidePanel ReadSideWords: 255, 251, 236)
    private static void Icon(StringBuilder svg, float x, float y, float size, string glyph) =>
        svg.Append(CultureInfo.InvariantCulture, $"<image x=\"{N(x)}\" y=\"{N(y)}\" width=\"{N(size)}\" height=\"{N(size)}\" href=\"data:image/png;base64,{Convert.ToBase64String(PanelArt.Glyph(glyph, 255, 251, 236))}\"/>\n");

    private static void Lines(StringBuilder svg, IReadOnlyList<SideLine> lines, float size, string colour, float ox = 0, float oy = 0)
    {
        foreach (var line in lines)
            svg.Append(CultureInfo.InvariantCulture, $"<text x=\"{N(ox + line.X)}\" y=\"{N(oy + line.Y + size * .95f)}\" font-size=\"{N(size)}\" fill=\"{colour}\">{X(line.Text)}</text>\n");
    }

    private static void Label(StringBuilder svg, string text, float x, float y, float size, string colour, bool centre = false, float opacity = 1) =>
        svg.Append(CultureInfo.InvariantCulture, $"<text x=\"{N(x)}\" y=\"{N(y)}\" font-size=\"{N(size)}\" fill=\"{colour}\" fill-opacity=\"{N(opacity)}\"{(centre ? " text-anchor=\"middle\"" : "")}>{X(text)}</text>\n");
}
