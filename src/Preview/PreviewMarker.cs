using System.Numerics;
using Kiln;
using KilnShaper.Panel;
using KilnShaper.Props;
using KilnShaper.Protocol;

namespace KilnShaper.Preview;

public enum PreviewMarkerKind { Point, Box, Sphere, Prop }
/// <summary>A server-resolved target. A prop ghost is an oriented wire box, not a guessed game mesh.</summary>
public sealed record PreviewMarker(PreviewMarkerKind Kind, WorldPosition At, Vector3 Size, double Radius, Vector3 Angles, string Name)
{
    internal string? Template { get; init; }
    internal Quaternion Rotation { get; init; } = Quaternion.CreateFromYawPitchRoll(
        Angles.X * MathF.PI / 180, Angles.Y * MathF.PI / 180, Angles.Z * MathF.PI / 180);

    public static PreviewMarker? Read(ShaperArgs data)
    {
        string kind = data.GetString(ShaperPreviewKeys.Marker);
        if (kind.Length == 0 && data.Has(ShaperPreviewKeys.Chest)) kind = "point";
        if (!Enum.TryParse<PreviewMarkerKind>(kind, true, out var type) || !Enum.IsDefined(type) ||
            !Number(data, ShaperPreviewKeys.X, out var x) || !Number(data, ShaperPreviewKeys.Y, out var y) || !Number(data, ShaperPreviewKeys.Z, out var z) ||
            Math.Abs(x) > 1e9 || Math.Abs(y) > 1e9 || Math.Abs(z) > 1e9) return null;
        var size = new Vector3(.6f, .6f, .6f);
        double radius = .5;
        if (type is PreviewMarkerKind.Box or PreviewMarkerKind.Prop)
        {
            if (!Positive(data, ShaperPreviewKeys.SizeX, out var sx) || !Positive(data, ShaperPreviewKeys.SizeY, out var sy) || !Positive(data, ShaperPreviewKeys.SizeZ, out var sz)) return null;
            size = new((float)sx, (float)sy, (float)sz);
        }
        if (type == PreviewMarkerKind.Sphere && !Positive(data, ShaperPreviewKeys.Radius, out radius)) return null;
        double yaw = data.GetDouble(ShaperPreviewKeys.Yaw), pitch = data.GetDouble(ShaperPreviewKeys.Pitch), roll = data.GetDouble(ShaperPreviewKeys.Roll);
        if (!double.IsFinite(yaw) || !double.IsFinite(pitch) || !double.IsFinite(roll)) return null;
        var name = data.GetString(ShaperPreviewKeys.Name);
        var marker = new PreviewMarker(type, new(x, y, z), size, radius, new((float)(yaw % 360), (float)(pitch % 360), (float)(roll % 360)), name[..Math.Min(name.Length, 100)]);
        if (type != PreviewMarkerKind.Prop) return marker;
        string template = data.GetString("prop.template");
        if (template.Length is > 0 and <= 256 && GameModelRef.TryParse("prop:" + template, out _))
            marker = marker with { Template = template };
        if (!data.Has("prop.qx") && !data.Has("prop.qy") && !data.Has("prop.qz") && !data.Has("prop.qw"))
            return marker;
        if (!Number(data, "prop.qx", out double qx) || !Number(data, "prop.qy", out double qy) ||
            !Number(data, "prop.qz", out double qz) || !Number(data, "prop.qw", out double qw)) return null;
        var turn = new Quaternion((float)qx, (float)qy, (float)qz, (float)qw);
        if (turn.LengthSquared() is < .999f or > 1.001f) return null;
        return marker with { Rotation = Quaternion.Normalize(turn) };
    }
    private static bool Number(ShaperArgs data, string key, out double n)
    { n = 0; return data.Has(key) && data.TryGetDouble(key, out n) && double.IsFinite(n); }
    private static bool Positive(ShaperArgs data, string key, out double n)
    { n = 0; return Number(data, key, out n) && n > 0 && n <= 4096; }
    internal void Draw(WorldCanvas world, PropModelBox? bounds)
    {
        var colour = SurfacePreview.Colour(PreviewColour.Added).WithAlpha(220);
        if (Kind == PreviewMarkerKind.Point) world.Marker(At, colour, 14, MarkerShape.Diamond);
        else if (Kind == PreviewMarkerKind.Sphere)
        {
            const int segments = 48;
            for (int plane = 0; plane < 3; plane++) for (int i = 0; i < segments; i++)
            {
                double a = i * Math.Tau / segments, b = (i + 1) * Math.Tau / segments;
                WorldPosition P(double angle)
                {
                    double u = Math.Cos(angle) * Radius, v = Math.Sin(angle) * Radius;
                    return plane switch { 0 => new(At.X + u, At.Y, At.Z + v), 1 => new(At.X + u, At.Y + v, At.Z), _ => new(At.X, At.Y + u, At.Z + v) };
                }
                world.Line(P(a), P(b), colour);
            }
        }
        else if (Kind == PreviewMarkerKind.Box) world.Outline(At, Rotation, Size, colour);
        else if (bounds is { } box && box.TryPlace(At, Rotation, Size, out var center, out var size))
            world.Outline(center, Quaternion.Normalize(Rotation), size, colour);
        else world.Marker(At, colour, 14, MarkerShape.Diamond);
        if (Name.Length > 0) world.Label(At, Name, Color.White);
    }
}
