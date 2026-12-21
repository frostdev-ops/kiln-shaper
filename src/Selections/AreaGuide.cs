using KilnShaper.Client;
using KilnShaper.Protocol;

namespace KilnShaper.Selections;

/// <summary>How far one step of an area's guide is.</summary>
public enum GuideState
{
    /// <summary>Done (the card draws a check).</summary>
    Done,
    /// <summary>The next thing to do (gold).</summary>
    Now,
    /// <summary>After that (muted).</summary>
    Later,
}

/// <summary>One line of the Area card's guide: a numbered step, or a note under them (<paramref name="Number"/> 0).</summary>
public readonly record struct GuideStep(int Number, string Text, GuideState State);

/// <summary>How to make each area shape, in the player's words and with their own mouse buttons and keys: the Area card's
/// step guide (with the live state: which step is done), the ring's and tiles' one line, the tool strip's line and the hint
/// row's corner words. Pure, so the tests check it; the card keeps the last guide and builds a new one only when something it
/// shows changed.</summary>
public static class AreaGuide
{
    /// <summary>The shape a held selection is (a sphere is an ellipsoid in an odd cube).</summary>
    public static AreaForm ShapeOf(SelectionWire wire) =>
        AreaShapes.SphereOf(wire) is not null ? AreaForm.Sphere : AreaShapes.Of(wire.Shape);

    /// <summary>A shape's name, as its tile says it ("Ball").</summary>
    public static string Label(AreaForm shape) => ShaperLocale.Get("tools.area.variants." + TileId(shape)); // text-keys: tools.area.variants.*

    /// <summary>The Area job's tile id of a shape ("sphere", "polygon").</summary>
    public static string TileId(AreaForm shape) => shape switch
    {
        AreaForm.Sphere => "sphere",
        AreaForm.Ellipsoid => "ellipsoid",
        AreaForm.Cylinder => "cylinder",
        AreaForm.Outline => "polygon",
        AreaForm.Curve => "curve",
        _ => "cuboid",
    };

    /// <summary>The shape of an Area tile's value ("cuboid", "sphere", "polygon").</summary>
    public static AreaForm? OfTile(string? value) => value == "cuboid" ? AreaForm.Box : AreaShapes.Parse(value);

    // The player's buttons: their own binding when they set one on Kiln's Keys page, else the mouse in words.
    private static string Button(string action, string fallbackKey)
    {
        var keys = ShaperShortcuts.Display;
        return keys.Changed(action) && !keys[action].IsNone ? keys.Label(action) : ShaperLocale.Get(fallbackKey); // text-keys: panel.area.guide.left, panel.area.guide.right, panel.area.guide.shift_left
    }

    /// <summary>The left button in the player's words ("Left click", or their own key).</summary>
    public static string Left => Button("primary", "panel.area.guide.left");

    /// <summary>The right button in the player's words.</summary>
    public static string Right => Button("secondary", "panel.area.guide.right");

    /// <summary>Shift + left button in the player's words.</summary>
    public static string ShiftLeft => Button("shift_primary", "panel.area.guide.shift_left");

    /// <summary>The ring's, the tiles' and the toasts' one line: how a shape is made ("Left click the centre, right click a point
    /// on the edge.").</summary>
    public static string Short(AreaForm shape) =>
        ShaperLocale.Get("tools.area.how." + TileId(shape), Left, Right); // text-keys: tools.area.how.*

    /// <summary>The tool strip's line with no tool armed: the two clicks for the chosen shape.</summary>
    public static string Strip(AreaForm shape) => shape switch
    {
        AreaForm.Sphere => ShaperLocale.Get("panel.enter.sphere", Left, Right),
        AreaForm.Outline => ShaperLocale.Get("panel.enter.outline", Left, Right),
        _ => ShaperLocale.Get("panel.enter.corners"),
    };

    /// <summary>The hint row's words for the two buttons with no tool armed: corner 1 and 2, or a sphere's centre and edge.</summary>
    public static (string Left, string Right) Corners(AreaForm shape) => shape == AreaForm.Sphere
        ? (ShaperLocale.Get("hints.centre"), ShaperLocale.Get("hints.edge"))
        : (ShaperLocale.Get("hints.corner1"), ShaperLocale.Get("hints.corner2"));

    /// <summary>The Area card's guide for <paramref name="shape"/> with the selection <paramref name="s"/> and the outline
    /// being drawn (<paramref name="view"/>): a note on where the area shows, its numbered steps (the first not done is
    /// <see cref="GuideState.Now"/>), then notes. Curve has its own part of the card: none.</summary>
    public static IReadOnlyList<GuideStep> Steps(AreaForm shape, ShaperSelectionState s, AreaView view, double cellSize)
    {
        var steps = new List<GuideStep>(5);
        if (shape == AreaForm.Curve) return steps;
        // Where the area shows (Shaper mode, and out of it only with the Shaper Wand in hand): the guide says so first.
        steps.Add(new(0, ShaperLocale.Get("panel.area.guide.wand"), GuideState.Later));
        switch (shape)
        {
            case AreaForm.Outline:
            {
                bool finished = s.Selection?.Shape == SelectionShape.PolygonPrism && !view.Drawing;
                int n = view.Drawing ? view.Points.Length : 0;
                bool enough = finished || n >= AreaShapes.MinOutlinePoints;
                string add = n == 0 ? ShaperLocale.Get("panel.area.guide.outline_add", Left)
                    : ShaperLocale.Get(n == 1 ? "panel.area.guide.outline_add_one" : "panel.area.guide.outline_add_other", Left, n); // text-keys: panel.area.guide.outline_add_*
                steps.Add(new(1, add, enough ? GuideState.Done : GuideState.Now));
                steps.Add(new(2, finished ? ShaperLocale.Get("panel.area.guide.outline_finished") : ShaperLocale.Get("panel.area.guide.outline_finish", Right),
                    finished ? GuideState.Done : enough ? GuideState.Now : GuideState.Later));
                steps.Add(new(0, ShaperLocale.Get("panel.area.guide.outline_note", ShiftLeft, ShaperLocale.Key("size_pair")), GuideState.Later));
                return steps;
            }
            case AreaForm.Sphere:
            {
                bool centre = s.Pos1 is not null, edge = s.Pos2 is not null;
                string radius = s.Selection is { } w && AreaShapes.SphereOf(w) is { } sphere && cellSize > 0
                    ? ShaperLocale.Get("panel.area.guide.radius", sphere.Radius * cellSize) : "";
                steps.Add(new(1, centre ? ShaperLocale.Get("panel.area.guide.centre_set") : ShaperLocale.Get("panel.area.guide.centre", Left),
                    centre ? GuideState.Done : GuideState.Now));
                steps.Add(new(2, edge && radius.Length > 0 ? ShaperLocale.Get("panel.area.guide.edge_set", radius) : ShaperLocale.Get("panel.area.guide.edge", Right),
                    edge ? GuideState.Done : centre ? GuideState.Now : GuideState.Later));
                if (centre && edge) steps.Add(new(0, ShaperLocale.Get("panel.area.guide.sphere_again", Left, Right), GuideState.Later));
                return steps;
            }
            default:
            {
                bool one = s.Pos1 is not null, two = s.Pos2 is not null;
                steps.Add(new(1, one ? ShaperLocale.Get("panel.area.guide.corner1_set") : ShaperLocale.Get("panel.area.guide.corner1", Left),
                    one ? GuideState.Done : GuideState.Now));
                string second = two && s.Selection is { } w
                    ? ShaperLocale.Get("panel.area.guide.corner2_set", w.Bounds.SizeX, w.Bounds.SizeY, w.Bounds.SizeZ)
                    : ShaperLocale.Get("panel.area.guide.corner2", Right);
                steps.Add(new(2, second, two ? GuideState.Done : one ? GuideState.Now : GuideState.Later));
                if (shape is AreaForm.Ellipsoid or AreaForm.Cylinder)
                    steps.Add(new(0, ShaperLocale.Get(shape == AreaForm.Ellipsoid ? "panel.area.guide.ellipsoid_note" : "panel.area.guide.cylinder_note"), GuideState.Later)); // text-keys: panel.area.guide.ellipsoid_note, panel.area.guide.cylinder_note
                return steps;
            }
        }
    }
}
