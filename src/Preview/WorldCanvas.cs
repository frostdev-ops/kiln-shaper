using System.Numerics;
using Kiln;
using KilnShaper.PlanView;

namespace KilnShaper.Preview;

/// <summary>The camera a picture was drawn with, as plain maths: world points to pixels of one rectangle, lines cut at the near
/// plane and at the rectangle's edges. No allocation, so a frame may ask thousands of times.</summary>
public readonly struct ViewLens
{
    private readonly double eyeX, eyeY, eyeZ, tanX, tanY, near;
    private readonly WorldPosition right, up, forward;
    private readonly PlanRect picture;

    private ViewLens(CameraVisualSnapshot view, PlanRect picture)
    {
        this.picture = picture;
        (eyeX, eyeY, eyeZ) = (view.Pose.Position.X, view.Pose.Position.Y, view.Pose.Position.Z);
        var q = view.Pose.Rotation;
        double n = Math.Sqrt((double)q.X * q.X + (double)q.Y * q.Y + (double)q.Z * q.Z + (double)q.W * q.W);
        double x = q.X / n, y = q.Y / n, z = q.Z / n, w = q.W / n;
        right = new(1 - 2 * (y * y + z * z), 2 * (x * y + w * z), 2 * (x * z - w * y));
        up = new(2 * (x * y - w * z), 1 - 2 * (x * x + z * z), 2 * (y * z + w * x));
        forward = new(2 * (x * z + w * y), 2 * (y * z - w * x), 1 - 2 * (x * x + y * y));
        tanY = Math.Tan(view.FieldOfViewDegrees * Math.PI / 360);
        tanX = tanY * view.AspectRatio;
        near = Math.Max(view.NearPlane, 1e-3) + 1e-6;
        Valid = n > 1e-6 && double.IsFinite(n) && double.IsFinite(eyeX) && double.IsFinite(eyeY) && double.IsFinite(eyeZ) &&
            tanX > 0 && tanY > 0 && double.IsFinite(tanX) && double.IsFinite(tanY) && double.IsFinite(near);
    }

    /// <summary>The lens of <paramref name="view"/> filling <paramref name="viewport"/>; not <see cref="Valid"/> without either.</summary>
    public static ViewLens Of(CameraVisualSnapshot? view, PlanViewport viewport) =>
        view is null || !viewport.IsValid ? default : new(view, viewport.Rect);

    /// <summary>There is a picture to draw on.</summary>
    public bool Valid { get; }

    /// <summary>Where the camera stands.</summary>
    public WorldPosition Eye => new(eyeX, eyeY, eyeZ);

    /// <summary>The pixel of <paramref name="p"/>, also outside the rectangle; false behind the near plane.</summary>
    public bool ToScreen(WorldPosition p, out Vector2 pixel)
    {
        pixel = default;
        if (!Valid) return false;
        var (x, y, z) = InCamera(p);
        if (!(z >= near)) return false;
        pixel = Pixel(x, y, z);
        return float.IsFinite(pixel.X) && float.IsFinite(pixel.Y);
    }

    /// <summary>The part of a line that shows; false when none does.</summary>
    public bool Line(WorldPosition a, WorldPosition b, out Vector2 from, out Vector2 to)
    {
        from = to = default;
        if (!Valid) return false;
        var (ax, ay, az) = InCamera(a);
        var (bx, by, bz) = InCamera(b);
        double start = 0, end = 1;
        if (!Cut(az - near, bz - near, ref start, ref end) ||
            !Cut(ax + az * tanX, bx + bz * tanX, ref start, ref end) || !Cut(az * tanX - ax, bz * tanX - bx, ref start, ref end) ||
            !Cut(ay + az * tanY, by + bz * tanY, ref start, ref end) || !Cut(az * tanY - ay, bz * tanY - by, ref start, ref end)) return false;
        from = Pixel(ax + (bx - ax) * start, ay + (by - ay) * start, az + (bz - az) * start);
        to = Pixel(ax + (bx - ax) * end, ay + (by - ay) * end, az + (bz - az) * end);
        return true;
    }

    // Keeps the part of the line on the inner side of one plane; the numbers are its ends' distances from it.
    private static bool Cut(double a, double b, ref double start, ref double end)
    {
        if (!(a >= 0) && !(b >= 0)) return false;
        if (a < 0) start = Math.Max(start, a / (a - b));
        else if (!(b >= 0)) end = Math.Min(end, a / (a - b));
        return start <= end;
    }

    private (double X, double Y, double Z) InCamera(WorldPosition p)
    {
        double x = p.X - eyeX, y = p.Y - eyeY, z = p.Z - eyeZ;
        return (x * right.X + y * right.Y + z * right.Z, x * up.X + y * up.Y + z * up.Z, x * forward.X + y * forward.Y + z * forward.Z);
    }

    private Vector2 Pixel(double x, double y, double z) => new(
        (float)(picture.X + picture.Width * (.5 + x / (2 * z * tanX))),
        (float)(picture.Y + picture.Height * (.5 - y / (2 * z * tanY))));
}

/// <summary>World drawing on the picture the player sees. Kiln's <see cref="WorldDraw"/> always looks through the player's own
/// camera; while Plan View shows its overhead picture, whatever is drawn with it lands somewhere else on the screen. A canvas
/// from <see cref="Of"/> takes the camera that is really drawn, so previews, outlines and ghosts sit where the change will be in
/// both views. In the normal view it hands everything to <see cref="WorldDraw"/>. Render thread only.</summary>
public sealed class WorldCanvas
{
    private static WorldCanvas? plain, overhead; // the last ones made: the render thread asks several times a frame
    private static ulong overheadFrame;
    private static volatile PlanViewClientFeature? planView;

    private readonly WorldDraw? world;
    private readonly RenderDraw? hud;
    private readonly IPlanDrawSink? sink;
    private readonly ViewLens lens;
    private readonly float scale;

    private WorldCanvas(WorldDraw world, RenderDraw? hud)
    {
        this.world = world;
        this.hud = hud;
    }

    /// <summary>Drawing over the picture <paramref name="lens"/> describes.</summary>
    internal WorldCanvas(IPlanDrawSink sink, ViewLens lens, float scale)
    {
        this.sink = sink;
        this.lens = lens;
        this.scale = float.IsFinite(scale) && scale > 0 ? scale : 1;
    }

    /// <summary>This frame's canvas: the overhead picture while Plan View shows it, else the player's own view.</summary>
    public static WorldCanvas Of(RenderFrameEvent frame)
    {
        if (planView is { ShowsPicture: true } plan)
        {
            if (overhead is null || overheadFrame != frame.Frame)
            {
                overheadFrame = frame.Frame;
                overhead = plan.Canvas(new RenderDrawPlanSink(frame.PlayHud), frame.Width, frame.Height, frame.Scale);
            }
            return overhead;
        }
        overhead = null;
        if (plain is null || !ReferenceEquals(plain.world, frame.World) || plain.hud is null) plain = new(frame.World, frame.PlayHud);
        return plain;
    }

    /// <summary>Kiln's own world drawing (the player's camera), for code that only knows that one.</summary>
    public static implicit operator WorldCanvas(WorldDraw world)
    {
        if (plain is not { } made || !ReferenceEquals(made.world, world)) plain = made = new(world, null);
        return made;
    }

    /// <summary>The running Plan View, whose camera <see cref="Of"/> follows.</summary>
    internal static void Follow(PlanViewClientFeature plan) => planView = plan;

    /// <summary><paramref name="plan"/> is going away.</summary>
    internal static void Forget(PlanViewClientFeature plan)
    {
        if (ReferenceEquals(planView, plan)) planView = null;
    }

    /// <summary>The picture is Plan View's: Kiln's own world drawing and its face batches don't line up with it.</summary>
    public bool Overhead => sink is not null;

    /// <summary>The camera is known this frame.</summary>
    public bool Ready => world?.Ready ?? lens.Valid;

    /// <summary>Where the overhead camera stands; false in the player's own view.</summary>
    internal bool Eye(out WorldPosition eye)
    {
        eye = lens.Eye;
        return sink is not null && lens.Valid;
    }

    /// <summary>The pixel of <paramref name="p"/>; false behind the camera.</summary>
    public bool ToScreen(WorldPosition p, out Vector2 pixel) =>
        world is not null ? world.ToScreen(p, out pixel) : lens.ToScreen(p, out pixel);

    /// <inheritdoc cref="WorldDraw.Line"/>
    public void Line(WorldPosition a, WorldPosition b, Color color, float thickness = 2)
    {
        if (world is not null) world.Line(a, b, color, thickness);
        else if (lens.Line(a, b, out var from, out var to)) sink!.Line(from, to, color, thickness);
    }

    /// <summary>The edges of an axis-aligned box between two corners.</summary>
    public void Box(WorldPosition min, WorldPosition max, Color color, float thickness = 2)
    {
        if (world is not null)
        {
            world.Box(min, max, color, thickness);
            return;
        }
        Span<WorldPosition> corners = stackalloc WorldPosition[8];
        for (int i = 0; i < 8; i++)
            corners[i] = new((i & 1) != 0 ? max.X : min.X, (i & 2) != 0 ? max.Y : min.Y, (i & 4) != 0 ? max.Z : min.Z);
        Edges(corners, color, thickness);
    }

    /// <summary>The edges of a turned box of <paramref name="size"/> metres around <paramref name="center"/>.</summary>
    public void Outline(WorldPosition center, Quaternion rotation, Vector3 size, Color color, float thickness = 2)
    {
        Span<WorldPosition> corners = stackalloc WorldPosition[8];
        for (int i = 0; i < 8; i++)
        {
            var p = Vector3.Transform(new Vector3((i & 1) == 0 ? -.5f : .5f, (i & 2) == 0 ? -.5f : .5f, (i & 4) == 0 ? -.5f : .5f) * size, rotation);
            corners[i] = new(center.X + p.X, center.Y + p.Y, center.Z + p.Z);
        }
        Edges(corners, color, thickness);
    }

    private void Edges(ReadOnlySpan<WorldPosition> corners, Color color, float thickness)
    {
        for (int i = 0; i < 8; i++)
            for (int bit = 1; bit <= 4; bit <<= 1)
                if ((i & bit) == 0) Line(corners[i], corners[i | bit], color, thickness);
    }

    /// <summary>A level ring of <paramref name="radius"/> metres around <paramref name="center"/>.</summary>
    public void Circle(WorldPosition center, double radius, Color color, float thickness = 2, int segments = 48)
    {
        if (world is not null)
        {
            world.Circle(center, radius, color, thickness, segments);
            return;
        }
        if (!(radius > 0)) return;
        segments = Math.Clamp(segments, 8, 256);
        var last = new WorldPosition(center.X + radius, center.Y, center.Z);
        for (int i = 1; i <= segments; i++)
        {
            var (sin, cos) = Math.SinCos(i * Math.Tau / segments);
            var next = new WorldPosition(center.X + cos * radius, center.Y, center.Z + sin * radius);
            Line(last, next, color, thickness);
            last = next;
        }
    }

    /// <summary>A ring of <paramref name="radius"/> metres around <paramref name="center"/> that lies on a surface facing
    /// <paramref name="facing"/> (length 1): level on level ground, upright on a wall.</summary>
    public void Circle(WorldPosition center, Vector3 facing, double radius, Color color, float thickness = 2, int segments = 48)
    {
        if (facing.Y > .9999f)
        {
            Circle(center, radius, color, thickness, segments);
            return;
        }
        if (!(radius > 0)) return;
        segments = Math.Clamp(segments, 8, 256);
        var (u, v) = Plane(facing);
        WorldPosition At(double turn)
        {
            var (sin, cos) = Math.SinCos(turn);
            double a = cos * radius, b = sin * radius;
            return new(center.X + u.X * a + v.X * b, center.Y + u.Y * a + v.Y * b, center.Z + u.Z * a + v.Z * b);
        }
        var last = At(0);
        for (int i = 1; i <= segments; i++)
        {
            var next = At(i * Math.Tau / segments);
            Line(last, next, color, thickness);
            last = next;
        }
    }

    /// <summary>Two directions along a surface facing <paramref name="facing"/>, square to each other: x and z tilted with it, so they
    /// turn smoothly while it does.</summary>
    internal static (Vector3 U, Vector3 V) Plane(Vector3 facing)
    {
        if (facing.Y < -.9999f) return (Vector3.UnitX, -Vector3.UnitZ);
        float k = 1 / (1 + facing.Y), cross = -facing.X * facing.Z * k;
        return (new(1 - facing.X * facing.X * k, -facing.X, cross), new(cross, -facing.Z, 1 - facing.Z * facing.Z * k));
    }

    /// <summary>A marker of <paramref name="size"/> pixels (times the UI scale), with the dark rim <see cref="WorldDraw.Marker"/>
    /// gives it.</summary>
    public void Marker(WorldPosition p, Color color, float size = 10, MarkerShape shape = MarkerShape.Diamond)
    {
        if (world is not null)
        {
            world.Marker(p, color, size, shape);
            return;
        }
        if (!lens.ToScreen(p, out var s)) return;
        float r = size * scale;
        var rim = new Color(0, 0, 0, (byte)(color.A * 3 / 4));
        switch (shape)
        {
            case MarkerShape.Circle:
                sink!.FillCircle(s.X, s.Y, r + 1.5f, rim);
                sink.FillCircle(s.X, s.Y, r, color);
                break;
            case MarkerShape.Square:
                sink!.FillRect(s.X - r - 1.5f, s.Y - r - 1.5f, s.X + r + 1.5f, s.Y + r + 1.5f, rim);
                sink.FillRect(s.X - r, s.Y - r, s.X + r, s.Y + r, color);
                break;
            case MarkerShape.Triangle: // pointing down at the spot
                sink!.FillPolygon([new(s.X - r - 2, s.Y - 2 * r - 2), new(s.X + r + 2, s.Y - 2 * r - 2), new(s.X, s.Y + 2)], rim);
                sink.FillPolygon([new(s.X - r, s.Y - 2 * r), new(s.X + r, s.Y - 2 * r), s], color);
                break;
            case MarkerShape.Cross:
                Cross(s, r, rim, 4);
                Cross(s, r, color, 2);
                break;
            default:
                Diamond(s, r + 1.5f, rim);
                Diamond(s, r, color);
                break;
        }
    }

    private void Cross(Vector2 s, float r, Color color, float thickness)
    {
        sink!.Line(new(s.X - r, s.Y - r), new(s.X + r, s.Y + r), color, thickness);
        sink.Line(new(s.X - r, s.Y + r), new(s.X + r, s.Y - r), color, thickness);
    }

    private void Diamond(Vector2 s, float r, Color color) =>
        sink!.FillPolygon([new(s.X, s.Y - r), new(s.X + r, s.Y), new(s.X, s.Y + r), new(s.X - r, s.Y)], color);

    /// <summary>Text centred above <paramref name="p"/>, raised by <paramref name="offsetY"/> pixels (times the UI scale).</summary>
    public void Label(WorldPosition p, string text, Color? color = null, float offsetY = 14)
    {
        if (world is not null) world.Label(p, text, color, offsetY: offsetY);
        else if (lens.ToScreen(p, out var s))
            sink!.Text(s.X, s.Y - offsetY * scale, text, color ?? Color.White, 0, TextAlign.Center, TextStyle.Outline, middle: true);
    }

    /// <summary>One face in its colour, over the picture (nothing in the world hides it); left out when part of it is behind the
    /// camera. A canvas made from a bare <see cref="WorldDraw"/> has no pixel drawing and leaves it out too.</summary>
    public void Fill(in WorldFace face, WorldPosition origin)
    {
        Span<Vector2> points = stackalloc Vector2[4];
        if (!Corner(face.Corner, origin, out points[0]) || !Corner(face.Corner + face.EdgeU, origin, out points[1]) ||
            !Corner(face.Corner + face.EdgeU + face.EdgeV, origin, out points[2]) || !Corner(face.Corner + face.EdgeV, origin, out points[3])) return;
        if (sink is not null) sink.FillPolygon(points, face.Color);
        else hud?.FillPolygon(points, face.Color);
    }

    private bool Corner(Vector3 at, WorldPosition origin, out Vector2 pixel) =>
        ToScreen(new(origin.X + at.X, origin.Y + at.Y, origin.Z + at.Z), out pixel);
}
