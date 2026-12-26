using System.Numerics;
using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Core.Selections;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using Curve = KilnShaper.Core.Selections.Curve;

namespace KilnShaper.Props;

/// <summary>The line a marked Curve or Outline draws, in metres, at the height of its cells' middles.</summary>
/// <param name="Bent">The points are a curve's smooth path, not corners.</param>
internal sealed record PropLine(LinePoint[] Points, bool Closed, bool Bent);

internal enum RowKind
{
    /// <summary>A standing invisible wall: no gap, its foot at the lowest of the line under it.</summary>
    Wall,
    /// <summary>A level invisible floor: no gap, at the line's height.</summary>
    Floor,
    /// <summary>Anything else: it stands on the line, and they don't overlap (but for one on a part too short for it).</summary>
    Prop,
}

/// <summary>What is in the hand as a row along a line sees it.</summary>
/// <param name="Turn">Its turn with the line running along the world's X; a piece's quarter is in it.</param>
/// <param name="Width">How much of the line one takes.</param>
/// <param name="Depth">How far it reaches across the line.</param>
/// <param name="Centre">A prop's box's middle from its own point, turned.</param>
/// <param name="HalfHeight">From a wall's middle to its foot.</param>
internal readonly record struct RowThing(RowKind Kind, Quaternion Turn, double Width, double Depth, Vector3 Centre = default, float HalfHeight = 0);

/// <summary>Why nothing can go along the line.</summary>
internal enum RowProblem { None, NoLine, UnknownSize, TooShort, TooLong }

/// <summary>Where a thing goes along the marked line: the places of a row of it.</summary>
internal sealed record LineRow(RowProblem Problem, RowThing Thing, LinePlace[] Places)
{
    public static LineRow Not(RowProblem why) => new(why, default, []);

    /// <summary>What a player reads about it (the game's language, or <paramref name="language"/>).</summary>
    public static string Words(RowProblem problem, string? language = null) => problem switch
    {
        RowProblem.NoLine => ShaperLocale.In(language, "props.line.none"),
        RowProblem.UnknownSize => ShaperLocale.In(language, "props.line.size"),
        RowProblem.TooShort => ShaperLocale.In(language, "props.line.short"),
        RowProblem.TooLong => ShaperLocale.In(language, "props.line.long"),
        _ => "",
    };
}

/// <summary>Props along a marked line, the same on the server and the client: which line a marked area draws, how much of it a thing
/// takes and where its own point goes at each place (<see cref="LinePlaces"/> has the places).</summary>
internal static class LineAlong
{
    /// <summary>The most places worked out, whatever a server allows: a line across the map stays quick.</summary>
    public const int Most = 20_000;

    /// <summary>The line of a marked Curve or Outline; null for any other area, or none.</summary>
    /// <param name="straight">A curve goes straight from each of the player's points to the next.</param>
    public static PropLine? Of(SelectionWire? wire, double cellSize, WorldPosition origin, bool straight)
    {
        if (wire is null || !(cellSize > 0)) return null;
        LinePoint At(double x, double y, double z) => new(origin.X + (x + .5) * cellSize, origin.Y + (y + .5) * cellSize, origin.Z + (z + .5) * cellSize);
        if (wire.Shape == SelectionShape.PolygonPrism && wire.Polygon is { Count: >= 3 } corners)
            return new([.. corners.Select(c => At(c.X, wire.Bounds.Y, c.Z))], true, false);
        if (wire.Shape != SelectionShape.Curve || wire.Curve is not { } marked) return null;
        Curve curve;
        try { curve = CoreSelection.CurveOf(marked); }
        catch (Exception e) when (e is ArgumentException or OverflowException) { return null; }
        if (straight) return new([.. curve.Points.Select(p => At(p.Cell.X, p.Cell.Y, p.Cell.Z))], curve.Closed, false);
        // a closed path ends where it starts
        return new([.. curve.Path.Take(curve.Closed ? curve.Path.Count - 1 : curve.Path.Count).Select(v => At(v.X, v.Y, v.Z))], curve.Closed, true);
    }

    /// <summary>An invisible wall or floor: of the player's turn only left and right counts, so a wall stands and a floor lies level.</summary>
    public static RowThing Piece(InvisiblePiece piece, double yaw, bool free, bool flat, int quarter)
    {
        double turned = (free ? yaw % 360 : PropGeometry.SnapDegrees(yaw)) * Math.PI / 180;
        var turn = PiecePlacing.Turned(Quaternion.CreateFromYawPitchRoll((float)turned, flat ? MathF.PI / 2 : 0, 0), quarter);
        // the sides as the player picked them: the width along the line, the other one up, or across for a floor
        double width = quarter == 0 ? piece.Long : piece.Short, other = quarter == 0 ? piece.Short : piece.Long;
        double across = flat ? other : InvisiblePieces.Thickness;
        double cos = Math.Abs(Math.Cos(turned)), sin = Math.Abs(Math.Sin(turned));
        // turned out of the line it covers less of it: closer together, so that no gap opens
        double takes = sin < 1e-6 ? width : Math.Min(Math.Max(width * cos, across * sin), across / sin);
        return new(flat ? RowKind.Floor : RowKind.Wall, turn, takes, across, HalfHeight: PiecePlacing.Extent(turn, piece.Half).Y);
    }

    /// <summary>Another object, from its model's box at the size it gets (metres from its own point) and its turn before the line's.
    /// Null: no box to go by.</summary>
    public static RowThing? Prop(Vector3 low, Vector3 high, Quaternion turn)
    {
        // a client says how big its models are: nothing the game has is this big
        static bool Sane(Vector3 v) => Math.Abs(v.X) <= 64 && Math.Abs(v.Y) <= 64 && Math.Abs(v.Z) <= 64;
        if (!Sane(low) || !Sane(high) || !(high.X > low.X && high.Y >= low.Y && high.Z > low.Z)) return null;
        turn = Quaternion.Normalize(turn);
        var half = PiecePlacing.Extent(turn, (high - low) / 2);
        return new(RowKind.Prop, turn, Math.Max(2 * half.X, .1f), 2 * half.Z, Vector3.Transform((low + high) / 2, turn));
    }

    /// <summary>The turn of an object from the world with its own left and right taken out, which the line gives it, and the player's
    /// turn on top.</summary>
    public static Quaternion Held(Quaternion own, Quaternion players) => Quaternion.Normalize(
        players * Quaternion.CreateFromAxisAngle(Vector3.UnitY, (float)(-PropGeometry.Angles(own).Yaw * Math.PI / 180)) * own);

    /// <summary>The places of a row of it; null: more than <paramref name="most"/>.</summary>
    public static LinePlace[]? Places(PropLine line, in RowThing thing, int most = Most) =>
        LinePlaces.Along(line.Points, line.Closed, line.Bent, thing.Width, thing.Depth, thing.Kind != RowKind.Prop, most);

    /// <summary>The row, or why there is none.</summary>
    public static LineRow Row(PropLine? line, RowThing? thing)
    {
        if (line is null) return LineRow.Not(RowProblem.NoLine);
        if (thing is not { } one) return LineRow.Not(RowProblem.UnknownSize);
        var places = Places(line, one);
        return places is null ? LineRow.Not(RowProblem.TooLong) : places.Length == 0 ? LineRow.Not(RowProblem.TooShort)
            : new(RowProblem.None, one, places);
    }

    /// <summary>Where its own point goes at a place, <paramref name="lift"/> higher, and how it is turned there. A wall or a prop stands
    /// on the bottom face of the line's cells, where a flat curve's road does; a floor fills them.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Outside the world.</exception>
    public static (WorldPosition At, Quaternion Turn) Stand(in LinePlace place, in RowThing thing, double cellSize, double lift)
    {
        var line = Quaternion.CreateFromAxisAngle(Vector3.UnitY, (float)(place.Yaw * Math.PI / 180));
        var off = Vector3.Transform(thing.Centre, line);
        double y = thing.Kind switch
        {
            RowKind.Floor => place.Mid,
            RowKind.Wall => place.Low - cellSize / 2 + thing.HalfHeight,
            _ => place.Mid - cellSize / 2,
        };
        // a prop's box is kept on the line, wherever its own point is
        var at = new WorldPosition(place.X - off.X, y + lift, place.Z - off.Z);
        PropGeometry.Validate(at);
        return (at, Quaternion.Normalize(line * thing.Turn));
    }

    /// <summary>The place whose middle is nearest a point aimed at.</summary>
    public static int Nearest(IReadOnlyList<LinePlace> places, WorldPosition point)
    {
        int best = 0;
        double least = double.MaxValue;
        for (int i = 0; i < places.Count; i++)
        {
            double x = places[i].X - point.X, y = places[i].Mid - point.Y, z = places[i].Z - point.Z, d = x * x + y * y + z * z;
            if (d < least) (least, best) = (d, i);
        }
        return best;
    }

    /// <summary>With nothing under the crosshair: the place nearest to where the camera looks.</summary>
    public static int Nearest(IReadOnlyList<LinePlace> places, WorldPosition eye, Vector3 forward)
    {
        forward = Vector3.Normalize(forward);
        int best = 0;
        double least = double.MaxValue;
        for (int i = 0; i < places.Count; i++)
        {
            double x = places[i].X - eye.X, y = places[i].Mid - eye.Y, z = places[i].Z - eye.Z;
            double along = x * forward.X + y * forward.Y + z * forward.Z, far = Math.Sqrt(x * x + y * y + z * z);
            // the angle off the view, not the distance from it: a far place in the middle of the screen beats a near one at its edge
            double off = far > 1e-6 ? 1 - along / far : 0;
            if (off < least) (least, best) = (off, i);
        }
        return best;
    }
}
