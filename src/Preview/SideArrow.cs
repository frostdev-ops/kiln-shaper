using System.Numerics;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Selections;

namespace KilnShaper.Preview;

/// <summary>The arrow at the marked area: the way Move, Repeat and the Area card go, and the low side of a ramp made in it. It starts in
/// the middle of the area's top and is green like what a preview adds; the side the wheel moves is gold and has its arrow in the
/// middle of that side (<see cref="AimDrawer.WheelSide"/>), so the two are never taken for each other.</summary>
internal static class SideArrow
{
    /// <summary>How far it reaches past the area, in metres (as a share of the area on that line, within these), and how thick it is.</summary>
    private const float Beyond = .5f, Least = 1, Most = 3, Line = 4;

    /// <summary>Draws it on the area between two corners, with <paramref name="word"/> at its tip. Answers the tip.</summary>
    public static WorldPosition Draw(WorldCanvas w, WorldPosition min, WorldPosition max, ShaperFace side, string word)
    {
        var step = side.Step();
        Vector3 way = new(step.X, step.Y, step.Z);
        float across = (float)(step.X != 0 ? max.X - min.X : step.Y != 0 ? max.Y - min.Y : max.Z - min.Z);
        float length = across / 2 + Math.Clamp(across * Beyond, Least, Most);
        var from = new WorldPosition((min.X + max.X) / 2, step.Y != 0 ? (min.Y + max.Y) / 2 : max.Y, (min.Z + max.Z) / 2);
        var tip = Strokes(w, from, way * length, step.Y != 0 ? Vector3.UnitX : Vector3.UnitY, Math.Clamp(across * Beyond, Least, Most), TargetLook.Success, Line);
        if (word.Length > 0) w.Label(tip, word, TargetLook.Success);
        return tip;
    }

    /// <summary>A line with a head of four strokes, so that it is an arrow from wherever one looks. <paramref name="along"/>: any
    /// direction square to it; <paramref name="head"/>: the length the head is sized by. Answers the tip.</summary>
    public static WorldPosition Strokes(WorldCanvas w, WorldPosition from, Vector3 arrow, Vector3 along, float head, Color colour, float thickness)
    {
        WorldPosition At(Vector3 by) => new(from.X + by.X, from.Y + by.Y, from.Z + by.Z);
        var way = Vector3.Normalize(arrow);
        Vector3 back = arrow - way * (head * .35f), one = along * (head * .22f), other = Vector3.Cross(way, along) * (head * .22f);
        var tip = At(arrow);
        w.Line(from, tip, colour, thickness);
        w.Line(tip, At(back + one), colour, thickness); w.Line(tip, At(back - one), colour, thickness);
        w.Line(tip, At(back + other), colour, thickness); w.Line(tip, At(back - other), colour, thickness);
        return tip;
    }
}
