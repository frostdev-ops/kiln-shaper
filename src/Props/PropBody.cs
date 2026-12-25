using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kiln;

namespace KilnShaper.Props;

/// <summary>The solid shapes of one kind of object, from the game's own data: what the crosshair meets. In metres around the object's own
/// point, at its normal size and not turned.</summary>
public sealed class PropBody
{
    /// <summary>A box, or a round shape along its own Y axis: a ball (no length), a capsule or a cylinder. <paramref name="At"/> is a box's
    /// middle, and where a round shape starts.</summary>
    private readonly record struct Shape(Vector3 At, Quaternion Turn, Vector3 Half, float Radius, float Length, bool Flat);

    private readonly Shape[] shapes;

    /// <summary>The box around all of it.</summary>
    public Vector3 Low { get; }
    public Vector3 High { get; }

    /// <summary>How far from the object's own point it may reach.</summary>
    public float Reach { get; }

    /// <summary>The largest of its boxes alone (the first shape when none is a box): an invisible wall without the ball at its foot.</summary>
    public (Vector3 Low, Vector3 High) Largest { get; }

    private PropBody(Shape[] shapes)
    {
        this.shapes = shapes;
        Low = new(float.PositiveInfinity);
        High = new(float.NegativeInfinity);
        float most = float.NegativeInfinity;
        foreach (var s in shapes)
        {
            Vector3 x = Vector3.Transform(Vector3.UnitX, s.Turn), y = Vector3.Transform(Vector3.UnitY, s.Turn);
            var z = Vector3.Transform(Vector3.UnitZ, s.Turn);
            var middle = s.At + y * (s.Length / 2);
            // A cylinder's flat ends don't reach past its length: a round carpet is no ball.
            var round = s.Flat ? Vector3.SquareRoot(Vector3.Max(Vector3.One - y * y, Vector3.Zero)) : Vector3.One;
            var half = s.Radius > 0 ? Vector3.Abs(y * (s.Length / 2)) + round * s.Radius
                : Vector3.Abs(x * s.Half.X) + Vector3.Abs(y * s.Half.Y) + Vector3.Abs(z * s.Half.Z);
            Low = Vector3.Min(Low, middle - half);
            High = Vector3.Max(High, middle + half);
            float room = s.Radius > 0 ? 0 : half.X * half.Y * half.Z;
            if (room > most) (most, Largest) = (room, (middle - half, middle + half));
        }
        Reach = Vector3.Max(Vector3.Abs(Low), Vector3.Abs(High)).Length();
    }

    /// <summary>A body that is one box around the object's own point.</summary>
    internal static PropBody Box(Vector3 half) => new([new(default, Quaternion.Identity, half, 0, 0, false)]);

    /// <summary>How many metres <paramref name="point"/> is from the surface of <paramref name="prop"/>, an object of this kind: inside it or
    /// outside.</summary>
    public double Off(PlacedProp prop, WorldPosition point)
    {
        // The game sizes a body by the X scale alone, with its sign.
        float size = prop.Scale.X;
        if (!float.IsFinite(size) || Math.Abs(size) < 1e-3f) return double.PositiveInfinity;
        var away = new Vector3((float)(point.X - prop.Position.X), (float)(point.Y - prop.Position.Y), (float)(point.Z - prop.Position.Z));
        var p = Vector3.Transform(away, Quaternion.Conjugate(Quaternion.Normalize(prop.Rotation))) / size;
        float least = float.PositiveInfinity;
        // Shapes run into each other: the least is negative wherever the point is inside any of them.
        foreach (var s in shapes) least = Math.Min(least, Off(s, Vector3.Transform(p - s.At, Quaternion.Conjugate(s.Turn))));
        return float.IsNaN(least) ? double.PositiveInfinity : Math.Abs(least * size);
    }

    // Negative inside.
    private static float Off(in Shape s, Vector3 p)
    {
        if (s.Radius <= 0) return Corner(Vector3.Abs(p) - s.Half);
        float along = p.Y - s.Length / 2, half = Math.Abs(s.Length) / 2;
        return s.Flat ? Corner(new(new Vector2(p.X, p.Z).Length() - s.Radius, Math.Abs(along) - half, float.NegativeInfinity))
            : new Vector3(p.X, Math.Max(0, Math.Abs(along) - half), p.Z).Length() - s.Radius;

        static float Corner(Vector3 over) => Vector3.Max(over, Vector3.Zero).Length() + Math.Min(0, Math.Max(over.X, Math.Max(over.Y, over.Z)));
    }

    /// <summary>The body in a template's <c>ColliderResourceComponent</c> as Kiln gives it; null when it has nothing solid. A shape that can't
    /// be read or is switched off is left out.</summary>
    public static PropBody? Read(JsonNode? component)
    {
        var shapes = new List<Shape>();
        foreach (var mode in List(Field(component, "value"), "colliders"))
            foreach (var data in List(mode, "dataArray"))
                if (List(Field(data, "flags"), "isA").Any(f => Text(f) == "Solid") && Field(data, "enabled")?.GetValueKind() != JsonValueKind.False &&
                    One(data) is { } shape)
                    shapes.Add(shape);
        return shapes.Count == 0 ? null : new([.. shapes]);
    }

    private static Shape? One(JsonNode? data)
    {
        var shape = Field(data, "shape");
        var q = Field(data, "orientation");
        if (Vector(Field(data, "offset")) is not { } at || Vector(q) is not { } v || Number(Field(q, "w")) is not { } w) return null;
        var turn = new Quaternion(v, w);
        if (turn.LengthSquared() is not (> 1e-6f and < 1e6f)) return null;
        turn = Quaternion.Normalize(turn);
        if (Vector(Field(shape, "halfSize")) is { } half) return new(at, turn, Vector3.Abs(half), 0, 0, false);
        // Kiln gives a struct with a single number, a ball's, as that number.
        if (Number(Field(shape, "radius") ?? shape) is not { } radius || radius <= 0) return null;
        bool flat = Text(Field(data, "$type"))?.EndsWith("CylinderColliderData", StringComparison.Ordinal) == true;
        return new(at, turn, default, radius, Number(Field(shape, "length")) ?? 0, flat);
    }

    private static JsonNode? Field(JsonNode? of, string name) => (of as JsonObject)?[name];
    private static IEnumerable<JsonNode?> List(JsonNode? of, string name) => Field(of, name) as JsonArray ?? [];
    private static string? Text(JsonNode? of) => of is JsonValue v && v.TryGetValue(out string? text) ? text : null;
    // By its text: a value made in memory gives itself only as the type it was made of (a float is no double, a 0 is an int).
    private static float? Number(JsonNode? of) => of is JsonValue v && v.GetValueKind() == JsonValueKind.Number &&
        float.TryParse(v.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out float n) && float.IsFinite(n) ? n : null;
    private static Vector3? Vector(JsonNode? of) =>
        Number(Field(of, "x")) is { } x && Number(Field(of, "y")) is { } y && Number(Field(of, "z")) is { } z ? new(x, y, z) : null;
}
