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

    private (CurveWire? Held, long Cells, int Words, string Text) curveStatus = (null, 0, -1, "");

    private void DrawCurveArea(UiDraw ui, UiKit k)
    {
        var s = session.Selection;
        var held = s.Selection is { Shape: SelectionShape.Curve, Curve: { } c } ? c : null;
        var look = CurveLook.Of(held, curveSliders.Section);
        int points = held?.Points.Count ?? 0;
        bool closed = held?.Closed == true;
        if (held is not null)
        {
            if (!ReferenceEquals(curveStatus.Held, held) || curveStatus.Cells != s.Cells || curveStatus.Words != footerWords)
                curveStatus = (held, s.Cells, footerWords, CurveLook.Status(held, s.Cells));
            Sentence(ui, k, curveStatus.Text, UiToken.Ink);
        }
        // how to draw it, until there is something drawn
        if (points < 2) Sentence(ui, k, points == 0 ? ShaperLocale.Get("panel.curve.how_first") : ShaperLocale.Get("panel.curve.how"));
        int shape = ButtonRow(ui, k, "curve.shape",
        [
            new(ChipLabel(ShaperLocale.Get("panel.curve.round"), "curve.round"), !look.Flat),
            new(ChipLabel(ShaperLocale.Get("panel.curve.flat"), "curve.flat"), look.Flat),
        ], ShaperLocale.Get("panel.curve.shape_heading"));
        if (shape >= 0) { curveSliders.Section = shape == 0 ? "round" : "flat"; RequestFromUi("curve", new ShaperArgs().Set("#0", curveSliders.Section)); }
        long now = Environment.TickCount64;
        curveSliders.Adopt(look, now);
        if (look.Flat)
        {
            int w = (int)Math.Round(curveSliders.Width), h = (int)Math.Round(curveSliders.Height);
            if (CellsRow(ui, k, "curve.width", ShaperLocale.Get("panel.row.width"), ref w, (int)CoreCurve.MinWidth, (int)CoreCurve.MaxWidth)) curveSliders.Change("width", w, now);
            if (CellsRow(ui, k, "curve.height", ShaperLocale.Get("panel.row.height"), ref h, (int)CoreCurve.MinHeight, (int)CoreCurve.MaxHeight)) curveSliders.Change("height", h, now);
        }
        else
        {
            // the tube's size across; the server keeps it from the middle
            int across = (int)Math.Round(curveSliders.Radius * 2);
            if (CellsRow(ui, k, "curve.radius", ShaperLocale.Get("panel.row.across"), ref across, (int)(CoreCurve.MinRadius * 2), (int)(CoreCurve.MaxRadius * 2)))
                curveSliders.Change("radius", across / 2d, now);
        }
        int edit = ButtonRow(ui, k, "curve.points",
        [
            new(ChipLabel(closed ? ShaperLocale.Get("panel.curve.open_loop") : ShaperLocale.Get("panel.curve.close_loop"), "curve.loop"), closed, Disabled: points < 3,
                Hint: points >= 3 ? null : points == 2 ? ShaperLocale.Get("panel.curve.one_more") : Numbered("curve.more", new(3 - points), static n => ShaperLocale.Get("panel.curve.more", n.A))),
            new(ChipLabel(ShaperLocale.Get("panel.curve.undo"), "curve.undo"), Disabled: points == 0),
            new(ChipLabel(ShaperLocale.Get("panel.curve.clear"), "curve.clear"), Disabled: points == 0),
        ], version: closed ? 1 : 0);
        switch (edit)
        {
            case 0: RequestFromUi("curve", new ShaperArgs().Set("#0", closed ? "open" : "close")); break;
            case 1: RequestFromUi("curve", new ShaperArgs().Set("#0", "undo")); break;
            case 2: Drop(); RequestFromUi("curve", new ShaperArgs().Set("#0", "clear")); break;
        }
        // protect-scope (Wulfhram, 12-21): the curve only marks where; its two buttons say what builds it, and (admins) where the
        // switch for Flame Altars and full chests is: on the card of the tool used, not here.
        int build = ButtonRow(ui, k, "curve.build",
        [
            new(ChipLabel(ShaperLocale.Get("panel.curve.fill_it"), "curve.fill"), Disabled: points == 0,
                Hint: session.Grant.Admin ? ShaperLocale.Get("panel.curve.protected_note") : ShaperLocale.Get("panel.curve.build_note")),
            new(ChipLabel(ShaperLocale.Get("panel.curve.make_path"), "curve.make_path"), Disabled: points == 0, Hint: ShaperLocale.Get("panel.curve.path_note")),
        ], ShaperLocale.Get("panel.curve.build_heading"));
        if (build >= 0) Choose("fill", build == 0 ? "fill.set" : "fill.path");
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

    /// <summary>"5 points · open loop · 1,234 cells" (0: the server didn't count them, so only the rest).</summary>
    public static string Status(CurveWire held, long cells)
    {
        string points = held.Points.Count == 1 ? ShaperLocale.Get("tools.curve.describe.point") : ShaperLocale.Get("tools.curve.describe.points", held.Points.Count),
            loop = held.Closed ? ShaperLocale.Get("panel.curve.state_loop") : ShaperLocale.Get("panel.curve.state_open");
        return cells == 0 ? ShaperLocale.Get("panel.enter.with", points, loop) : ShaperLocale.Get("panel.curve.status", points, loop, cells);
    }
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
