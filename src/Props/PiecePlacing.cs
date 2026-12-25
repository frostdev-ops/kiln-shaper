using System.Numerics;
using Kiln;

namespace KilnShaper.Props;

/// <summary>The two sides a player picks for one of Shaper's pieces, in metres: the width, then the height (a wall) or the length (a
/// floor).</summary>
internal readonly record struct PieceSides(int Width, int Second);

/// <summary>What a piece is aimed at: the spot itself, and which way the surface there faces (null: in the air).</summary>
internal readonly record struct PieceAim(WorldPosition Point, Vector3? Normal);

/// <summary>How one of Shaper's invisible pieces is turned, and where its middle goes. A piece's long side is its own X; where the player
/// wants the second side (height or length) to be the longer one, it is turned a quarter about its own Z first. The player's yaw, pitch
/// and roll never hold that quarter.</summary>
internal static class PiecePlacing
{
    private const float Half45 = 0.7071f;

    /// <summary><paramref name="turn"/> after <paramref name="quarters"/> quarter turns about the piece's own Z.</summary>
    public static Quaternion Turned(Quaternion turn, int quarters) => quarters % 4 == 0 ? turn
        : Quaternion.Normalize(turn * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, quarters % 4 * MathF.PI / 2));

    /// <summary>The quarter turns what is in the hand gets on top of the player's turn: a held piece has its own already.</summary>
    public static int Quarters(PropsToolSettings tool, PropHeld? held) => tool.IsPiece ? tool.Quarter - (held?.Quarters ?? 0) : 0;

    /// <summary>The turn of what is in the hand, for its ghost, its preview and the request: the one place where the quarter comes
    /// in.</summary>
    public static Quaternion Turn(PropsToolSettings tool, PropHeld? held) => Turned(
        held?.Turned(tool) ?? PropGeometry.Rotation(tool.Yaw, tool.Pitch, tool.Roll, tool.FreeRotation), Quarters(tool, held));

    /// <summary>Whether a piece turned like this lies flat, a floor or a roof, and doesn't stand.</summary>
    public static bool Flat(Quaternion turn) => Math.Abs(Vector3.Transform(Vector3.UnitZ, turn).Y) > Half45;

    /// <summary>What a player calls a piece turned like this: whether it lies flat, its sides (width, then height or length), and the
    /// quarter turns from the player's turn to its own. On a standing piece the second side is the one that points up; on a flat one,
    /// the one that runs along the world's Z.</summary>
    public static (bool Flat, PieceSides Sides, int Quarters) Read(Quaternion turn, InvisiblePiece piece)
    {
        turn = Quaternion.Normalize(turn);
        Vector3 x = Vector3.Transform(Vector3.UnitX, turn), y = Vector3.Transform(Vector3.UnitY, turn);
        bool flat = Flat(turn);
        bool second = piece.Long != piece.Short && (flat ? Math.Abs(x.Z) > Math.Abs(x.X) + 1e-4f : Math.Abs(x.Y) > Math.Abs(y.Y) + 1e-4f);
        return (flat, second ? new(piece.Short, piece.Long) : new(piece.Long, piece.Short), second ? 1 : 0);
    }

    /// <summary>Half the box a piece turned like this fills along the world's axes.</summary>
    public static Vector3 Extent(Quaternion turn, Vector3 half) =>
        new(Reach(turn, half, Vector3.UnitX), Reach(turn, half, Vector3.UnitY), Reach(turn, half, Vector3.UnitZ));

    // How far the turned box reaches from its middle in a direction.
    private static float Reach(Quaternion turn, Vector3 half, Vector3 way) =>
        Math.Abs(Vector3.Dot(Vector3.Transform(Vector3.UnitX, turn), way)) * half.X +
        Math.Abs(Vector3.Dot(Vector3.Transform(Vector3.UnitY, turn), way)) * half.Y +
        Math.Abs(Vector3.Dot(Vector3.Transform(Vector3.UnitZ, turn), way)) * half.Z;

    /// <summary>Whether every side of a piece turned like this runs along one of the world's axes.</summary>
    public static bool Straight(Quaternion turn)
    {
        foreach (var axis in (ReadOnlySpan<Vector3>)[Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ])
        {
            var way = Vector3.Abs(Vector3.Transform(axis, turn));
            if (Math.Max(way.X, Math.Max(way.Y, way.Z)) < .9999f) return false;
        }
        return true;
    }

    /// <summary>Where the middle of the piece in the hand goes for what is aimed at; see <see cref="Middle"/>. Throws where that
    /// is outside the world.</summary>
    public static WorldPosition At(PieceAim aim, PropsToolSettings tool, PropHeld? held, WorldPosition origin, double cellSize)
    {
        var piece = tool.Piece ?? throw new InvalidOperationException("No invisible wall or floor is in the hand.");
        return Middle(aim, Turn(tool, held), piece.Half, tool.Height, tool.Snap == PropSnap.Grid ? origin : null, cellSize);
    }

    /// <summary>A piece's middle: it stands on the spot (ground, or nothing: its lowest point is there), hangs under it (a ceiling) or
    /// touches it (a wall's side, its foot at the spot's height), <paramref name="lift"/> higher. With a grid
    /// (<paramref name="origin"/>) and a straight turn its faces lie on the cells' lines; else the spot itself is put on the grid,
    /// as for any prop.</summary>
    public static WorldPosition Middle(PieceAim aim, Quaternion turn, Vector3 half, double lift, WorldPosition? origin, double cellSize)
    {
        turn = Quaternion.Normalize(turn);
        var point = aim.Point;
        bool onFaces = origin is not null && Straight(turn);
        if (origin is { } grid && !onFaces) point = PropGeometry.Snap(point, PropSnap.Grid, grid, cellSize, null);
        var extent = Extent(turn, half);
        double x = point.X, y = point.Y, z = point.Z;
        if (aim.Normal is { } n && Math.Abs(n.Y) < Half45 && new Vector2(n.X, n.Z).LengthSquared() > 1e-6f)
        {
            var out_ = Vector3.Normalize(new(n.X, 0, n.Z));
            float away = Reach(turn, half, out_);
            x += out_.X * away;
            z += out_.Z * away;
            y += extent.Y;
        }
        else y += aim.Normal is { Y: < 0 } ? -extent.Y : extent.Y;
        if (onFaces && origin is { } corner)
        {
            // its lowest corner on the grid: with sides of whole metres and half a metre's thickness every face is then on it
            var low = PropGeometry.Snap(new(x - extent.X, y - extent.Y, z - extent.Z), PropSnap.Grid, corner, cellSize, null);
            (x, y, z) = (low.X + extent.X, low.Y + extent.Y, low.Z + extent.Z);
        }
        var middle = new WorldPosition(x, y + lift, z);
        PropGeometry.Validate(middle);
        return middle;
    }
}
