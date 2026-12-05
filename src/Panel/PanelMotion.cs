using Kiln;
using KilnShaper.Client;

namespace KilnShaper.Panel;

/// <summary>Visual state only. PaletteGeometry always hit-tests the final layout, even during a fast flick's first frame.</summary>
internal sealed class PanelMotion
{
    public UiTween Open { get; } = new();
    public UiTween Strip { get; } = new();
    public UiTween ArcReveal { get; } = new();
    public UiTween ArcAngle { get; } = new(-90);
    public UiTween ArcCount { get; } = new(6);
    public UiTween[] Slice { get; } = Enumerable.Range(0, 8).Select(_ => new UiTween()).ToArray();
    public UiTween[] Contents { get; } = Enumerable.Range(0, 8).Select(_ => new UiTween()).ToArray();
    public UiTextMotion StripTitle { get; } = new();
    public UiTextMotion StripSettings { get; } = new();
    private readonly Dictionary<string, UiTween> tool = [];
    private bool hadArc;
    private int arcTarget = -1;
    public void Update(long now, bool open, PaletteHover hover, bool strip)
    {
        Open.To(open ? 1 : 0, now, ShaperUiMotion.OpenMs);
        Strip.To(strip ? 1 : 0, now, ShaperUiMotion.OpenMs);
        int sector = open ? hover.Sector : -1;
        int count = sector >= 0 ? ShaperJobs.Ring[sector].FanCount : 0;
        for (int i = 0; i < 8; i++)
        {
            Slice[i].To(sector == i ? 1 : 0, now);
            Contents[i].To(sector == i && count > 0 ? 1 : 0, now, ShaperUiMotion.ArcMs);
        }
        if (count > 0)
        {
            float angle = PaletteGeometry.SectorDegrees(sector);
            // Invisible state can be seeded without a visible pop; all subsequent moves retarget from the current angle.
            if (!hadArc || ArcReveal.At(now) < .001f) { ArcAngle.Snap(angle); ArcCount.Snap(count); }
            else if (arcTarget != sector)
            { ArcAngle.To(ShaperUiMotion.NearestAngle(ArcAngle.At(now), angle), now, ShaperUiMotion.ArcMs); ArcCount.To(count, now, ShaperUiMotion.ArcMs); }
            hadArc = true; arcTarget = sector;
        }
        ArcReveal.To(count > 0 ? 1 : 0, now, ShaperUiMotion.ArcMs);
    }
    public float Tool(string id, bool lit, long now)
    {
        if (!tool.TryGetValue(id, out var tween)) tool[id] = tween = new();
        tween.To(lit ? 1 : 0, now); return tween.At(now);
    }
    public static Color Fade(Color c, float alpha) => new(c.R, c.G, c.B, (byte)Math.Clamp(c.A * alpha, 0, 255));
    public static Color Mix(Color a, Color b, float t) => new((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t),
        (byte)(a.B + (b.B - a.B) * t), (byte)(a.A + (b.A - a.A) * t));
}
