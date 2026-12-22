using System.Globalization;
using Kiln;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using CoreCurve = KilnShaper.Core.Selections.Curve;

namespace KilnShaper.Panel;

/// <summary>s7-curve: the Area page's Curve part. Round or flat as two picks, the thickness on sliders (sent while dragging,
/// a few times a second), and the loop, last-point and start-over buttons. Clicks in the world place the points.</summary>
public sealed partial class ShaperPanel
{
    private readonly CurveSliders curveSliders = new();
    /// <summary>The Curve part's sliders (the host tests).</summary>
    internal CurveSliders CurveThickness => curveSliders;

    /// <summary>Panel's tick: sends a thickness that waits. Not in the card's draw, or the last value of a slider let go just
    /// before the card closed would be sent only when it opens again. Before the tick empties the queue, so it goes out now.</summary>
    private void TickCurve()
    {
        if (session.Connected && curveSliders.Due(Environment.TickCount64) is { } send) RequestFromUi("curve", send);
    }

    private void DrawCurveArea(UiDraw ui, UiKit k)
    {
        var s = session.Selection;
        var held = s.Selection is { Shape: SelectionShape.Curve, Curve: { } c } ? c : null;
        var look = CurveLook.Of(held, curveSliders.Section);
        if (held is null)
            PanelLayout.Note(ui, ShaperLocale.Get("panel.curve.how_first"));
        else
        {
            PanelLayout.Note(ui, CurveLook.Status(held, s.Cells));
            PanelLayout.Note(ui, ShaperLocale.Get("panel.curve.how"));
        }
        ui.SectionDivider(ShaperLocale.Get("panel.curve.shape_heading"));
        if (Chip(ui, "curve.round", ShaperLocale.Get("panel.curve.round"), !look.Flat)) { curveSliders.Section = "round"; RequestFromUi("curve", new ShaperArgs().Set("#0", "round")); }
        if (Chip(ui, "curve.flat", ShaperLocale.Get("panel.curve.flat"), look.Flat, beside: true)) { curveSliders.Section = "flat"; RequestFromUi("curve", new ShaperArgs().Set("#0", "flat")); }
        long now = Environment.TickCount64;
        curveSliders.Adopt(look, now);
        if (look.Flat)
        {
            float w = (float)curveSliders.Width, h = (float)curveSliders.Height;
            if (TabCardControls.Number(ui, k, "curve.width", ShaperLocale.Get("panel.curve.width"), ref w, (float)CoreCurve.MinWidth, (float)CoreCurve.MaxWidth, 1, "%.0f"))
                curveSliders.Change("width", MathF.Round(w), now);
            if (TabCardControls.Number(ui, k, "curve.height", ShaperLocale.Get("panel.curve.height"), ref h, (float)CoreCurve.MinHeight, (float)CoreCurve.MaxHeight, 1, "%.0f"))
                curveSliders.Change("height", MathF.Round(h), now);
        }
        else
        {
            float r = (float)curveSliders.Radius;
            if (TabCardControls.Number(ui, k, "curve.radius", ShaperLocale.Get("panel.curve.radius"), ref r, (float)CoreCurve.MinRadius, (float)CoreCurve.MaxRadius, 0.5f, "%.1f"))
                curveSliders.Change("radius", MathF.Round(r * 2) / 2, now);
        }
        if (cellSize > 0) PanelLayout.Note(ui, CurveLook.Metres(look.Flat, curveSliders.Radius, curveSliders.Width, curveSliders.Height, cellSize));
        ui.SectionDivider(ShaperLocale.Get("panel.curve.points_heading"));
        int points = held?.Points.Count ?? 0;
        bool closed = held?.Closed == true;
        if (points < 3) PanelLayout.Note(ui, points == 0 ? ShaperLocale.Get("panel.curve.no_points", ShaperLocale.Key("settings")) : points == 2 ? ShaperLocale.Get("panel.curve.one_more") : ShaperLocale.Get("panel.curve.more", 3 - points));
        if (Chip(ui, "curve.loop", closed ? ShaperLocale.Get("panel.curve.open_loop") : ShaperLocale.Get("panel.curve.close_loop"), closed, disabled: points < 3))
            RequestFromUi("curve", new ShaperArgs().Set("#0", closed ? "open" : "close"));
        if (Chip(ui, "curve.undo", ShaperLocale.Get("panel.curve.undo"), disabled: points == 0, beside: true)) RequestFromUi("curve", new ShaperArgs().Set("#0", "undo"));
        if (Chip(ui, "curve.clear", ShaperLocale.Get("panel.curve.clear"), disabled: points == 0, beside: true)) { Drop(); RequestFromUi("curve", new ShaperArgs().Set("#0", "clear")); }
        ui.SectionDivider(ShaperLocale.Get("panel.curve.path_heading"));
        PanelLayout.Note(ui, ShaperLocale.Get("panel.curve.path_note"));
        if (Chip(ui, "curve.make_path", ShaperLocale.Get("panel.curve.make_path"), disabled: points == 0))
            Choose("fill", "fill.path");
        // protect-scope (Wulfhram, 12-21): the curve only marks where; say how to build the road or wall, with a button for it,
        // and (admins) where the switch for Flame Altars and full chests is: on the card of the tool used, not here.
        ui.SectionDivider(ShaperLocale.Get("panel.curve.build_heading"));
        PanelLayout.Note(ui, ShaperLocale.Get("panel.curve.build_note"));
        if (Chip(ui, "curve.fill", ShaperLocale.Get("panel.curve.fill_it"), disabled: points == 0))
            Choose("fill", "fill.set");
        if (session.Grant.Admin) PanelLayout.Note(ui, ShaperLocale.Get("panel.curve.protected_note"));
    }
}

/// <summary>What the Curve part shows for the curve held (or the next one): round or flat and its thickness.</summary>
/// <param name="Flat">A flat road or wall (else a round tube).</param>
public readonly record struct CurveLook(bool Flat, double Radius, double Width, double Height)
{
    /// <summary>The held curve's look; without one, the section picked last (<paramref name="picked"/>: "round" or
    /// "flat") with the default thickness.</summary>
    public static CurveLook Of(CurveWire? held, string? picked) => held is not null
        ? new(held.Section == (byte)Core.Selections.CurveSection.Flat, held.Radius, held.Width, held.Height)
        : new(picked == "flat", CoreCurve.DefaultRadius, CoreCurve.DefaultWidth, CoreCurve.DefaultHeight);

    /// <summary>"5 points · open loop · 1,234 cells".</summary>
    public static string Status(CurveWire held, long cells) => ShaperLocale.Get("panel.curve.status",
        held.Points.Count == 1 ? ShaperLocale.Get("tools.curve.describe.point") : ShaperLocale.Get("tools.curve.describe.points", held.Points.Count),
        held.Closed ? ShaperLocale.Get("panel.curve.state_loop") : ShaperLocale.Get("panel.curve.state_open"), cells);

    /// <summary>"1.5 m across" for a round curve, "3 m wide and 0.5 m tall" for a flat one.</summary>
    public static string Metres(bool flat, double radius, double width, double height, double cellSize) => flat
        ? ShaperLocale.Get("panel.curve.metres_flat", width * cellSize, height * cellSize)
        : ShaperLocale.Get("panel.curve.metres_round", radius * 2 * cellSize);
}

/// <summary>The Curve part's sliders: they follow the held curve until the player drags one, then send the new value at
/// most every <see cref="IntervalMs"/> while dragging and once more when it settles. Pure: the tests drive it with a clock
/// in milliseconds.</summary>
public sealed class CurveSliders
{
    /// <summary>The least time between two sends while dragging.</summary>
    // 4 a second: under the slowest default brush-stroke rate (5 a second), which paces curve edits on the server.
    public const long IntervalMs = 250;

    private readonly Dictionary<string, double> waiting = new(StringComparer.Ordinal);
    private long sentAt = long.MinValue / 2, changedAt = long.MinValue / 2;

    /// <summary>The radius shown.</summary>
    public double Radius { get; private set; } = CoreCurve.DefaultRadius;

    /// <summary>The width shown.</summary>
    public double Width { get; private set; } = CoreCurve.DefaultWidth;

    /// <summary>The height shown.</summary>
    public double Height { get; private set; } = CoreCurve.DefaultHeight;

    /// <summary>The section picked last ("round" or "flat"), for the next curve.</summary>
    public string? Section { get; set; }

    /// <summary>Shows <paramref name="look"/>'s thickness unless the player is dragging (a change not yet answered).</summary>
    public void Adopt(CurveLook look, long now)
    {
        if (waiting.Count > 0 || now - changedAt < IntervalMs * 4) return;
        (Radius, Width, Height) = (look.Radius, look.Width, look.Height);
    }

    /// <summary>A slider moved to <paramref name="value"/> (<paramref name="key"/>: radius, width or height).</summary>
    public void Change(string key, double value, long now)
    {
        switch (key)
        {
            case "radius": if (value == Radius) return; Radius = value; break;
            case "width": if (value == Width) return; Width = value; break;
            case "height": if (value == Height) return; Height = value; break;
            default: return;
        }
        waiting[key] = value;
        changedAt = now;
    }

    /// <summary>Drops a change not sent yet (another world).</summary>
    public void Forget() => waiting.Clear();

    /// <summary>The <c>curve</c> arguments to send now, or null (nothing changed, or the last send was too recent).</summary>
    public ShaperArgs? Due(long now)
    {
        if (waiting.Count == 0 || now - sentAt < IntervalMs) return null;
        var args = new ShaperArgs();
        foreach (var (k, v) in waiting) args.Set(k, v);
        waiting.Clear();
        sentAt = now;
        return args;
    }
}
