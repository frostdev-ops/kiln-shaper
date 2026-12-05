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

    private void DrawCurveArea(UiDraw ui, UiKit k)
    {
        var s = session.Selection;
        var held = s.Selection is { Shape: SelectionShape.Curve, Curve: { } c } ? c : null;
        var look = CurveLook.Of(held, curveSliders.Section);
        if (held is null)
            PanelLayout.Note(ui, "Left click where the curve should go, point by point, or hold and sweep to draw it. Right click moves the nearest point.");
        else
        {
            PanelLayout.Note(ui, CurveLook.Status(held, s.Cells));
            PanelLayout.Note(ui, "Left click adds a point; hold and sweep to draw. Right click moves the nearest point. Shift + left click removes the last one.");
        }
        ui.SectionDivider("Shape");
        if (Chip(ui, "curve.round", "Round tube", !look.Flat)) { curveSliders.Section = "round"; RequestFromUi("curve", new ShaperArgs().Set("#0", "round")); }
        if (Chip(ui, "curve.flat", "Flat road or wall", look.Flat, beside: true)) { curveSliders.Section = "flat"; RequestFromUi("curve", new ShaperArgs().Set("#0", "flat")); }
        long now = Environment.TickCount64;
        curveSliders.Adopt(look, now);
        if (look.Flat)
        {
            float w = (float)curveSliders.Width, h = (float)curveSliders.Height;
            if (TabCardControls.Number(ui, k, "curve.width", "Width (cells)", ref w, (float)CoreCurve.MinWidth, (float)CoreCurve.MaxWidth, 1, "%.0f"))
                curveSliders.Change("width", MathF.Round(w), now);
            if (TabCardControls.Number(ui, k, "curve.height", "Height (cells)", ref h, (float)CoreCurve.MinHeight, (float)CoreCurve.MaxHeight, 1, "%.0f"))
                curveSliders.Change("height", MathF.Round(h), now);
        }
        else
        {
            float r = (float)curveSliders.Radius;
            if (TabCardControls.Number(ui, k, "curve.radius", "Radius (cells)", ref r, (float)CoreCurve.MinRadius, (float)CoreCurve.MaxRadius, 0.5f, "%.1f"))
                curveSliders.Change("radius", MathF.Round(r * 2) / 2, now);
        }
        if (cellSize > 0) PanelLayout.Note(ui, CurveLook.Metres(look.Flat, curveSliders.Radius, curveSliders.Width, curveSliders.Height, cellSize));
        if (curveSliders.Due(now) is { } send) RequestFromUi("curve", send);
        ui.SectionDivider("Points");
        int points = held?.Points.Count ?? 0;
        bool closed = held?.Closed == true;
        if (points < 3) PanelLayout.Note(ui, points == 0 ? "No points yet. G returns to the world so you can draw. A loop needs at least 3 points." : $"Add {3 - points} more point{(points == 2 ? "" : "s")} to close a loop.");
        if (Chip(ui, "curve.loop", closed ? "Open the loop" : "Close the loop", closed, disabled: points < 3))
            RequestFromUi("curve", new ShaperArgs().Set("#0", closed ? "open" : "close"));
        if (Chip(ui, "curve.undo", "Remove the last point", disabled: points == 0, beside: true)) RequestFromUi("curve", new ShaperArgs().Set("#0", "undo"));
        if (Chip(ui, "curve.clear", "Start over", disabled: points == 0, beside: true)) { Drop(); RequestFromUi("curve", new ShaperArgs().Set("#0", "clear")); }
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
    public static string Status(CurveWire held, long cells) => string.Create(CultureInfo.InvariantCulture,
        $"{held.Points.Count} point{(held.Points.Count == 1 ? "" : "s")} · {(held.Closed ? "a loop" : "open")} · {cells:N0} cells");

    /// <summary>"1.5 m across" for a round curve, "3 m wide and 0.5 m tall" for a flat one.</summary>
    public static string Metres(bool flat, double radius, double width, double height, double cellSize) => flat
        ? string.Create(CultureInfo.InvariantCulture, $"{width * cellSize:0.##} m wide and {height * cellSize:0.##} m tall")
        : string.Create(CultureInfo.InvariantCulture, $"{radius * 2 * cellSize:0.##} m across");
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
