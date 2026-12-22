using System.Globalization;
using Kiln;
using KilnShaper.Preview;
using KilnShaper.Protocol;

namespace KilnShaper.Site;

/// <summary>Category of a non-color 3D site preview marker (shape + label + color).</summary>
public enum SiteMarkerKind
{
    Addition,
    Clearance,
    Support,
    Blocked,
    PropRisk,
}

/// <summary>One parsed 3D site overlay marker in world cell coordinates.</summary>
public readonly record struct SitePreviewMarker(SiteMarkerKind Kind, CellPos Cell, int EndY = 0, int Depth = 0);

/// <summary>Client-side snapshot of the active server site preview, parsed from <see cref="ShaperResult.Data"/>.</summary>
public sealed record SitePreviewState(
    bool Ok,
    bool Blocked,
    string PlanId,
    string Footprint,
    int Additions,
    int Clearances,
    int Supports,
    int UntouchedAir,
    int Props,
    int DeepestColumn,
    int UnsupportedColumns,
    string UnsupportedNote,
    string MaterialBill,
    string CostSummary,
    string CostMissing,
    string CostError,
    int PropsAtRisk,
    string PropsRiskNote,
    string RefusalCode,
    string Refusal,
    double CellSize,
    WorldPosition Origin,
    IReadOnlyList<SitePreviewMarker> Markers)
{
    /// <summary>Parses a site preview payload if <c>site.mode=1</c> is present; otherwise returns null.</summary>
    public static SitePreviewState? Parse(ShaperArgs data, double cellSize, WorldPosition origin)
    {
        if (data is null || data.GetInt(SiteArgs.ResultMode) != 1) return null;
        double safeSize = double.IsFinite(cellSize) && cellSize > 0 ? cellSize : 0.5;
        bool ok = data.GetInt(SiteArgs.ResultOk) == 1;
        bool blocked = data.GetInt(SiteArgs.ResultBlocked) == 1 || !ok;
        var markers = ParseMarkers(data.GetString(SiteArgs.ResultMarkers));
        return new SitePreviewState(
            Ok: ok && !blocked,
            Blocked: blocked,
            PlanId: data.GetString(SiteArgs.ResultPlanId),
            Footprint: data.GetString(SiteArgs.ResultFootprint),
            Additions: data.GetInt(SiteArgs.ResultAddWrites),
            Clearances: data.GetInt(SiteArgs.ResultClearWrites),
            Supports: data.GetInt(SiteArgs.ResultSupportWrites),
            UntouchedAir: data.GetInt(SiteArgs.ResultUntouchedAir),
            Props: data.GetInt(SiteArgs.ResultProps),
            DeepestColumn: data.GetInt(SiteArgs.ResultDeepest),
            UnsupportedColumns: data.GetInt(SiteArgs.ResultUnsupported),
            UnsupportedNote: data.GetString(SiteArgs.ResultUnsupportedNote),
            MaterialBill: data.GetString(SiteArgs.ResultBill),
            CostSummary: data.GetString("cost.summary"),
            CostMissing: data.GetString("cost.missing"),
            CostError: data.GetString("cost.error"),
            PropsAtRisk: data.GetInt(SiteArgs.ResultPropsRisk),
            PropsRiskNote: data.GetString(SiteArgs.ResultPropsRiskNote),
            RefusalCode: data.GetString(SiteArgs.ResultRefusalCode),
            Refusal: data.GetString(SiteArgs.ResultRefusal),
            CellSize: safeSize,
            Origin: origin,
            Markers: markers);
    }

    private static IReadOnlyList<SitePreviewMarker> ParseMarkers(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return [];
        var list = new List<SitePreviewMarker>();
        foreach (var token in raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (list.Count >= 64) break;
            if (token.Length < 7 || token[1] != ':') continue;
            string[] parts = token[2..].Split(',', StringSplitOptions.TrimEntries);
            if (parts.Length < 3 ||
                !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int x) ||
                !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int y) ||
                !int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int z))
                continue;
            var cell = new CellPos(x, y, z);
            switch (token[0])
            {
                case 'A': list.Add(new(SiteMarkerKind.Addition, cell)); break;
                case 'C': list.Add(new(SiteMarkerKind.Clearance, cell)); break;
                case 'B': list.Add(new(SiteMarkerKind.Blocked, cell)); break;
                case 'P': list.Add(new(SiteMarkerKind.PropRisk, cell)); break;
                case 'S':
                    int endY = parts.Length >= 4 && int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int ey) ? ey : y;
                    int depth = parts.Length >= 5 && int.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out int d) ? Math.Clamp(d, 0, 256) : Math.Max(0, y - endY);
                    list.Add(new(SiteMarkerKind.Support, cell, endY, depth));
                    break;
            }
        }
        return list;
    }
}

/// <summary>Non-color geometric marker shape drawn for each site overlay category.</summary>
public enum SiteOverlayShape
{
    Square,
    Diamond,
    Triangle,
    Cross,
}

/// <summary>Thin 3D drawing seam over Kiln's <see cref="WorldDraw"/> so site overlay shapes, lines, boxes and
/// labels are verified deterministically in host tests without a GPU.</summary>
public interface ISiteDrawSink
{
    void Marker(WorldPosition at, Color colour, float size, SiteOverlayShape shape);
    void Line(WorldPosition from, WorldPosition to, Color colour);
    void Box(WorldPosition min, WorldPosition max, Color colour);
    void Label(WorldPosition at, string text, Color colour);
}

/// <summary>Live client <see cref="ISiteDrawSink"/> on the picture that is shown.</summary>
internal sealed class KilnWorldDrawSink(KilnShaper.Preview.WorldCanvas world) : ISiteDrawSink
{
    public void Marker(WorldPosition at, Color colour, float size, SiteOverlayShape shape) =>
        world.Marker(at, colour, size, shape switch
        {
            SiteOverlayShape.Square => MarkerShape.Square,
            SiteOverlayShape.Diamond => MarkerShape.Diamond,
            SiteOverlayShape.Triangle => MarkerShape.Triangle,
            _ => MarkerShape.Cross,
        });
    public void Line(WorldPosition from, WorldPosition to, Color colour) => world.Line(from, to, colour);
    public void Box(WorldPosition min, WorldPosition max, Color colour) => world.Box(min, max, colour);
    public void Label(WorldPosition at, string text, Color colour) => world.Label(at, text, colour);
}

/// <summary>Draws distinct 3D shapes, support drop lines, highlight wireframes and localized labels in addition to
/// surface colors: Square = Additions (green), Diamond = Clearances (red), Triangle + vertical line = Supports (blue),
/// Cross + wireframe box = Blocked cells / Props at risk (amber/yellow).</summary>
public static class SitePreviewOverlay
{
    public static void Draw(ISiteDrawSink draw, SitePreviewState state)
    {
        ArgumentNullException.ThrowIfNull(draw);
        ArgumentNullException.ThrowIfNull(state);
        double s = state.CellSize;
        var o = state.Origin;

        WorldPosition CenterOf(CellPos c) => new(o.X + (c.X + 0.5) * s, o.Y + (c.Y + 0.5) * s, o.Z + (c.Z + 0.5) * s);
        WorldPosition CornerOf(CellPos c) => new(o.X + c.X * s, o.Y + c.Y * s, o.Z + c.Z * s);

        var addColor = SurfacePreview.Colour(PreviewColour.Added).WithAlpha(240);
        var clearColor = SurfacePreview.Colour(PreviewColour.Removed).WithAlpha(240);
        var supportColor = SurfacePreview.Colour(PreviewColour.Repainted).WithAlpha(240);
        var blockedColor = SurfacePreview.Colour(PreviewColour.Overlap).WithAlpha(255);

        int supportLabels = 0;
        int blockedLabels = 0;
        bool addLabeled = false, clearLabeled = false;

        foreach (var m in state.Markers)
        {
            var center = CenterOf(m.Cell);
            switch (m.Kind)
            {
                case SiteMarkerKind.Addition:
                    draw.Marker(center, addColor, 11f, SiteOverlayShape.Square);
                    if (!addLabeled)
                    {
                        draw.Label(center, ShaperLocale.Get("site.overlay.add"), addColor);
                        addLabeled = true;
                    }
                    break;

                case SiteMarkerKind.Clearance:
                    draw.Marker(center, clearColor, 12f, SiteOverlayShape.Diamond);
                    if (!clearLabeled)
                    {
                        draw.Label(center, ShaperLocale.Get("site.overlay.clear"), clearColor);
                        clearLabeled = true;
                    }
                    break;

                case SiteMarkerKind.Support:
                    var bottom = CenterOf(new CellPos(m.Cell.X, m.EndY, m.Cell.Z));
                    draw.Line(center, bottom, supportColor);
                    draw.Marker(bottom, supportColor, 12f, SiteOverlayShape.Triangle);
                    if (supportLabels < 4)
                    {
                        draw.Label(bottom, ShaperLocale.Get("site.overlay.support_drop", m.Depth), supportColor);
                        supportLabels++;
                    }
                    break;

                case SiteMarkerKind.Blocked:
                    draw.Marker(center, blockedColor, 14f, SiteOverlayShape.Cross);
                    draw.Box(CornerOf(m.Cell), CornerOf(new CellPos(m.Cell.X + 1, m.Cell.Y + 1, m.Cell.Z + 1)), blockedColor);
                    if (blockedLabels < 4)
                    {
                        draw.Label(center, ShaperLocale.Get("site.overlay.blocked"), blockedColor);
                        blockedLabels++;
                    }
                    break;

                case SiteMarkerKind.PropRisk:
                    draw.Marker(center, blockedColor, 15f, SiteOverlayShape.Cross);
                    draw.Box(CornerOf(m.Cell), CornerOf(new CellPos(m.Cell.X + 1, m.Cell.Y + 1, m.Cell.Z + 1)), blockedColor);
                    if (blockedLabels < 4)
                    {
                        draw.Label(center, ShaperLocale.Get("site.overlay.prop_risk"), blockedColor);
                        blockedLabels++;
                    }
                    break;
            }
        }
    }
}
