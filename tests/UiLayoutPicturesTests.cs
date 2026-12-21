using System.Globalization;
using System.Text;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Panel;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>Opt-in evidence from production geometry, motion and generated art. This is not a game screenshot;
/// SVG font metrics approximate game fonts. Before images were captured against 71952de before changing its layout.
/// Set SHAPER_UI_PICTURES to an OUTSIDE-repository directory; never commit generated renders.</summary>
public sealed class UiLayoutPicturesTests
{
    [Fact]
    public void Export_layout_evidence_when_requested()
    {
        if (Environment.GetEnvironmentVariable("SHAPER_UI_PICTURES") is not { Length: > 0 } output) return;
        Directory.CreateDirectory(output);
        foreach (var (width, height) in new[] { (1280, 720), (1920, 1080), (3440, 1440) })
        {
            File.WriteAllText(Path.Combine(output, $"after-{width}x{height}.svg"), Render(width, height, 180));
            foreach (int ms in new[] { 30, 60, 120 })
                File.WriteAllText(Path.Combine(output, $"arc-{ms:000}ms-{width}x{height}.svg"), Render(width, height, ms));
        }
        File.WriteAllText(Path.Combine(output, "after-1280x720-scale-1.5.svg"), Render(1280, 720, 180, 1.5f));
        File.WriteAllText(Path.Combine(output, "after-3440x1440-scale-0.75.svg"), Render(3440, 1440, 180, .75f));
    }

    private static string Render(int width, int height, int elapsed, float? scale = null)
    {
        var l = new ShaperUiLayout(width, height, scale ?? Math.Min(width / 1920f, height / 1080f));
        var motion = new PanelMotion();
        motion.Update(0, true, new(2, 2), true);
        motion.TileFocus[2].To(1, 0); motion.TileReady[2].To(1, 0);
        motion.Update(elapsed, true, new(2, 2), true);
        float open = motion.Open.At(elapsed), unit = l.Unit * (.96f + .04f * open), hud = l.HudUnit;
        float reveal = motion.ArcReveal.At(elapsed), contents = motion.Contents[2].At(elapsed);
        var svg = new Svg(width, height);
        using var panel = new ShaperPanel(new PanelSessionTests.Session());
        panel.Choose("ground", "ground.smooth");
        panel.ArmedTool!.TryWheel(4, KeyMods.Shift, false);
        panel.ArmedTool.TryWheel(-10, KeyMods.Alt, false);
        var job = ShaperJobs.Ring[2];
        for (int s = 0; s < 8; s++)
        {
            float focus = motion.Slice[s].At(elapsed);
            svg.Arc(l, new(PaletteGeometry.SectorDegrees(s), 45, PaletteGeometry.InnerRadius, PaletteGeometry.OuterRadius), unit,
                Mix(new(47, 50, 69), new(214, 213, 198), focus), "#b0945c", open);
            var p = PaletteGeometry.Point((PaletteGeometry.InnerRadius + PaletteGeometry.OuterRadius) / 2, PaletteGeometry.SectorDegrees(s));
            float x = l.CentreX + p.X * unit, y = l.CentreY + p.Y * unit;
            var ink = Mix(new(255, 251, 236), new(44, 47, 65), focus);
            svg.Picture(x - 20 * unit, y - 34 * unit, 40 * unit, ShaperJobs.Ring[s].Icon, ink, open);
            svg.Text(x, y + 27 * unit, ShaperJobs.Ring[s].Title.ToUpperInvariant(), 15 * unit, ink, open);
            svg.Text(x, y + 44 * unit, ShaperJobs.Ring[s].Number.ToString(CultureInfo.InvariantCulture), 12 * unit, ink, open);
        }
        float textAlpha = open * ShaperUiMotion.Progress(elapsed, 0, ShaperUiMotion.TextMs);
        svg.Text(l.CentreX, l.CentreY - 40 * unit, "WORKS WHERE YOU AIM", 12 * unit, "#d6c5a6", textAlpha);
        svg.Text(l.CentreX, l.CentreY - 10 * unit, "Ground", 22 * unit, "#fffbec", textAlpha);
        svg.Text(l.CentreX, l.CentreY + 18 * unit, "Raise, dig, smooth or", 15 * unit, "#c0cdd5", textAlpha);
        svg.Text(l.CentreX, l.CentreY + 36 * unit, "paint the ground.", 15 * unit, "#c0cdd5", textAlpha);
        for (int i = 0; i < job.FanCount; i++)
        {
            var arc = PaletteGeometry.AnimatedTileArc(motion.ArcAngle.At(elapsed), i, motion.ArcCount.At(elapsed), reveal, PaletteGeometry.GroupOffset(2, i, job.FanCount) * contents);
            motion.TileFocus[i].To(i == 2 ? 1 : 0, elapsed); motion.TileReady[i].To(i == 2 ? 1 : 0, elapsed);
            float focus = motion.TileFocus[i].At(elapsed), ready = motion.TileReady[i].At(elapsed);
            float alpha = open * reveal * contents;
            svg.Arc(l, arc, unit, Mix(new(47, 50, 69), new(214, 213, 198), focus), i == 2 ? "#f5c558" : "#b0945c", alpha, i == 2 ? 2.5f * unit : unit);
            string caption = job.Fan[i].Kind == JobKind.Brush ? "Brush" : "Whole area";
            var content = ToolArcContent.Layout(arc, job.Fan[i].Label, caption,
                (text, size) => (text.Length * size * .65f, size * 1.25f));
            ShaperRect Pixels(ShaperRect r) => new(l.CentreX + r.X * unit, l.CentreY + r.Y * unit, r.Width * unit, r.Height * unit);
            var image = Pixels(content.Icon);
            var ink = Mix(new(255, 251, 236), new(44, 47, 65), focus);
            svg.Picture(image.X, image.Y, image.Width, job.Fan[i].Icon, ink, alpha);
            svg.TextTop(Pixels(content.Name), job.Fan[i].Label, content.NameSize * unit, ink, alpha);
            svg.TextTop(Pixels(content.Caption), caption, content.CaptionSize * unit, ink, alpha);
            if (i == 2) svg.TextTop(Pixels(content.Ready), "READY", content.ReadySize * unit, "#b67914", alpha * ready);
        }
        var strip = l.Strip;
        float stripAlpha = motion.Strip.At(elapsed);
        svg.Box(strip, "#242636", "#b0945c", stripAlpha);
        svg.Text(strip.X + 14 * hud, strip.Y + 21 * hud, panel.ArmedTool.Name, 16 * hud, "#f5c558", stripAlpha * ShaperUiMotion.Progress(elapsed, 0, ShaperUiMotion.TextMs), "start");
        svg.Text(strip.X + 14 * hud, strip.Y + 42 * hud, panel.ToolSummary![(panel.ArmedTool.Name.Length + 3)..], 13 * hud, "#c0cdd5", stripAlpha * ShaperUiMotion.Progress(elapsed, 0, ShaperUiMotion.TextMs), "start");
        svg.Text(strip.Right - 14 * hud, strip.Y + 24 * hud, "G · Tool settings", 15 * hud, "#fffbec", stripAlpha, "end");
        svg.Text(strip.Right - 14 * hud, strip.Y + 42 * hud, "Tab · Pick tools", 12 * hud, "#c0cdd5", stripAlpha, "end");
        string badge = ShaperModeText.Badge(panel.ToolSummary);
        float badgeUnits = badge.Length * ShaperModeHud.TextSize * .53f * ShaperUiMotion.Progress(elapsed, 0, ShaperUiMotion.TextMs);
        var b = ShaperModeHud.LayBadge(width, hud, badgeUnits * hud, 13 * hud, 50 * hud);
        svg.Box(new(b.Box.X0, b.Box.Y0, b.Box.X1 - b.Box.X0, b.Box.Y1 - b.Box.Y0), "#181a26", "#d6ac5c");
        int shown = Math.Clamp((int)(badgeUnits / (ShaperModeHud.TextSize * .53f)), 0, badge.Length);
        svg.Text(b.Text.X0, b.Box.Y0 + 27 * hud, badge[..shown], 18 * hud, "#fffbec", ShaperUiMotion.Progress(elapsed, 0, ShaperUiMotion.TextMs), "start");
        svg.Picture(b.Icon.X0, b.Icon.Y0, b.Icon.X1 - b.Icon.X0, "wand", "#fffbec", 1);
        svg.Box(new(b.Key.X0, b.Key.Y0, b.Key.X1 - b.Key.X0, b.Key.Y1 - b.Key.Y0), "#ece4ce", "#ece4ce");
        svg.Text((b.Key.X0 + b.Key.X1) / 2, b.Key.Y1 - 6 * hud, "T", 13 * hud, "#1e1e26");
        svg.Text(b.Leave.X0, b.Box.Y0 + 26 * hud, "to leave", 13 * hud, "#c0cdd5", anchor: "start");
        var toast = ShaperModeHud.LayToast(width, hud, 170 * hud);
        float toastAlpha = ShaperUiMotion.ToastAlpha(elapsed, ShaperToastSlot.ShowMs, ShaperToastSlot.FadeMs);
        svg.Box(new(toast.X0, toast.Y0, toast.X1 - toast.X0, toast.Y1 - toast.Y0), "#181a26", "#b0945c", toastAlpha);
        svg.Text(width / 2f, toast.Y0 + 22 * hud, "Smooth brush ready", 15 * hud, "#fffbec", toastAlpha);
        var row = ShaperHud.ModeRow(new PanelSessionTests.Session().Selection, false, true, true, ShaperGrid.Default, null, panel.ArmedTool, EscapeStep.ClosePanel, picking: true);
        foreach (var p in ShaperHintBoard.Lay(row, width, height, hud, (t, size) => t.Length * size * .53f))
        {
            if (p.Piece is HintPiece.Backing or HintPiece.StatusBacking) svg.Box(new(p.X0, p.Y0, p.X1 - p.X0, p.Y1 - p.Y0), "#102028", "#102028");
            else if (p.Piece == HintPiece.Key)
            { svg.Box(new(p.X0, p.Y0, p.X1 - p.X0, p.Y1 - p.Y0), "#ece4ce", "#ece4ce"); svg.Text((p.X0 + p.X1) / 2, p.Y1 - 4 * hud, p.Text, 12 * hud, "#1e1e26"); }
            else if (p.Piece is HintPiece.Label or HintPiece.Status) svg.Text(p.X0, p.Y1, p.Text, 15 * hud, anchor: "start");
            else if (p.Piece == HintPiece.Mouse) svg.Mouse(p, hud);
        }
        svg.Text(width / 2f, 28 * hud, $"{elapsed} ms — production arc geometry + motion; schematic render, not a game screenshot", 15 * hud);
        return svg.Finish();
    }

    private static string Mix(Color a, Color b, float t) { var c = PanelMotion.Mix(a, b, t); return $"#{c.R:x2}{c.G:x2}{c.B:x2}"; }

    private sealed class Svg
    {
        private readonly StringBuilder text;
        private static string N(float n) => n.ToString("0.###", CultureInfo.InvariantCulture);
        public Svg(int width, int height) => text = new(FormattableString.Invariant($"<svg xmlns='http://www.w3.org/2000/svg' width='{width}' height='{height}' viewBox='0 0 {width} {height}'><rect width='100%' height='100%' fill='#172b34'/><g font-family='DejaVu Sans'>"));
        public void Box(ShaperRect b, string fill, string edge, float alpha = 1) => text.Append($"<rect x='{N(b.X)}' y='{N(b.Y)}' width='{N(b.Width)}' height='{N(b.Height)}' rx='3' fill='{fill}' stroke='{edge}' opacity='{N(alpha)}'/>");
        public void Text(float x, float y, string value, float size, string ink = "#fffbec", float alpha = 1, string anchor = "middle") => text.Append($"<text x='{N(x)}' y='{N(y)}' font-size='{N(size)}' text-anchor='{anchor}' fill='{ink}' opacity='{N(alpha)}'>{System.Security.SecurityElement.Escape(value)}</text>");
        // RenderDraw.Text is top-origin, not SVG's default alphabetic baseline. Preserve the shared measured bounds.
        public void TextTop(ShaperRect bounds, string value, float size, string ink, float alpha) => text.Append($"<text x='{N(bounds.X)}' y='{N(bounds.Y)}' font-size='{N(size)}' dominant-baseline='text-before-edge' textLength='{N(bounds.Width)}' lengthAdjust='spacingAndGlyphs' fill='{ink}' opacity='{N(alpha)}'>{System.Security.SecurityElement.Escape(value)}</text>");
        public void Mouse(HintPart p, float u)
        {
            float middle = (p.X0 + p.X1) / 2, split = p.Y0 + (p.Y1 - p.Y0) * .42f;
            text.Append($"<g data-glyph='mouse-{p.Input}'>");
            Box(new(p.X0, p.Y0, p.X1 - p.X0, p.Y1 - p.Y0), "#ece4ce", "#ece4ce");
            float left = p.Input == ShaperHintInput.RightClick ? middle + .5f * u : p.X0 + u;
            float right = p.Input == ShaperHintInput.RightClick ? p.X1 - u : middle - .5f * u;
            Box(new(left, p.Y0 + u, right - left, split - p.Y0 - u), "#e8a040", "#e8a040");
            text.Append($"<path d='M {N(p.X0 + u)} {N(split)} H {N(p.X1 - u)} M {N(middle)} {N(p.Y0 + u)} V {N(split)}' stroke='#1e1e26'/></g>");
        }
        public void Picture(float x, float y, float size, string id, string ink, float alpha)
        {
            byte r = Convert.ToByte(ink[1..3], 16), g = Convert.ToByte(ink[3..5], 16), b = Convert.ToByte(ink[5..7], 16);
            text.Append($"<image x='{N(x)}' y='{N(y)}' width='{N(size)}' height='{N(size)}' opacity='{N(alpha)}' href='data:image/png;base64,{Convert.ToBase64String(PanelArt.Glyph(id, r, g, b))}'/>");
        }
        public void Arc(ShaperUiLayout layout, PaletteArc arc, float unit, string fill, string edge, float alpha, float line = 1)
        {
            var points = new List<string>();
            void Point(float radius, float angle) { var p = PaletteGeometry.Point(radius, angle); points.Add($"{N(layout.CentreX + p.X * unit)},{N(layout.CentreY + p.Y * unit)}"); }
            for (int i = 0; i <= 8; i++) Point(arc.Outer, arc.Start + arc.SweepDegrees * i / 8);
            for (int i = 8; i >= 0; i--) Point(arc.Inner, arc.Start + arc.SweepDegrees * i / 8);
            text.Append($"<polygon points='{string.Join(" ", points)}' fill='{fill}' stroke='{edge}' stroke-width='{N(line)}' opacity='{N(alpha)}'/>");
        }
        public string Finish() => text.Append("</g></svg>").ToString();
    }
}
