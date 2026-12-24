using Kiln;
using KilnShaper.Client;
using KilnShaper.Protocol;

namespace KilnShaper.Preview;

/// <summary>One straight piece of the ground line, between two cell corners counted from the area's lowest corner.</summary>
public readonly record struct GroundPiece(CellPos From, CellPos To);

/// <summary>The line round a marked area where the ground or a building crosses its sides: on each side of its box, level over a run
/// of columns at the height of their surface, with a step between two heights. A run with nothing in the box has no line. So one
/// glance tells whether the area stands on the ground (the line runs along its bottom), sits in it or hangs above it (no line).
/// Worked out once per answer, drawn every frame with no allocations.</summary>
public static class GroundLine
{
    /// <summary>The line's pieces; equal heights next to each other make one.</summary>
    public static GroundPiece[] Pieces(AreaGroundData ground)
    {
        if (ground.Sides is not { } sides) return [];
        var pieces = new List<GroundPiece>();
        var box = ground.Box;
        for (int side = 0; side < 4; side++)
        {
            var heights = sides[side];
            int length = AreaGroundData.Length(box, side), step = AreaGroundData.Step(length), start = 0, was = heights[0];
            for (int i = 1; i <= heights.Length; i++)
            {
                int now = i < heights.Length ? heights[i] : AreaGroundData.None;
                if (i < heights.Length && now == was) continue;
                int at = Math.Min(length, i * step);
                if (was != AreaGroundData.None)
                {
                    pieces.Add(new(Corner(box, side, start, was), Corner(box, side, at, was)));
                    if (now != AreaGroundData.None) pieces.Add(new(Corner(box, side, at, was), Corner(box, side, at, now)));
                }
                (start, was) = (at, now);
            }
        }
        // the four corners of the box, where one side's line goes on round onto the next at another height
        Join(pieces, sides[0][0], sides[3][0], 0, 0);
        Join(pieces, sides[0][^1], sides[1][0], box.SizeX, 0);
        Join(pieces, sides[1][^1], sides[2][^1], box.SizeX, box.SizeZ);
        Join(pieces, sides[2][0], sides[3][^1], 0, box.SizeZ);
        return [.. pieces];
    }

    private static void Join(List<GroundPiece> pieces, int a, int b, int x, int z)
    {
        if (a != AreaGroundData.None && b != AreaGroundData.None && a != b) pieces.Add(new(new(x, a, z), new(x, b, z)));
    }

    // Where a side's run number is, this far along it and this high.
    private static CellPos Corner(CellBox box, int side, int along, int height) => side switch
    {
        0 => new(along, height, 0),
        1 => new(box.SizeX, height, along),
        2 => new(along, height, box.SizeZ),
        _ => new(0, height, along),
    };

    /// <summary>Draws the pieces round <paramref name="box"/> (render thread, no allocations).</summary>
    public static void Draw(WorldCanvas w, ShaperGrid grid, CellBox box, GroundPiece[] pieces)
    {
        var (min, _) = grid.Corners(box);
        double cell = grid.CellSize;
        foreach (var piece in pieces)
            w.Line(At(min, piece.From, cell), At(min, piece.To, cell), TargetLook.GroundMeet, TargetLook.GroundMeetLine);
    }

    private static WorldPosition At(WorldPosition min, CellPos corner, double cell) =>
        new(min.X + corner.X * cell, min.Y + corner.Y * cell, min.Z + corner.Z * cell);
}
