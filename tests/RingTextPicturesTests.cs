using System.Globalization;
using System.Text;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Panel;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>Opt-in evidence for ring-text (1.6.1): the overflow table and before/after pictures of the tool ring, drawn from
/// the real layout code (RingTextLayout, ToolArcContent, ShaperUiLayout, the HUD's Lay functions) and 1.6.0's layout as it
/// was at 0843b6a. Not a game screenshot: Liberation Sans stands in for the game's font (RingTextFont). ring-groups (1.7.0):
/// the ring with HadToRegister's groups, drawn from a real panel driven through the gestures (SHAPER_RING_GROUP_PICTURES).
/// Set SHAPER_RING_PICTURES / SHAPER_RING_GROUP_PICTURES to a directory OUTSIDE the repository; never commit the output.</summary>
public sealed class RingTextPicturesTests
{
    private static (float, float) M(string text, float size) => RingTextFont.Measure(text, size);
    private static string N(float n) => n.ToString("0.##", CultureInfo.InvariantCulture);

    [Fact]
    public void Export_ring_text_table_and_pictures_when_requested()
    {
        if (Environment.GetEnvironmentVariable("SHAPER_RING_PICTURES") is not { Length: > 0 } output) return;
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "table.md"), Table());
        File.WriteAllText(Path.Combine(output, "before-1920x1080.svg"), Render(1920, 1080, 1, before: true));
        File.WriteAllText(Path.Combine(output, "before-1280x720.svg"), Render(1280, 720, 1, before: true));
        File.WriteAllText(Path.Combine(output, "A-after-1920x1080-text100.svg"), Render(1920, 1080, 1, before: false));
        File.WriteAllText(Path.Combine(output, "A-after-1920x1080-text140.svg"), Render(1920, 1080, 1.4f, before: false));
        File.WriteAllText(Path.Combine(output, "A-after-1280x720-text140.svg"), Render(1280, 720, 1.4f, before: false));
        File.WriteAllText(Path.Combine(output, "A-after-1920x1080-text140-shapes.svg"), Render(1920, 1080, 1.4f, before: false, sector: 1, tile: 9));
        // HadToRegister's sub-ring complaint ("the text gets smaller and smaller"): Shapes at 100 %, before and after.
        File.WriteAllText(Path.Combine(output, "before-1920x1080-text100-shapes.svg"), Render(1920, 1080, 1, before: true, sector: 1, tile: 9));
        File.WriteAllText(Path.Combine(output, "A-after-1920x1080-text100-shapes.svg"), Render(1920, 1080, 1, before: false, sector: 1, tile: 9));
        // Shaper's own Text size on the Settings card, with 140 % picked while Kiln's Text size is 100 %.
        File.WriteAllText(Path.Combine(output, "settings-text-size.svg"), RenderSettings(140));
    }

    [Fact]
    public void Export_ring_groups_pictures_when_requested()
    {
        if (Environment.GetEnvironmentVariable("SHAPER_RING_GROUP_PICTURES") is not { Length: > 0 } output) return;
        Directory.CreateDirectory(output);
        const int Fill = 0, Shapes = 1, Ground = 2, Area = 6;
        // (file, section, group opened (-1: none), tile pointed at in the band (-1: the slice), what it shows)
        var shots = new (string File, int Sector, int Group, int Tile, string What)[]
        {
            ("1-main-ring-mark-area", Area, -1, -1, "the main ring, pointing at MARK AREA"),
            ("2-shapes-groups", Shapes, -1, 0, "Shapes: its two groups, Solids pointed at"),
            ("3-shapes-solids-open", Shapes, 0, 4, "Shapes → Solids open, Cylinder pointed at"),
            ("4-ground-groups", Ground, -1, 1, "Ground: its two groups, Area pointed at"),
            ("5-ground-area-open", Ground, 1, 3, "Ground → Area open, Raise pointed at"),
            ("6-fill-groups", Fill, -1, 1, "Fill & replace: its two groups, Walls & floors pointed at"),
            ("7-shapes-solids-wedge", Shapes, 0, 7, "Shapes → Solids open, Wedge pointed at"),
        };
        try
        {
            foreach (var shot in shots)
                foreach (var (w, h, percent) in new[] { (1920, 1080, 100), (1920, 1080, 140), (1280, 720, 140) })
                {
                    ShaperTextScale.Use(() => percent);
                    File.WriteAllText(Path.Combine(output, $"{shot.File}-{w}x{h}-text{percent}.svg"),
                        RenderGroups(w, h, percent / 100f, shot.Sector, shot.Group, shot.Tile, shot.What));
                }
        }
        finally { ShaperTextScale.Use(null); }
    }

    // ---------------------------------------------------------------- 1.6.0 (0843b6a), sizes times a Text size

    /// <summary>1.6.0's tile content (0843b6a), its sizes times <paramref name="ts"/>: the name shrinks to 104 units wide, then
    /// the whole stack shrinks to fit the wedge. Answers the rows and the name's and caption's drawn sizes.</summary>
    private static (ShaperRect Ready, ShaperRect Icon, ShaperRect Name, ShaperRect Caption, float NameSize, float CaptionSize, float ReadySize)
        Tile160(PaletteArc arc, string name, string caption, float ts)
    {
        const float icon = 26, gap = 3, pad = 4, textWidth = 104;
        float NameFont(string text, float size) => size * Math.Min(1, textWidth / Math.Max(.001f, M(text, size).Item1));
        float nameSize = NameFont(name, 14 * ts), captionSize = NameFont(caption, 10 * ts);
        var ready = RingTextFont.Measure(ShaperLocale.Get("panel.ring.ready"), 9 * ts);
        var title = RingTextFont.Measure(name, nameSize);
        var sub = RingTextFont.Measure(caption, captionSize);
        float width = Math.Max(icon, Math.Max(ready.Width, Math.Max(title.Width, sub.Width))) + 2 * pad;
        float height = ready.Height + icon + title.Height + sub.Height + 3 * gap + 2 * pad;
        var p = PaletteGeometry.Point((arc.Inner + arc.Outer) / 2, arc.CentreDegrees);
        bool Fits(float scale)
        {
            var b = new ShaperRect(p.X - width * scale / 2, p.Y - height * scale / 2, width * scale, height * scale);
            float x = Math.Clamp(0, b.X, b.Right), y = Math.Clamp(0, b.Y, b.Bottom);
            return x * x + y * y >= arc.Inner * arc.Inner &&
                arc.Contains(b.X, b.Y) && arc.Contains(b.Right, b.Y) && arc.Contains(b.X, b.Bottom) && arc.Contains(b.Right, b.Bottom);
        }
        float lo = 0, hi = 1;
        for (int i = 0; i < 24; i++) { float mid = (lo + hi) / 2; if (Fits(mid)) lo = mid; else hi = mid; }
        float fit = lo * .98f, top = p.Y - (height / 2 - pad) * fit;
        ShaperRect Row(float w, float h) { var b = new ShaperRect(p.X - w * fit / 2, top, w * fit, h * fit); top += (h + gap) * fit; return b; }
        return (Row(ready.Width, ready.Height), Row(icon, icon), Row(title.Width, title.Height), Row(sub.Width, sub.Height),
            nameSize * fit, captionSize * fit, 9 * ts * fit);
    }

    /// <summary>1.6.0's slice label: a 40-unit icon, the name 12 units under the slice's middle and the key 17 under that.</summary>
    private static (ShaperRect Icon, ShaperRect Title, ShaperRect Key) Slice160(int s, string title, string key, float ts)
    {
        var at = PaletteGeometry.Point((PaletteGeometry.InnerRadius + PaletteGeometry.OuterRadius) / 2, PaletteGeometry.SectorDegrees(s));
        var t = M(title, 15 * ts);
        var k = M(key, 12 * ts);
        return (new(at.X - 20, at.Y - 34, 40, 40), new(at.X - t.Item1 / 2, at.Y + 12, t.Item1, t.Item2), new(at.X - k.Item1 / 2, at.Y + 29, k.Item1, k.Item2));
    }

    private static string[] Wrap160(string text) => ShaperPanelWrap(text, 26).ToArray();
    private static IEnumerable<string> ShaperPanelWrap(string text, int width)
    {
        var line = new StringBuilder();
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.Length > 0 && line.Length + 1 + word.Length > width) { yield return line.ToString(); line.Clear(); }
            if (line.Length > 0) line.Append(' ');
            line.Append(word);
        }
        if (line.Length > 0) yield return line.ToString();
    }

    private static PaletteArc Slice(int s) =>
        new(PaletteGeometry.SectorDegrees(s), 360f / PaletteGeometry.Sectors, PaletteGeometry.InnerRadius, PaletteGeometry.OuterRadius);

    private static bool InDisc(ShaperRect r) =>
        new[] { (r.X, r.Y), (r.Right, r.Y), (r.X, r.Bottom), (r.Right, r.Bottom) }.All(p => p.Item1 * p.Item1 + p.Item2 * p.Item2 <= RingTextLayout.CentreRadius * RingTextLayout.CentreRadius);

    // ---------------------------------------------------------------- the table

    private static string Table()
    {
        var sb = new StringBuilder();
        sb.AppendLine("Measured with Liberation Sans as the game's font (RingTextFont); ring units are pixels at 1920×1080 before the ring's fit.");
        sb.AppendLine();
        sb.AppendLine("Ring unit (pixels per unit): " + string.Join(", ", new[] { (1920, 1080), (1280, 720) }.SelectMany(s => new[] { 1f, 1.2f, 1.4f }.Select(ts =>
            $"{s.Item1}×{s.Item2} at {ts:P0}: {N(new ShaperUiLayout(s.Item1, s.Item2, Math.Min(s.Item1 / 1920f, s.Item2 / 1080f), ts).Unit)}"))));
        sb.AppendLine();
        sb.AppendLine("### Each section and where its text overflows");
        sb.AppendLine();
        sb.AppendLine("1.6.0 = 1.6.0's layout if its text simply followed Text size (\"collides\" = the name runs into the key under it or out of the slice). A = this lane's layout. \"shrunk\" = drawn below the Text size to fit; \"2 lines\" / \"no caption\" / \"cut…\" = how A makes room.");
        sb.AppendLine();
        sb.AppendLine("| Section | Tools | Band | Text size | 1.6.0: slice name | 1.6.0: tool names shrunk (smallest) | A: slice name | A: tools on 2 lines / no caption / cut… |");
        sb.AppendLine("|---|---|---|---|---|---|---|---|");
        for (int s = 0; s < 8; s++)
        {
            var j = ShaperJobs.Ring[s];
            foreach (float ts in new[] { 1f, 1.2f, 1.4f })
            {
                string title = j.Title.ToUpperInvariant();
                var old = Slice160(s, title, j.Number.ToString(CultureInfo.InvariantCulture), ts);
                // Glyph height (one em), not the line box: 1.6.0's rows were set 17 units apart for a 15-unit name.
                var ink = old.Title with { Height = 15 * ts };
                bool oldFits = ArcRoom.Holds(Slice(s), ink, 0) && ink.Bottom <= old.Key.Y && ink.Y >= old.Icon.Bottom;
                int shrunk = 0; float least = float.MaxValue;
                int two = 0, noCaption = 0, cut = 0;
                for (int i = 0; i < j.FanCount; i++)
                {
                    var arc = PaletteGeometry.TileArc(s, i, j.FanCount);
                    var o = Tile160(arc, j.Fan[i].Label, RingTextScaleTests.Kind(j.Fan[i]), ts);
                    if (o.NameSize < 14 * ts * .97f) shrunk++;
                    least = Math.Min(least, o.NameSize);
                    var a = ToolArcContent.Layout(arc, j.Fan[i].Label, RingTextScaleTests.Kind(j.Fan[i]), M, ts);
                    if (a.NameLines.Count > 1) two++;
                    if (a.CaptionLine is null) noCaption++;
                    if (a.Shortened) cut++;
                }
                var label = RingTextLayout.Sector(s, j.RingTitle.ToUpperInvariant(), j.Number.ToString(CultureInfo.InvariantCulture), ts, M, j.RingTwoLines);
                string aName = label.Shortened ? "cut: " + string.Join(" / ", label.Title.Select(l => l.Text)) : label.Title.Count > 1 ? "2 lines" : "fits";
                string band = j.FanCount == 0 ? "–" : $"{j.FanCount * (PaletteGeometry.ToolDegrees + PaletteGeometry.ToolGapDegrees) - PaletteGeometry.ToolGapDegrees:0}°";
                string oldTiles = j.FanCount == 0 ? "–" : $"{shrunk} of {j.FanCount} ({N(least)} vs {N(14 * ts)})";
                string aTiles = j.FanCount == 0 ? "–" : $"{two} / {noCaption} / {cut}";
                sb.AppendLine($"| {j.Title} | {j.FanCount} | {band} | {ts:P0} | {(oldFits ? "fits" : "collides")} ({N(old.Title.Width)} wide) | {oldTiles} | {aName} | {aTiles} |");
            }
        }
        sb.AppendLine();
        sb.AppendLine("### The centre (every slice, tool and locked reason)");
        sb.AppendLine();
        sb.AppendLine("| Text size | 1.6.0: names wider than the disc | 1.6.0: description lines past the disc | 1.6.0: descriptions missing lines (no …) | A: names on 2 lines | A: descriptions cut… | A: caption or description left out |");
        sb.AppendLine("|---|---|---|---|---|---|---|");
        foreach (float ts in new[] { 1f, 1.2f, 1.4f })
        {
            int oldTitle = 0, oldLines = 0, oldDropped = 0, twoTitle = 0, cutText = 0, leftOut = 0, total = 0;
            foreach (var w in RingTextScaleTests.CentreWords())
            {
                total++;
                var t = M(w.Title, 22 * ts);
                if (!InDisc(new(-t.Item1 / 2, -32, t.Item1, t.Item2))) oldTitle++;
                var lines = Wrap160(w.Description);
                int shown = Math.Min(lines.Length, w.Locked ? 3 : 2);
                if (shown < lines.Length) oldDropped++;
                for (int i = 0; i < shown; i++)
                {
                    var d = M(lines[i], 15 * ts);
                    if (!InDisc(new(-d.Item1 / 2, -2 + i * 17 - (shown > 2 ? 6 : 0), d.Item1, d.Item2))) oldLines++;
                }
                var c = RingTextLayout.Centre(w.Caption, w.Title, w.Description, w.Key, w.Locked, ts, M);
                if (c.Title.Count > 1) twoTitle++;
                if (c.Description.Any(d => d.Text.EndsWith(RingWords.Ellipsis, StringComparison.Ordinal))) cutText++;
                if (c.Caption is null && w.Caption.Length > 0 || c.Description.Count == 0 && w.Description.Length > 0) leftOut++;
            }
            sb.AppendLine($"| {ts:P0} | {oldTitle} of {total} | {oldLines} | {oldDropped} of {total} | {twoTitle} of {total} | {cutText} of {total} | {leftOut} of {total} |");
        }
        sb.AppendLine();
        sb.AppendLine("At 100 %, the centre words A does not show whole (1.6.0 drew these lines past the disc's edge or left lines out):");
        sb.AppendLine();
        foreach (var w in RingTextScaleTests.CentreWords())
        {
            var c = RingTextLayout.Centre(w.Caption, w.Title, w.Description, w.Key, w.Locked, 1, M);
            if (!c.Shortened) continue;
            string shown = string.Join(" / ", c.Description.Select(d => d.Text));
            sb.AppendLine($"- {w.Title}{(w.Locked ? " (locked)" : "")}: caption {(c.Caption is null ? "left out" : "kept")}; \"{shown}\" for \"{w.Description}\"");
        }
        sb.AppendLine();
        sb.AppendLine("### Smallest tool name drawn at 100 %, per section (in NameText units: 1 = 14 units, the name's size)");
        sb.AppendLine();
        sb.AppendLine("| Section | Tools | 1.6.0, English | A, English | 1.6.0, Korean | A, Korean |");
        sb.AppendLine("|---|---|---|---|---|---|");
        var smallest = new Dictionary<(int, string), (float Old, float New)>();
        foreach (string language in new[] { "en-us", "ko-kr" })
        {
            using var scope = language == "en-us" ? null : ShaperLocale.Scope(JsonLocale.FromFolder(Path.Combine(TuningTests.FindRoot(), "locales"), language));
            for (int s = 0; s < 8; s++)
            {
                var j = ShaperJobs.Ring[s];
                float old = float.MaxValue, now = float.MaxValue;
                for (int i = 0; i < j.FanCount; i++)
                {
                    var arc = PaletteGeometry.TileArc(s, i, j.FanCount);
                    string kind = RingTextScaleTests.Kind(j.Fan[i]);
                    old = Math.Min(old, Tile160(arc, j.Fan[i].Label, kind, 1).NameSize);
                    now = Math.Min(now, ToolArcContent.Layout(arc, j.Fan[i].Label, kind, M, 1).NameSize);
                }
                smallest[(s, language)] = (old / ToolArcContent.NameText, now / ToolArcContent.NameText);
            }
        }
        for (int s = 0; s < 8; s++)
        {
            var j = ShaperJobs.Ring[s];
            if (j.FanCount == 0) continue;
            var (oe, ne) = smallest[(s, "en-us")];
            var (ok, nk) = smallest[(s, "ko-kr")];
            sb.AppendLine($"| {j.Title} | {j.FanCount} | {oe:0.00} | {ne:0.00} | {ok:0.00} | {nk:0.00} |");
        }
        sb.AppendLine();
        sb.AppendLine("### Pixel sizes on screen (slice name / tool name)");
        sb.AppendLine();
        sb.AppendLine("| Screen | Text size | 1.6.0 (ignores Text size) | A |");
        sb.AppendLine("|---|---|---|---|");
        foreach (var (w, h) in new[] { (1920, 1080), (1280, 720) })
            foreach (float ts in new[] { 1f, 1.2f, 1.4f })
            {
                float scale = Math.Min(w / 1920f, h / 1080f);
                float u0 = new ShaperUiLayout(w, h, scale).Unit, u1 = new ShaperUiLayout(w, h, scale, ts).Unit;
                sb.AppendLine($"| {w}×{h} | {ts:P0} | {N(15 * u0)} / {N(14 * u0)} px | {N(15 * ts * u1)} / {N(14 * ts * u1)} px |");
            }
        return sb.ToString();
    }

    // ---------------------------------------------------------------- pictures

    private static string Hex(Color c) => $"#{c.R:x2}{c.G:x2}{c.B:x2}";
    private static readonly Color Slate = new(47, 50, 69, 235), SlateDark = new(36, 38, 54, 240), Ink = new(255, 251, 236, 255),
        Sub = new(192, 205, 213, 255), Caption = new(214, 197, 166, 255), Gold = new(245, 197, 88, 255), Cream = new(214, 213, 198, 255),
        DarkInk = new(44, 47, 65, 255), Edge = new(176, 148, 92, 255);

    /// <summary>The ring open on <paramref name="sector"/>'s band with <paramref name="tile"/> under the pointer (the centre
    /// names it), the strip, the badge, a toast and the hint row.</summary>
    private static string Render(int width, int height, float ts, bool before, int sector = 2, int tile = 5)
    {
        float layoutTs = before ? 1 : ts;
        var l = new ShaperUiLayout(width, height, Math.Min(width / 1920f, height / 1080f), layoutTs);
        var svg = new Svg(width, height);
        float u = l.Unit;
        var job = ShaperJobs.Ring[sector];
        DrawSlices(svg, l, sector, before, layoutTs);
        // The band of the open job.
        for (int i = 0; i < job.FanCount; i++)
        {
            var arc = PaletteGeometry.TileArc(sector, i, job.FanCount);
            var v = job.Fan[i];
            bool focus = i == tile;
            svg.Arc(l, arc, u, focus ? Cream : Slate, focus ? Gold : Edge, focus ? 2.5f * u : u);
            var ink = focus ? DarkInk : Ink;
            string kind = RingTextScaleTests.Kind(v);
            if (before)
            {
                var o = Tile160(arc, v.Label, kind, 1);
                svg.Picture(l, o.Icon, u, v.Icon, ink);
                svg.TextTop(l, o.Name, v.Label, o.NameSize, u, ink);
                svg.TextTop(l, o.Caption, kind, o.CaptionSize, u, ink);
                if (i == 0) svg.TextTop(l, o.Ready, "READY", o.ReadySize, u, Gold);
            }
            else
            {
                var c = ToolArcContent.Layout(arc, v.Label, kind, M, ts);
                svg.Picture(l, c.Icon, u, v.Icon, ink);
                foreach (var line in c.NameLines) svg.TextTop(l, line.Bounds, line.Text, line.Size, u, ink);
                if (c.CaptionLine is { } cap) svg.TextTop(l, cap.Bounds, cap.Text, cap.Size, u, ink);
                if (i == 0) svg.TextTop(l, c.Ready, "READY", c.ReadySize, u, Gold);
            }
        }
        // The centre names the tool under the pointer.
        var hovered = job.Fan[tile];
        string caption = RingTextScaleTests.Kind(hovered).ToUpperInvariant();
        if (before) Centre160(svg, l, caption, hovered.Label, job.Description, job.Number.ToString(CultureInfo.InvariantCulture));
        else DrawCentre(svg, l, RingTextLayout.Centre(caption, hovered.Label, job.Description, job.Number.ToString(CultureInfo.InvariantCulture), false, ts, M));
        DrawHud(svg, l, layoutTs, hovered.Label, before);
        string what = before ? $"1.6.0 (0843b6a): the same at every Text size" : $"1.6.1 option A: Text size {ts:P0}";
        svg.Label(width, height, $"{what} · {width}×{height} · real layout code, Liberation Sans as the game's font; not a game screenshot");
        return svg.Finish();
    }

    private static void DrawSlices(Svg svg, ShaperUiLayout l, int open, bool before, float ts)
    {
        float u = l.Unit;
        svg.Circle(l.CentreX, l.CentreY, (PaletteGeometry.OuterRadius + 6) * u, null, Edge, u);
        for (int s = 0; s < 8; s++)
        {
            var j = ShaperJobs.Ring[s];
            bool lit = s == open;
            svg.Arc(l, new(PaletteGeometry.SectorDegrees(s), 45, PaletteGeometry.InnerRadius, PaletteGeometry.OuterRadius), u, lit ? Cream : Slate, new(24, 25, 36, 255), 2 * u);
            var ink = lit ? DarkInk : Ink;
            string title = j.Title.ToUpperInvariant(), key = j.Number.ToString(CultureInfo.InvariantCulture);
            if (before)
            {
                var o = Slice160(s, title, key, 1);
                svg.Picture(l, o.Icon, u, j.Icon, ink);
                svg.TextTop(l, o.Title, title, 15, u, ink);
                svg.TextTop(l, o.Key, key, 12, u, ink);
            }
            else
            {
                var label = RingTextLayout.Sector(s, j.RingTitle.ToUpperInvariant(), key, ts, M, j.RingTwoLines);
                svg.Picture(l, label.Icon, u, j.Icon, ink);
                foreach (var line in label.Title) svg.TextTop(l, line.Bounds, line.Text, line.Size, u, ink);
                if (label.Key is { } k) svg.TextTop(l, k.Bounds, k.Text, k.Size, u, ink);
            }
        }
        svg.Circle(l.CentreX, l.CentreY, PaletteGeometry.OuterRadius * u, null, Edge, 2.5f * u);
        svg.Circle(l.CentreX, l.CentreY, RingTextLayout.CentreRadius * u, SlateDark, Edge, 2 * u);
    }

    private static void DrawCentre(Svg svg, ShaperUiLayout l, CentreLayout c)
    {
        float u = l.Unit;
        if (c.Caption is { } cap) svg.TextTop(l, cap.Bounds, cap.Text, cap.Size, u, Caption);
        foreach (var t in c.Title) svg.TextTop(l, t.Bounds, t.Text, t.Size, u, Ink);
        foreach (var d in c.Description) svg.TextTop(l, d.Bounds, d.Text, d.Size, u, Sub);
        if (c.KeyCap is { } box && c.Key is { } key)
        {
            svg.Box(new(l.CentreX + box.X * u, l.CentreY + box.Y * u, box.Width * u, box.Height * u), Cream, Cream);
            svg.TextTop(l, key.Bounds, key.Text, key.Size, u, DarkInk);
        }
    }

    private static void Centre160(Svg svg, ShaperUiLayout l, string caption, string title, string description, string key)
    {
        float u = l.Unit;
        ShaperRect Line(string text, float size, float y) { var m = M(text, size); return new(-m.Item1 / 2, y, m.Item1, m.Item2); }
        svg.TextTop(l, Line(caption, 12, -52), caption, 12, u, Caption);
        svg.TextTop(l, Line(title, 22, -32), title, 22, u, Ink);
        var lines = Wrap160(description);
        for (int i = 0; i < Math.Min(2, lines.Length); i++) svg.TextTop(l, Line(lines[i], 15, -2 + 17 * i), lines[i], 15, u, Sub);
        var k = M(key, 15);
        float half = Math.Max(13, k.Item1 / 2 + 8);
        svg.Box(new(l.CentreX - half * u, l.CentreY + 40 * u, 2 * half * u, 26 * u), Cream, Cream);
        svg.TextTop(l, Line(key, 15, 43), key, 15, u, DarkInk);
    }

    private static void DrawHud(Svg svg, ShaperUiLayout l, float ts, string tool, bool before)
    {
        float hu = l.HudUnit, g = ShaperTextScale.Grow(ts);
        int width = (int)svg.Width, height = (int)svg.Height;
        // the tool strip, as DrawToolStrip lays it out
        var b = l.Strip;
        svg.Box(b, SlateDark, Edge);
        string settingsKey = "G · Tool settings", toolsKey = "Tab · Pick tools", settings = "Size 4 · Strength 60 % · Soft edge";
        float legend = Math.Max(RingTextFont.Width(settingsKey, 15 * ts * hu), RingTextFont.Width(toolsKey, 12 * ts * hu)) + 14 * hu;
        float room = Math.Max(0, b.Right - legend - 16 * hu - (b.X + 40 * hu));
        svg.Text(b.X + 40 * hu, b.Y + 8 * g * hu, RingWords.Shorten(tool, 16 * ts * hu, room, M), 16 * ts * hu, Gold, "start");
        svg.Text(b.X + 40 * hu, b.Y + 29 * g * hu, RingWords.Shorten(settings, 13 * ts * hu, room, M), 13 * ts * hu, Sub, "start");
        svg.Text(b.Right - 14 * hu, b.Y + 10 * g * hu, settingsKey, 15 * ts * hu, Ink, "end");
        svg.Text(b.Right - 14 * hu, b.Y + 30 * g * hu, toolsKey, 12 * ts * hu, Sub, "end");
        svg.Circle(b.X + 22 * hu, b.Y + b.Height / 2, 4.5f * hu, Gold, Gold, 0);
        // the badge and a toast
        string badge = ShaperModeText.Badge(tool), leave = ShaperLocale.Get("badge.leave");
        var bd = ShaperModeHud.LayBadge(width, hu, RingTextFont.Width(badge, ShaperModeHud.TextSize * ts * hu), RingTextFont.Width("T", ShaperModeHud.KeySize * ts * hu),
            RingTextFont.Width(leave, ShaperModeHud.KeySize * ts * hu), ts);
        float bu = (bd.Icon.Y1 - bd.Icon.Y0) / 28;
        svg.Box(new(bd.Box.X0, bd.Box.Y0, bd.Box.X1 - bd.Box.X0, bd.Box.Y1 - bd.Box.Y0), new(24, 26, 38, 255), new(214, 172, 92, 255));
        svg.Glyph(bd.Icon.X0, bd.Icon.Y0, bd.Icon.X1 - bd.Icon.X0, "wand", Ink);
        svg.Text(bd.Text.X0, (bd.Text.Y0 + bd.Text.Y1) / 2 - ShaperModeHud.TextSize * ts * bu * .6f, badge, ShaperModeHud.TextSize * ts * bu, Ink, "start");
        svg.Box(new(bd.Key.X0, bd.Key.Y0, bd.Key.X1 - bd.Key.X0, bd.Key.Y1 - bd.Key.Y0), new(236, 228, 206, 255), new(236, 228, 206, 255));
        svg.Text((bd.Key.X0 + bd.Key.X1) / 2, (bd.Key.Y0 + bd.Key.Y1) / 2 - ShaperModeHud.KeySize * ts * bu * .6f, "T", ShaperModeHud.KeySize * ts * bu, DarkInk);
        svg.Text(bd.Leave.X0, (bd.Leave.Y0 + bd.Leave.Y1) / 2 - ShaperModeHud.KeySize * ts * bu * .6f, leave, ShaperModeHud.KeySize * ts * bu, Sub, "start");
        string toastText = tool + " ready";
        var t = ShaperModeHud.LayToast(width, hu, RingTextFont.Width(toastText, ShaperModeHud.ToastSize * ts * hu), ts);
        svg.Box(new(t.X0, t.Y0, t.X1 - t.X0, t.Y1 - t.Y0), new(24, 26, 38, 255), new(236, 120, 44, 255));
        svg.Text(width / 2f, (t.Y0 + t.Y1) / 2 - ShaperModeHud.ToastSize * ts * hu * .6f, toastText, ShaperModeHud.ToastSize * ts * hu, Ink);
        // the hint row
        var row = new ShaperHintRow([ShaperHint.Press("Tab", "Release to pick"), ShaperHint.Press("Esc", "Close")], null);
        foreach (var p in ShaperHintBoard.Lay(row, width, height, hu, RingTextFont.Width, ts))
        {
            if (p.Piece is HintPiece.Backing or HintPiece.StatusBacking) svg.Box(new(p.X0, p.Y0, p.X1 - p.X0, p.Y1 - p.Y0), new(14, 16, 26, 255), new(14, 16, 26, 255));
            else if (p.Piece == HintPiece.Key)
            {
                svg.Box(new(p.X0, p.Y0, p.X1 - p.X0, p.Y1 - p.Y0), new(236, 228, 206, 255), new(236, 228, 206, 255));
                svg.Text((p.X0 + p.X1) / 2, (p.Y0 + p.Y1) / 2 - p.Size * .6f, p.Text, p.Size, DarkInk);
            }
            else if (p.Piece is HintPiece.Label or HintPiece.Status) svg.Text(p.X0, (p.Y0 + p.Y1) / 2 - p.Size * .6f, p.Text, p.Size, Ink, "start");
        }
    }

    // ---------------------------------------------------------------- ring-groups (1.7.0)

    /// <summary>The ring as a real panel shows it after the gestures: Tab held, the pointer on <paramref name="sector"/>'s
    /// slice, on its group <paramref name="group"/> and Tab let go (the group opens in the band), then on band tile
    /// <paramref name="tile"/>. The band's tiles, the slices and the centre come from the panel's own layout
    /// (RingTextNow, CentreLayoutNow, RingBands), with the Text size the panel reads.</summary>
    private static string RenderGroups(int width, int height, float ts, int sector, int group, int tile, string what)
    {
        long now = 1000;
        using var panel = new ShaperPanel(new PanelSessionTests.Session()) { Clock = () => now };
        static (float X, float Y) On(int s, int g, int t) => PaletteGeometry.Point(PaletteGeometry.ToolRadius, RingBands.Arc(s, g, t).CentreDegrees);
        var slice = PaletteGeometry.Point(180, PaletteGeometry.SectorDegrees(sector));
        panel.TabDown();
        panel.PalettePointer(slice.X, slice.Y);
        if (group >= 0)
        {
            var g = On(sector, -1, group);
            panel.PalettePointer(g.X, g.Y);
            panel.TabUp();
            now += 1000;
            panel.PalettePointer(slice.X, slice.Y);
        }
        int level = panel.Palette.BandGroup(sector);
        if (tile >= 0) { var t = On(sector, level, tile); panel.PalettePointer(t.X, t.Y); }
        var l = new ShaperUiLayout(width, height, Math.Min(width / 1920f, height / 1080f), ts);
        var svg = new Svg(width, height);
        float u = l.Unit;
        var job = ShaperJobs.Ring[sector];
        DrawSlices(svg, l, sector, before: false, ts);
        for (int i = 0; i < RingBands.Count(sector, level); i++)
        {
            var arc = RingBands.Arc(sector, level, i);
            var kind = RingBands.Tile(sector, level, i);
            bool focus = i == tile;
            svg.Arc(l, arc, u, focus ? Cream : Slate, focus ? Gold : Edge, focus ? 2.5f * u : u);
            var c = panel.RingTextNow(sector, level, i, M).Tile;
            var ink = focus ? DarkInk : Ink;
            string picture = kind.Kind switch
            {
                BandTileKind.Tool => job.Fan[kind.Index].Icon,
                BandTileKind.Group => job.Fan[RingBands.Tools(sector, kind.Index)[0]].Icon,
                _ => "back",
            };
            svg.Picture(l, c.Icon, u, picture, ink);
            foreach (var line in c.NameLines) svg.TextTop(l, line.Bounds, line.Text, line.Size, u, ink);
            if (c.CaptionLine is { } cap) svg.TextTop(l, cap.Bounds, cap.Text, cap.Size, u, ink);
        }
        DrawCentre(svg, l, panel.CentreLayoutNow(M));
        DrawHud(svg, l, ts, "Raise area", before: false);
        svg.Label(width, height, GroupsPictureLabel(what, ts, width, height));
        return svg.Finish();
    }

    /// <summary>The groups pictures' footer. They are shown to players, so they name no version.</summary>
    internal static string GroupsPictureLabel(string what, float ts, int width, int height) =>
        $"Tool ring groups: {what} · Text size {ts:P0} · {width}×{height} · real layout code, Liberation Sans as the game's font; not a game screenshot";

    /// <summary>The Settings card's first page with Shaper's Text size picker: its heading, a chip per step (the card's own
    /// words and steps, <see cref="ShaperTextScale.Steps"/>; <paramref name="picked"/> lit), its note, and the section after it.
    /// Drawn at 100 % on a 1920×1080 screen; Kiln's own widgets are approximated, not the game's pixels.</summary>
    private static string RenderSettings(int picked)
    {
        const int width = 760, height = 470;
        var svg = new Svg(width, height);
        var card = new ShaperRect(40, 40, 680, 380);
        svg.Box(card, SlateDark, Edge);
        float x0 = card.X + 24, right = card.Right - 24, y = card.Y + 20;
        // the pages (Display · Saving · Kept), Display chosen
        float px = x0;
        for (int i = 0; i < TabCardControls.SettingsPages.Length; i++)
        {
            string page = TabCardControls.SettingsPages[i];
            float w = RingTextFont.Width(page, 15) + 28;
            svg.Box(new(px, y, w, 30), i == 0 ? Cream : Slate, i == 0 ? Gold : Edge);
            svg.Text(px + w / 2, y + 7, page, 15, i == 0 ? DarkInk : Ink);
            px += w + 8;
        }
        y += 50;
        void Heading(string words)
        {
            svg.Text(x0, y, words, 16, Caption, "start");
            float w = RingTextFont.Width(words, 16) + 12;
            svg.Box(new(x0 + w, y + 10, right - x0 - w, 1), Edge, Edge);
            y += 30;
        }
        Heading(ShaperLocale.Get("panel.settings.text_heading"));
        float cx = x0;
        foreach (int step in ShaperTextScale.Steps)
        {
            string label = step == 0 ? ShaperLocale.Get("panel.settings.text_same") : ShaperLocale.Get("panel.settings.text_step", step);
            float w = RingTextFont.Width(label, 15) + 30;
            if (cx + w > right) { cx = x0; y += 40; }
            bool lit = step == picked;
            svg.Box(new(cx, y, w, 32), lit ? Cream : Slate, lit ? Gold : Edge);
            svg.Text(cx + w / 2, y + 8, label, 15, lit ? DarkInk : Ink);
            cx += w + 8;
        }
        y += 46;
        foreach (string line in RingWords.Wrap(ShaperLocale.Get("panel.settings.text_note", 100), 14, [right - x0, right - x0, right - x0], M, out _))
        {
            svg.Text(x0, y, line, 14, Sub, "start");
            y += 19;
        }
        y += 18;
        Heading(ShaperLocale.Get("panel.settings.preview_heading"));
        svg.Text(x0, y, ShaperLocale.Get("panel.settings.preview_detail"), 15, Ink, "start");
        svg.Box(new(x0 + 180, y + 6, right - x0 - 260, 6), Slate, Edge);
        svg.Circle(x0 + 180 + (right - x0 - 260) * .2f, y + 9, 9, Cream, Gold, 1.5f);
        svg.Text(right, y, "2000", 15, Ink, "end");
        y += 34;
        svg.Text(x0, y, ShaperLocale.Get("panel.settings.hologram"), 15, Ink, "start");
        svg.Label(width, height, "Shaper's Settings card, Text size picker (140% picked, Kiln at 100%) · Kiln's widgets approximated; not a game screenshot");
        return svg.Finish();
    }

    private sealed class Svg
    {
        private readonly StringBuilder text;
        public float Width { get; }
        public float Height { get; }
        public Svg(int width, int height)
        {
            Width = width; Height = height;
            text = new(FormattableString.Invariant($"<svg xmlns='http://www.w3.org/2000/svg' width='{width}' height='{height}' viewBox='0 0 {width} {height}'><rect width='100%' height='100%' fill='#172b34'/><g font-family='Liberation Sans'>"));
        }
        public void Box(ShaperRect b, Color fill, Color edge) => text.Append($"<rect x='{N(b.X)}' y='{N(b.Y)}' width='{N(b.Width)}' height='{N(b.Height)}' rx='3' fill='{Hex(fill)}' stroke='{Hex(edge)}'/>");
        public void Circle(float x, float y, float r, Color? fill, Color edge, float line) =>
            text.Append($"<circle cx='{N(x)}' cy='{N(y)}' r='{N(r)}' fill='{(fill is { } f ? Hex(f) : "none")}' stroke='{Hex(edge)}' stroke-width='{N(line)}'/>");
        /// <summary>Top-origin text (RenderDraw's), anchored at <paramref name="x"/>.</summary>
        public void Text(float x, float y, string value, float size, Color ink, string anchor = "middle") =>
            text.Append($"<text x='{N(x)}' y='{N(y)}' font-size='{N(size)}' dominant-baseline='text-before-edge' text-anchor='{anchor}' fill='{Hex(ink)}'>{System.Security.SecurityElement.Escape(value)}</text>");
        /// <summary>A ring line: its bounds in ring units, centred on them, as the panel draws it.</summary>
        public void TextTop(ShaperUiLayout l, ShaperRect b, string value, float size, float u, Color ink) =>
            Text(l.CentreX + (b.X + b.Width / 2) * u, l.CentreY + b.Y * u, value, size * u, ink);
        public void Picture(ShaperUiLayout l, ShaperRect b, float u, string id, Color ink) => Glyph(l.CentreX + b.X * u, l.CentreY + b.Y * u, b.Width * u, id, ink);
        public void Glyph(float x, float y, float size, string id, Color ink)
        {
            if (size <= 0) return;
            // A shape's tile shows the shape's own model, as VariantPicture does.
            var shape = id.StartsWith("shape.", StringComparison.Ordinal) ? ShapeChoices.All.FirstOrDefault(s => "shape." + (s.Masonry?.ToString() ?? s.Id) == id) : null;
            // A fill tool without a glyph shows its painted picture, as VariantPicture does (op.set, op.walls…).
            byte[] png = shape is not null ? ShaperPanel.ShapeThumbnail(shape)
                : id.StartsWith("op.", StringComparison.Ordinal) && !PanelArt.HasGlyph(id) ? PanelArt.OpPicture(id["op.".Length..])
                : PanelArt.Glyph(id, ink.R, ink.G, ink.B);
            text.Append($"<image x='{N(x)}' y='{N(y)}' width='{N(size)}' height='{N(size)}' href='data:image/png;base64,{Convert.ToBase64String(png)}'/>");
        }
        public void Arc(ShaperUiLayout layout, PaletteArc arc, float unit, Color fill, Color edge, float line)
        {
            var points = new List<string>();
            void Point(float radius, float angle) { var p = PaletteGeometry.Point(radius, angle); points.Add($"{N(layout.CentreX + p.X * unit)},{N(layout.CentreY + p.Y * unit)}"); }
            for (int i = 0; i <= 12; i++) Point(arc.Outer, arc.Start + arc.SweepDegrees * i / 12);
            for (int i = 12; i >= 0; i--) Point(arc.Inner, arc.Start + arc.SweepDegrees * i / 12);
            text.Append($"<polygon points='{string.Join(" ", points)}' fill='{Hex(fill)}' stroke='{Hex(edge)}' stroke-width='{N(line)}'/>");
        }
        public void Label(int width, int height, string value) =>
            text.Append($"<text x='{N(width / 2f)}' y='{N(height - 14f)}' font-size='{N(Math.Max(11, height / 70f))}' text-anchor='middle' fill='#8fa3ad'>{System.Security.SecurityElement.Escape(value)}</text>");
        public string Finish() => text.Append("</g></svg>").ToString();
    }
}
