namespace KilnShaper.Panel;

/// <summary>Tool-band content in ring units, with top-origin text bounds shared by drawing and offline evidence.</summary>
internal sealed class ToolArcContent
{
    public ShaperRect Ready { get; private init; }
    public ShaperRect Icon { get; private init; }
    public ShaperRect Name { get; private init; }
    public ShaperRect Caption { get; private init; }
    public float ReadySize { get; private init; } = 9;
    public float NameSize { get; private init; } = 14;
    public float CaptionSize { get; private init; } = 10;

    public static ToolArcContent Layout(PaletteArc arc, string name, string caption, Func<string, float, (float Width, float Height)> measure)
    {
        const float icon = 26, gap = 3, pad = 4, textWidth = 104;
        float NameFont(string text, float size) => size * Math.Min(1, textWidth / Math.Max(.001f, measure(text, size).Width));
        float nameSize = NameFont(name, 14), captionSize = NameFont(caption, 10);
        var ready = measure(ShaperLocale.Get("panel.ring.ready"), 9);
        var title = measure(name, nameSize);
        var sub = measure(caption, captionSize);
        float width = Math.Max(icon, Math.Max(ready.Width, Math.Max(title.Width, sub.Width))) + 2 * pad;
        float height = ready.Height + icon + title.Height + sub.Height + 3 * gap + 2 * pad;
        var p = PaletteGeometry.Point((arc.Inner + arc.Outer) / 2, arc.CentreDegrees);
        // The outer circle and wedge half-planes are convex; check corners. The inner circle needs the nearest point
        // of the rectangle as well, since its middle can cut the hole even when all four corners are in the band.
        bool Fits(float scale)
        {
            var b = new ShaperRect(p.X - width * scale / 2, p.Y - height * scale / 2, width * scale, height * scale);
            float x = Math.Clamp(0, b.X, b.Right), y = Math.Clamp(0, b.Y, b.Bottom);
            return x * x + y * y >= arc.Inner * arc.Inner &&
                arc.Contains(b.X, b.Y) && arc.Contains(b.Right, b.Y) && arc.Contains(b.X, b.Bottom) && arc.Contains(b.Right, b.Bottom);
        }
        float lo = 0, hi = 1;
        for (int i = 0; i < 24; i++)
        {
            float mid = (lo + hi) / 2;
            if (Fits(mid)) lo = mid; else hi = mid;
        }
        float fit = lo * .98f; // Leave a visible inset and avoid floating-point edge hits during unfolding.
        float top = p.Y - (height / 2 - pad) * fit;
        ShaperRect Row(float w, float h)
        {
            var b = new ShaperRect(p.X - w * fit / 2, top, w * fit, h * fit);
            top += (h + gap) * fit;
            return b;
        }
        return new()
        {
            Ready = Row(ready.Width, ready.Height),
            Icon = Row(icon, icon),
            Name = Row(title.Width, title.Height),
            Caption = Row(sub.Width, sub.Height),
            ReadySize = 9 * fit, NameSize = nameSize * fit, CaptionSize = captionSize * fit,
        };
    }
}
