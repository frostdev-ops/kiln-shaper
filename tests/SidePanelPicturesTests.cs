using System.Globalization;
using System.Text;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Panel;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>Opt-in pictures of the side panel drawn from the real layout code (SidePanelLayout, ShaperUiLayout,
/// PanelChromeLayout) through the model of Kiln 33.7's two scales (<see cref="SidePanelEchoTests.KilnModel"/>), with Liberation
/// Sans standing in for the game's font (RingTextFont). Not a game screenshot. The window is the layout's rectangle with
/// Shaper's surface and edge and no frame; the body is clipped to its child region, with its scrollbar where it scrolls; the
/// colours are Kiln 33.7's default game tokens. The tool icons are Shaper's own art (PanelArt); the material tiles and blueprint
/// pictures are flat colours, as the real ones are the game's, and the sliders, the status box and the cards are stand-ins.
/// Set SHAPER_SIDE_PICTURES to a directory (relative: under the checkout) to write SVGs; never commit the output.</summary>
public sealed class SidePanelPicturesTests : IDisposable
{
    public SidePanelPicturesTests() => ShaperTextScale.Use(null);
    public void Dispose() => ShaperTextScale.Use(null);

    // Kiln 33.7's default tokens (theme_tokens.h kDefaultColors)
    private const string Ink = "#fffbec", Sub = "#c0cdd5", Muted = "#a8b2c2", PanelFill = "#313146", PanelDark = "#252531", Field = "#202431",
        Edge = "#565a69", Selected = "#424454", Gold = "#f5c558", DarkInk = "#2c2f41", SliderFill = "#c9a86a", Thumb = "#a89772";

    private static string N(float n) => n.ToString("0.##", CultureInfo.InvariantCulture);
    private static string X(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");

    private sealed record Scene(string File, string Caption, SideTab Tab, SideTool Tool, bool Folded = false, int Card = -1,
        SideDock Dock = SideDock.Right, bool Blueprints = false, string? Job = null, bool Korean = false);

    private sealed record Screen(string File, SidePanelEchoTests.KilnModel Kiln, float Text);

    private static readonly string[] BlueprintNames = ["My hill", "Gatehouse with stairs", "Bridge", "Watchtower", "Garden walls", "Hut"];
    private static readonly string[] CardNames = ["Ground", "Material", "Props", "Admin", "Blueprints", "Settings"];

    [Fact]
    public void Export_side_panel_pictures_when_requested()
    {
        if (Environment.GetEnvironmentVariable("SHAPER_SIDE_PICTURES") is not { Length: > 0 } output) return;
        if (!Path.IsPathRooted(output)) output = Path.Combine(TuningTests.FindRoot(), output);
        Directory.CreateDirectory(output);
        Scene[] scenes =
        [
            new("raise", "Terrain tab, Raise picked", SideTab.Terrain, new(false, 0, false)),
            new("paint", "Terrain tab, Paint picked (materials)", SideTab.Terrain, new(false, 4, false)),
            new("echo", "Echo's picture: Settings card in hand, docked left", SideTab.Terrain, new(false, -1, true), Card: 5, Dock: SideDock.Left, Job: "settings"),
            new("card-in-hand", "Settings card open and in hand, docked right", SideTab.Terrain, new(false, -1, true), Card: 5, Job: "settings"),
            new("other-tool", "Terrain tab while another tool is in hand", SideTab.Terrain, new(false, -1, true), Job: "fill"),
            new("area", "Terrain tab, Area: Level area picked", SideTab.Terrain, new(true, 1, false)),
            new("blueprints", "Blueprints tab", SideTab.Blueprints, SideTool.None, Blueprints: true),
            new("blueprints-empty", "Blueprints tab, nothing saved yet", SideTab.Blueprints, SideTool.None),
            new("folded", "Folded to its edge tab", SideTab.Terrain, new(false, 0, false), Folded: true),
            new("beside-card", "Beside an open Ground card (clickable)", SideTab.Terrain, new(false, 4, false), Card: 0),
            new("left-dock", "Docked left, Raise picked", SideTab.Terrain, new(false, 0, false), Dock: SideDock.Left),
            new("ko-raise", "Korean, Raise picked", SideTab.Terrain, new(false, 0, false), Korean: true),
            new("ko-card-in-hand", "Korean, Settings card open and in hand", SideTab.Terrain, new(false, -1, true), Card: 5, Job: "settings", Korean: true),
        ];
        Screen[] screens =
        [
            new("2560x1600-win200", new(2560, 1600, 200), 1), // Echo's
            new("2560x1600-win200-text140", new(2560, 1600, 200), 1.4f),
            new("1920x1080", new(1920, 1080), 1),
            new("1920x1080-text140", new(1920, 1080), 1.4f),
            new("1280x720", new(1280, 720), 1),
            new("1280x720-text140", new(1280, 720), 1.4f),
            new("3840x2160-win150", new(3840, 2160, 150), 1),
            new("1920x1080-kiln150", new(1920, 1080, 100, 1.5f), 1),
        ];
        var index = new StringBuilder("# Side panel pictures\n\nDrawn from the real layout code (SidePanelLayout), not game screenshots.\n\n");
        foreach (var s in scenes)
        {
            using var locale = s.Korean ? ShaperLocale.Scope(JsonLocale.FromFolder(Path.Combine(TuningTests.FindRoot(), "locales"), "ko-kr")) : null;
            foreach (var screen in screens)
            {
                var m = screen.Kiln;
                var words = SideWords.Read("F2");
                string[] names = s.Blueprints ? BlueprintNames : [];
                string? line = null;
                if (s.Job is { } job)
                {
                    var found = ShaperJobs.ById(job)!;
                    line = ShaperPanel.SideToolOf(found, found.Variants.Count > 0 ? found.Variants[0] : null, null).OtherLine;
                }
                var input = m.Input(screen.Text, s.Dock, s.Folded, s.Tab, s.Tool, s.Card >= 0, names.Length);
                var l = m.Build(input, words, names, line);
                string name = $"{s.File}-{screen.File}";
                string fit = s.Folded ? "folded" : $"{(l.Dock == SideDock.Right ? "right" : "left")} edge, Text {N(l.TextScale * 100)} %, "
                    + $"clear of {l.CardsKept} of {SidePanelLayout.Cards.Length} cards, {(l.Scrolls ? "body scrolls" : "no scroll")}";
                string caption = $"{s.Caption} · {N(m.Width)}×{N(m.Height)}, Windows {N(m.DpiPercent)} %, Kiln size {N(m.KilnSize * 100)} %, "
                    + $"Text {N(screen.Text * 100)} % · {fit} · layout code, not a screenshot";
                File.WriteAllText(Path.Combine(output, name + ".svg"), Render(s, m, l, caption));
                index.Append(CultureInfo.InvariantCulture, $"- {name}.png — {caption}\n");
            }
        }
        File.WriteAllText(Path.Combine(output, "INDEX.md"), index.ToString());
    }

    private static string Render(Scene s, SidePanelEchoTests.KilnModel m, SidePanelLayout l, string caption)
    {
        float w = m.Width, h = m.Height;
        var hud = new ShaperUiLayout(w, h, l.Input.Scale, l.TextScale);
        float hu = hud.HudUnit;
        var svg = new StringBuilder();
        svg.Append(CultureInfo.InvariantCulture, $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{N(w)}\" height=\"{N(h)}\" viewBox=\"0 0 {N(w)} {N(h)}\" font-family=\"Liberation Sans, Noto Sans CJK KR, sans-serif\">\n");
        svg.Append("<defs><linearGradient id=\"sky\" x1=\"0\" y1=\"0\" x2=\"0\" y2=\"1\"><stop offset=\"0\" stop-color=\"#5b6f7c\"/><stop offset=\".55\" stop-color=\"#7d8a6a\"/><stop offset=\"1\" stop-color=\"#4a4a35\"/></linearGradient></defs>\n");
        svg.Append(CultureInfo.InvariantCulture, $"<rect width=\"{N(w)}\" height=\"{N(h)}\" fill=\"url(#sky)\"/>\n");

        // What is around the panel: the mode badge, the status box, the ring (or a card), the ring's tool list, the strip
        // and the hint row.
        var badge = hud.BadgeZone;
        float bw = 220 * hu, bh = 34 * hu;
        Box(svg, badge.X + (badge.Width - bw) / 2, badge.Y + 6 * hu, bw, bh, "#1d1a14", .85f, "#c9a75a", 6 * hu);
        Label(svg, "SHAPER MODE", badge.X + badge.Width / 2, badge.Y + 6 * hu + bh / 2 + 5 * hu, 15 * hu, "#f2d28a", true);
        Ghost(svg, new(w - 272 * hu, 8 * hu, 260 * hu, ShaperPanel.TopRightHudBottom * hu - 8 * hu), "status box", 14 * hu);
        Ghost(svg, PanelChromeLayout.Navigation(w, h, l.Input.NavScale), "ring's tool list", 14 * hu);
        if (s.Card >= 0)
        {
            var (cw, ch, flyout) = SidePanelLayout.Cards[s.Card];
            var c = PanelChromeLayout.Options(w, h, l.Input.CardScale, cw, ch, flyout, l.Dock);
            Box(svg, c.Card.X, c.Card.Y, c.Card.Width, c.Card.Height, "#1b202d", .93f, Edge, 0);
            Label(svg, $"{CardNames[s.Card]} card (stand-in, its first place)", c.Card.X + 18 * l.Input.CardScale, c.Card.Y + 32 * l.Input.CardScale, 18 * l.Input.CardScale, Gold);
            if (flyout) Ghost(svg, c.Flyout, "material picker", 14 * hu);
        }
        else
        {
            var r = hud.Menu;
            float cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2, outer = r.Width / 2 * .78f, inner = r.Width / 2 * .34f;
            svg.Append(CultureInfo.InvariantCulture, $"<circle cx=\"{N(cx)}\" cy=\"{N(cy)}\" r=\"{N((outer + inner) / 2)}\" fill=\"none\" stroke=\"#1d1a14\" stroke-opacity=\".35\" stroke-width=\"{N(outer - inner)}\"/>\n");
            Ghost(svg, r, "tool ring's space (Tab)", 16 * hu);
        }
        var strip = hud.Strip;
        Box(svg, strip.X, strip.Y, strip.Width, strip.Height, "#1d1a14", .75f, Edge, 6 * hu);
        Label(svg, "tool strip", strip.X + strip.Width / 2, strip.Y + strip.Height / 2 + 5 * hu, 14 * hu, Sub, true);
        var hint = hud.Hint;
        Label(svg, "hint row", hint.X + hint.Width / 2, hint.Y + hint.Height / 2 + 5 * hu, 14 * hu, "#ffffff", true, .8f);

        DrawPanel(svg, l);
        float size = Math.Max(11, 13 * hu);
        Box(svg, 6, h - size * 1.7f - 4, w - 12, size * 1.7f, "#000000", .7f, "none", 0);
        Label(svg, caption, 12, h - size * .55f - 4, size, "#ffffff");
        svg.Append("</svg>\n");
        return svg.ToString();
    }

    private static void DrawPanel(StringBuilder svg, SidePanelLayout l)
    {
        var w = l.Window;
        float u = l.Unit;
        // the window is the surface: PanelArt.Surface and the Edge token's 1-unit outline (ShaperPanel.SidePanel DrawSide)
        var surface = PanelArt.Surface(.92f);
        Box(svg, w.X, w.Y, w.Width, w.Height, $"rgb({surface.R},{surface.G},{surface.B})", surface.A / 255f, Edge, 0, Math.Max(1, u));
        if (l.Input.Folded)
        {
            Tile(svg, w, false, false, u);
            Icon(svg, l.TabIcon.X, l.TabIcon.Y, l.TabIcon.Width, "ground");
            Lines(svg, l.TabLabel, l.SmallSize, Ink);
            return;
        }
        for (int i = 0; i < l.Tabs.Count; i++)
        {
            bool on = (int)l.Input.Tab == i;
            Tile(svg, l.Tabs[i].Box, on, false, u);
            Lines(svg, l.Tabs[i].Lines, l.TitleSize, on ? Gold : Ink);
        }
        var f = l.FoldButton;
        Tile(svg, f, false, false, u);
        float fx = f.X + f.Width / 2, fy = f.Y + f.Height / 2, fs = f.Width * .18f, dir = l.Dock == SideDock.Right ? 1 : -1;
        svg.Append(CultureInfo.InvariantCulture, $"<polyline points=\"{N(fx - fs * dir)},{N(fy - fs * 1.4f)} {N(fx + fs * dir)},{N(fy)} {N(fx - fs * dir)},{N(fy + fs * 1.4f)}\" fill=\"none\" stroke=\"{Ink}\" stroke-width=\"{N(Math.Max(1.5f, 2 * u))}\"/>\n");

        // the child region: what is beyond it (and under its scrollbar) is not shown
        float ox = l.Body.X, oy = l.Body.Y;
        var region = l.BodyRegion;
        float shown = region.Width - (l.Scrolls ? l.Scrollbar : 0);
        svg.Append(CultureInfo.InvariantCulture, $"<clipPath id=\"body\"><rect x=\"{N(region.X)}\" y=\"{N(region.Y)}\" width=\"{N(shown)}\" height=\"{N(region.Height)}\"/></clipPath><g clip-path=\"url(#body)\">\n");
        ShaperRect At(ShaperRect r) => r with { X = ox + r.X, Y = oy + r.Y };
        for (int i = 0; i < l.Switch.Count; i++)
        {
            var b = l.Switch[i];
            bool on = l.Input.Tool.Picked && l.Input.Tool.Area == (i == 1);
            Tile(svg, At(b.Box), on, false, u);
            Lines(svg, b.Lines, l.SmallSize, on ? Gold : Ink, ox, oy);
        }
        Lines(svg, l.OtherNote, l.TextSize, Gold, ox, oy);
        for (int i = 0; i < l.Tools.Count; i++)
        {
            var b = l.Tools[i];
            bool on = l.Input.Tool.Picked && l.Input.Tool.Index == i;
            Tile(svg, At(b.Box), on, on && l.ToolBadge, u);
            Icon(svg, ox + b.Box.X + (b.Box.Width - l.ToolIcon) / 2, oy + b.Box.Y + SidePanelLayout.IconTopUnits * u, l.ToolIcon,
                ShaperJobs.ById("ground")!.Group(l.Input.Tool.Area ? "area" : "")[i].Icon);
            Lines(svg, b.Lines, l.SmallSize, on ? Gold : Ink, ox, oy);
        }
        Lines(svg, l.AreaNote, l.TextSize, Sub, ox, oy);
        int[] values = [12, 60, 4, 3];
        for (int i = 0; i < l.Numbers.Count; i++)
        {
            var n = l.Numbers[i];
            Lines(svg, n.Label, l.TextSize, Ink, ox, oy);
            foreach (var (r, plus) in new[] { (At(n.Less), false), (At(n.More), true) })
            {
                Tile(svg, r, false, false, u);
                float cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2, half = Math.Min(r.Width, r.Height) * .22f;
                Stroke(svg, cx - half, cy, cx + half, cy, Math.Max(1.5f, 2 * u), Ink);
                if (plus) Stroke(svg, cx, cy - half, cx, cy + half, Math.Max(1.5f, 2 * u), Ink);
            }
            var s = At(n.Slider);
            Box(svg, s.X, s.Y, s.Width, s.Height, Field, 1, Edge, 0);
            Box(svg, s.X, s.Y, s.Width * (n.Key == "strength" ? .6f : .3f), s.Height, SliderFill, .55f, "none", 0);
            Label(svg, values[Math.Min(i, values.Length - 1)].ToString(CultureInfo.InvariantCulture), s.X + s.Width / 2, s.Y + s.Height / 2 + l.SmallSize * .35f, l.SmallSize, Ink, true);
        }
        foreach (var slot in l.Slots)
        {
            Lines(svg, slot.Lines, l.TextSize, slot == l.Slots[0] ? Gold : Sub, ox, oy);
            var r = At(slot.Box);
            Box(svg, r.X, r.Y, r.Width, r.Height, PanelDark, 1, slot == l.Slots[0] ? Gold : Edge, 0);
        }
        if (l.Slots.Count > 0) Stroke(svg, ox + l.SlotArrow.X, oy + l.SlotArrow.Y + l.SlotArrow.Height / 2, ox + l.SlotArrow.Right, oy + l.SlotArrow.Y + l.SlotArrow.Height / 2, 2 * u, Sub);
        Lines(svg, l.MaterialHeading, l.TextSize, Sub, ox, oy);
        string[] swatches = ["#7a5a3a", "#8e8a80", "#5f7d3a", "#b9a27a", "#4f4f55", "#a0643a", "#c9c2b0", "#3e5a6e"];
        for (int i = 0; i < l.MaterialTiles.Count; i++)
        {
            var r = At(l.MaterialTiles[i]);
            Box(svg, r.X, r.Y, r.Width, r.Height, PanelDark, 1, Edge, 0);
            Box(svg, r.X + 4 * u, r.Y + 4 * u, r.Width - 8 * u, r.Height - 8 * u, swatches[i % swatches.Length], 1, "none", 2 * u);
            if (i != 0) continue;
            Box(svg, r.X, r.Y, r.Width, r.Height, "none", 1, Gold, 0, 2 * u);
            if (r.Width >= 36 * u) Badge(svg, r, u);
        }
        foreach (var b in new[] { l.GroundsOwn, l.MoreMaterials, l.Eyedropper, l.BlueprintsButton })
            if (b is not null) Button(svg, b, l.SmallSize, ox, oy, u);
        foreach (var b in l.BlueprintTiles)
        {
            Tile(svg, At(b.Box), false, false, u);
            float p = b.Box.Width - 8 * u;
            Box(svg, ox + b.Box.X + 4 * u, oy + b.Box.Y + 4 * u, p, p, "#3c4a3a", 1, "none", 3 * u);
            Lines(svg, b.Lines, l.SmallSize, Ink, ox, oy);
        }
        Lines(svg, l.BlueprintsEmpty, l.TextSize, Sub, ox, oy);
        Lines(svg, l.BodyHints, l.TextSize, Sub, ox, oy);
        svg.Append("</g>\n");
        if (l.Scrolls)
        {
            float track = region.Height, thumb = track * l.Body.Height / l.BodyHeight;
            Box(svg, region.Right - l.Scrollbar, region.Y, l.Scrollbar, track, Field, .8f, "none", 0);
            Box(svg, region.Right - l.Scrollbar, region.Y, l.Scrollbar, thumb, Thumb, 1, "none", 0);
        }

        Box(svg, l.Footer.X + SidePanelLayout.Pad * u, l.Footer.Y, l.Footer.Width - 2 * SidePanelLayout.Pad * u, Math.Max(1, u), Edge, 1, "none", 0);
        foreach (var b in new[] { l.Undo, l.Redo }) if (b is not null) Button(svg, b, l.SmallSize, 0, 0, u);
        Lines(svg, l.Hints, l.SmallSize, Sub);
        Lines(svg, l.KeyLine, l.SmallSize, Gold);
    }

    // FeelDraw.Tile and Selected: fill and edge; chosen: gold outline, a gold bar at the left, and a check badge for tools
    private static void Tile(StringBuilder svg, ShaperRect r, bool selected, bool badge, float u)
    {
        Box(svg, r.X, r.Y, r.Width, r.Height, selected ? Selected : PanelFill, 1, Edge, 0, Math.Max(1, u));
        if (!selected) return;
        Box(svg, r.X, r.Y, r.Width, r.Height, "none", 1, Gold, 0, Math.Max(1, FeelLook.SelectedEdgeUnits * u));
        Box(svg, r.X, r.Y, FeelLook.BarUnits * u, r.Height, Gold, 1, "none", 0);
        if (badge) Badge(svg, r, u);
    }

    private static void Badge(StringBuilder svg, ShaperRect r, float u)
    {
        float size = FeelLook.BadgeUnits * u, cx = r.Right - FeelDraw.BadgeInsetUnits * u - size / 2, cy = r.Y + FeelDraw.BadgeInsetUnits * u + size / 2;
        svg.Append(CultureInfo.InvariantCulture, $"<circle cx=\"{N(cx)}\" cy=\"{N(cy)}\" r=\"{N(size / 2)}\" fill=\"{Gold}\"/>\n");
        float c = size * .62f, width = Math.Max(1, size * .14f);
        Stroke(svg, cx - c * .4f, cy, cx - c * .1f, cy + c * .3f, width, DarkInk);
        Stroke(svg, cx - c * .1f, cy + c * .3f, cx + c * .45f, cy - c * .3f, width, DarkInk);
    }

    private static void Button(StringBuilder svg, SideBox b, float size, float ox, float oy, float u)
    {
        Tile(svg, b.Box with { X = ox + b.Box.X, Y = oy + b.Box.Y }, false, false, u);
        Lines(svg, b.Lines, size, Ink, ox, oy);
    }

    private static void Ghost(StringBuilder svg, ShaperRect r, string text, float size)
    {
        svg.Append(CultureInfo.InvariantCulture, $"<rect x=\"{N(r.X)}\" y=\"{N(r.Y)}\" width=\"{N(r.Width)}\" height=\"{N(r.Height)}\" fill=\"#000000\" fill-opacity=\".12\" stroke=\"#ffffff\" stroke-opacity=\".45\" stroke-dasharray=\"6 6\"/>\n");
        Label(svg, text, r.X + r.Width / 2, r.Y + size * 1.4f, size, "#ffffff", true, .75f);
    }

    private static void Stroke(StringBuilder svg, float x0, float y0, float x1, float y1, float width, string colour) =>
        svg.Append(CultureInfo.InvariantCulture, $"<line x1=\"{N(x0)}\" y1=\"{N(y0)}\" x2=\"{N(x1)}\" y2=\"{N(y1)}\" stroke=\"{colour}\" stroke-width=\"{N(width)}\" stroke-linecap=\"round\"/>\n");

    private static void Box(StringBuilder svg, float x, float y, float w, float h, string fill, float opacity, string stroke, float radius, float strokeWidth = 1) =>
        svg.Append(CultureInfo.InvariantCulture, $"<rect x=\"{N(x)}\" y=\"{N(y)}\" width=\"{N(Math.Max(0, w))}\" height=\"{N(Math.Max(0, h))}\" rx=\"{N(radius)}\" fill=\"{fill}\" fill-opacity=\"{N(opacity)}\" stroke=\"{stroke}\" stroke-width=\"{N(strokeWidth)}\"/>\n");

    // the panel's own icon: the PanelArt line icon in the panel's ink (ShaperPanel.SidePanel ReadSideWords: 255, 251, 236)
    private static void Icon(StringBuilder svg, float x, float y, float size, string glyph) =>
        svg.Append(CultureInfo.InvariantCulture, $"<image x=\"{N(x)}\" y=\"{N(y)}\" width=\"{N(size)}\" height=\"{N(size)}\" href=\"data:image/png;base64,{Convert.ToBase64String(PanelArt.Glyph(glyph, 255, 251, 236))}\"/>\n");

    // a line's top is at its Y, and the baseline about .93 of the size under it
    private static void Lines(StringBuilder svg, IReadOnlyList<SideLine> lines, float size, string colour, float ox = 0, float oy = 0)
    {
        foreach (var line in lines)
            svg.Append(CultureInfo.InvariantCulture, $"<text x=\"{N(ox + line.X)}\" y=\"{N(oy + line.Y + size * .93f)}\" font-size=\"{N(size)}\" fill=\"{colour}\">{X(line.Text)}</text>\n");
    }

    private static void Label(StringBuilder svg, string text, float x, float y, float size, string colour, bool centre = false, float opacity = 1) =>
        svg.Append(CultureInfo.InvariantCulture, $"<text x=\"{N(x)}\" y=\"{N(y)}\" font-size=\"{N(size)}\" fill=\"{colour}\" fill-opacity=\"{N(opacity)}\"{(centre ? " text-anchor=\"middle\"" : "")}>{X(text)}</text>\n");
}
