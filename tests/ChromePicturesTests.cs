using System.Globalization;
using System.Security;
using System.Text;
using Kiln;
using KilnShaper.Panel;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>Offline evidence from production window/ring rectangles and the real opacity policy. This is not an
/// ImGui/game screenshot: native ornaments, font metrics and widget animation need a real client.</summary>
public sealed class ChromePicturesTests
{
    [Fact]
    public void Export_chrome_evidence_when_requested()
    {
        if (Environment.GetEnvironmentVariable("SHAPER_CHROME_PICTURES") is not { Length: > 0 } output) return;
        Directory.CreateDirectory(output);
        foreach (var (w, h, scale) in new[] { (1280, 720, 1.5f), (1920, 1080, 1f), (3440, 1440, 1.5f) })
        foreach (bool before in new[] { true, false })
        foreach (bool picker in new[] { false, true })
        {
            string name = $"{(before ? "before" : "after")}-{(picker ? "navigation" : "translucent-010")}-{w}x{h}.svg";
            File.WriteAllText(Path.Combine(output, name), Render(w, h, scale, before, picker));
        }
    }

    private static string Render(int width, int height, float scale, bool before, bool picker)
    {
        var look = new UiPlayerLook(UiLook.Translucent, null, .1f, 1, scale);
        float alpha = before ? .1f : PanelChrome.Window(488, 576, "picture", look).BackgroundAlpha!.Value;
        var ring = new ShaperUiLayout(width, height, Math.Min(scale, Math.Min(width / 1920f, height / 1080f)));
        var svg = new StringBuilder(FormattableString.Invariant($"<svg xmlns='http://www.w3.org/2000/svg' width='{width}' height='{height}' viewBox='0 0 {width} {height}'>"));
        svg.Append("<defs><linearGradient id='sky' x2='0' y2='1'><stop stop-color='#68969e'/><stop offset='1' stop-color='#d1a074'/></linearGradient></defs><rect width='100%' height='100%' fill='url(#sky)'/>");
        // Bright, sharply edged world detail makes the two reading opacities visibly comparable.
        for (int row = 0; row < 9; row++) for (int col = 0; col < 16; col++)
        {
            float x = col * width / 16f, y = height * .32f + row * height / 12f;
            svg.Append($"<path d='M {N(x)} {N(y + 60)} l 40 -65 l 70 20 l 30 55 Z' fill='{((row + col) % 2 == 0 ? "#ba8b61" : "#64664a")}' stroke='#b9b48b' stroke-width='2'/>");
        }
        svg.Append("<g font-family='DejaVu Sans' fill='#fffbec'>");
        Text(24, 30, $"{(before ? "BEFORE CHROME" : "AFTER CHROME")} · Translucent 0.10 · UI scale {scale:0.##} · layout render, not a game screenshot", 16);
        Text(24, 55, $"Reading surface alpha {alpha:0.00}; no backdrop blur. Native fonts/ornaments are approximated.", 14, ink: "#ffedce");
        Box(new(width - 300, height - 66, 280, 42), "#292b2b", 1);
        Text(width - 285, height - 38, "Flame protected area", 17);
        if (picker)
        {
            for (int s = 0; s < 8; s++)
            {
                var points = new List<string>();
                void Point(float radius, float degrees)
                {
                    var p = PaletteGeometry.Point(radius, degrees);
                    points.Add($"{N(ring.CentreX + p.X * ring.Unit)},{N(ring.CentreY + p.Y * ring.Unit)}");
                }
                float a = PaletteGeometry.SectorDegrees(s) - 22.5f;
                for (int i = 0; i <= 12; i++) Point(PaletteGeometry.OuterRadius, a + i * 3.75f);
                for (int i = 12; i >= 0; i--) Point(PaletteGeometry.InnerRadius, a + i * 3.75f);
                svg.Append($"<polygon points='{string.Join(" ", points)}' fill='#2f3245' fill-opacity='.94' stroke='#b0945c'/>");
                var p = PaletteGeometry.Point(178, a + 22.5f);
                Text(ring.CentreX + p.X * ring.Unit, ring.CentreY + p.Y * ring.Unit, ShaperJobs.Ring[s].Title,
                    14 * ring.Unit, "middle");
            }
            Text(ring.CentreX, ring.CentreY, "Pick a tool", 22 * ring.Unit, "middle");
            if (before)
                for (int i = 0; i < ShaperJobs.Pills.Count; i++)
                {
                    var b = ring.Pill(i, ShaperJobs.Pills.Count);
                    Box(b, "#2f3245", .92f);
                    Text(b.X + 10, b.Y + b.Height * .65f, ShaperJobs.Pills[i].Title, 14 * ring.HudUnit);
                }
            else
            {
                var b = PanelChromeLayout.Navigation(width, height, scale);
                Box(b, "#2f3245", alpha);
                float x = b.X + 12 * scale, y = b.Y + 24 * scale;
                Text(x, y, "WORLD TOOLS", 12 * scale); y += 16 * scale;
                foreach (var job in ShaperJobs.Pills)
                {
                    Box(new(x, y, b.Width - 24 * scale, 30 * scale), "#393b4a", 1);
                    Text(x + 8 * scale, y + 21 * scale, job.Title, 14 * scale); y += 36 * scale;
                }
                Text(x, y + 12 * scale, "Pick a tool", 15 * scale);
                Text(x, y + 32 * scale, "Hold Tab, point, release.", 12 * scale);
                Text(x, y + 49 * scale, "Tap Tab to use clicks.", 12 * scale);
                Box(new(x, y + 62 * scale, 100 * scale, 28 * scale), "#55503c", 1);
                Text(x + 12 * scale, y + 81 * scale, "Got it", 13 * scale);
            }
        }
        else
        {
            // The old production Options rule is deliberately retained in ShaperUiLayout for baseline comparison.
            var b = before ? ring.Options(488, 576, true) : PanelChromeLayout.Options(width, height, scale, 488, 576, true);
            DrawCard(b.Card, "SMOOTH", true);
            DrawCard(b.Flyout, "CHOOSE A MATERIAL", false);
            if (before) svg.Append($"<path d='M 20 {height / 2} L {width - 20} {height / 2 + 80}' stroke='#31bcff' stroke-width='3'/>");
        }
        svg.Append("</g></svg>");
        return svg.ToString();

        void DrawCard(ShaperRect b, string title, bool tool)
        {
            Box(b, "#2f3245", alpha);
            float u = before ? ring.HudUnit : scale, x = b.X + 20 * u, y = b.Y + 30 * u;
            Text(x, y, title, 20 * u);
            y += 30 * u;
            Text(x, y, tool ? "Loot chests · Zones" : "All · Ground · Blocks", 13 * u);
            Text(x, y + 22 * u, tool ? "Tool tuning · Settings" : "Air · Water · Stone", 13 * u);
            y += 65 * u;
            if (tool)
            {
                Text(x, y, "Size  8", 18 * u);
                svg.Append($"<path d='M {N(x)} {N(y + 18 * u)} h {N(b.Width - 40 * u)}' stroke='#b0945c' stroke-width='4'/>");
                Text(x, y + 64 * u, "Strength  50%", 18 * u);
                Text(x, y + 110 * u, "Soft edge · Round brush", 15 * u);
                Text(x, b.Bottom - 28 * u, "Back to world · G", 15 * u);
            }
            else
                for (int i = 0; i < 8; i++)
                {
                    var tile = ShaperUiLayout.MaterialTile(x, y, b.Width - 40 * u, u, i);
                    Box(tile, i == 0 ? "#242636" : "#77796d", 1, i == 0 ? "#f5c558" : "#b0945c");
                    if (i == 0) svg.Append($"<image x='{N(tile.X + 8)}' y='{N(tile.Y + 8)}' width='{N(tile.Width - 16)}' height='{N(tile.Height - 16)}' href='data:image/png;base64,{Convert.ToBase64String(PanelArt.Glyph("air", 255, 251, 236))}'/>");
                }
        }
        void Box(ShaperRect b, string fill, float opacity, string edge = "#b0945c") =>
            svg.Append($"<rect x='{N(b.X)}' y='{N(b.Y)}' width='{N(b.Width)}' height='{N(b.Height)}' fill='{fill}' fill-opacity='{N(opacity)}' stroke='{edge}'/>");
        void Text(float x, float y, string text, float size, string anchor = "start", string ink = "#fffbec") =>
            svg.Append($"<text x='{N(x)}' y='{N(y)}' font-size='{N(size)}' text-anchor='{anchor}' fill='{ink}'>{SecurityElement.Escape(text)}</text>");
    }

    private static string N(float n) => n.ToString("0.##", CultureInfo.InvariantCulture);
}
