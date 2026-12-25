using System.Numerics;
using Kiln;
using KilnShaper.Client;

namespace KilnShaper.Props;

/// <summary>Both corners are relative to the model's pivot. A normal placement uses the template's own scale.</summary>
internal readonly record struct PropModelBox(Vector3 Min, Vector3 Max, float? TemplateScale)
{
    public bool TryPlace(WorldPosition pivot, Quaternion turn, Vector3 scale, out WorldPosition center, out Vector3 size)
    {
        center = pivot;
        size = default;
        if (PropScales.IsNormal(scale))
        {
            if (TemplateScale is not { } stock) return false;
            scale = new Vector3(stock);
        }
        if (!Positive(scale) || !HasExtent(Max - Min) || !float.IsFinite(turn.LengthSquared()) || turn.LengthSquared() < 1e-8f)
            return false;
        var extent = (Max - Min) * scale;
        var offset = Vector3.Transform((Min * .5f + Max * .5f) * scale, Quaternion.Normalize(turn));
        if (!HasExtent(extent) || !float.IsFinite(offset.X) || !float.IsFinite(offset.Y) || !float.IsFinite(offset.Z))
            return false;
        center = new(pivot.X + offset.X, pivot.Y + offset.Y, pivot.Z + offset.Z);
        size = extent;
        return true;

        static bool Positive(Vector3 v) => v.X > 0 && v.Y > 0 && v.Z > 0 &&
            float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
        static bool HasExtent(Vector3 v) => v.X >= 0 && v.Y >= 0 && v.Z >= 0 && (v.X > 0 || v.Y > 0 || v.Z > 0) &&
            float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
    }
}

/// <summary>Client tick requests one model. Only Kiln's main tick reads game data. Frames read a complete snapshot.</summary>
internal sealed class PropPreviewLookup
{
    private sealed record Request(string Key, long NextRead, PropModelBox? Box);
    private Request? current;
    private readonly Func<string, PropModelBox?> measure;
    internal PropPreviewLookup(Func<string, PropModelBox?>? measure = null) => this.measure = measure ?? Measure;

    public void Clear()
    {
        if (Volatile.Read(ref current) is not null) Interlocked.Exchange(ref current, null);
    }

    public void Update(IShaperSession session, string? key, long now)
    {
        if (string.IsNullOrEmpty(key) || InvisiblePieces.Find(key) is not null) { Clear(); return; } // Read knows Shaper's own pieces
        var old = Volatile.Read(ref current);
        if (old is not null && old.Key == key && now < old.NextRead) return;
        // Keep a good outline visible during a periodic refresh, but never for a different template.
        var pending = new Request(key, now + 5000, old?.Key == key ? old.Box : null);
        Volatile.Write(ref current, pending);
        try
        {
            session.PostToTick(() =>
            {
                if (!ReferenceEquals(Volatile.Read(ref current), pending)) return;
                PropModelBox? box = null;
                try { box = measure(key); }
                catch (Exception e) when (e is InvalidOperationException or NotSupportedException or ArgumentException or
                    KeyNotFoundException or FormatException or OverflowException) { }
                // Clear, a new aim or a world change invalidates even a lookup already in progress.
                Interlocked.CompareExchange(ref current, new Request(key, now + (box.HasValue ? 5000 : 1000), box), pending);
            });
        }
        catch (InvalidOperationException) { Interlocked.CompareExchange(ref current, null, pending); }
    }

    internal PropModelBox? Read(string? key)
    {
        // Shaper's own pieces by their size, at once: another size is another template, and its outline would be gone for a tick.
        if (InvisiblePieces.Find(key) is { } piece) return InvisiblePieces.ModelBox(piece);
        var found = Volatile.Read(ref current);
        return found?.Key == key ? found?.Box : null;
    }

    private static PropModelBox? Measure(string name)
    {
        // An invisible wall of the game's has no model: what it blocks is all there is to show.
        if (PropCatalogue.IsWall(name))
            return Capabilities.Is("kiln.gamedata") ? WallBox(Content.Templates.Get(name)?.GetJson("ColliderResourceComponent")) : null;
        if (!Capabilities.Is("visuals.model_ref")) return null;
        if (!GameModelRef.TryParse("prop:" + name, out var model) ||
            !Visuals.TryGetModelBounds(model, out var min, out var max))
            return null;
        float? stock = null;
        if (Capabilities.Is("kiln.gamedata") && Content.Templates.Get(name) is { } template &&
            string.Equals(template.Name, name, StringComparison.Ordinal))
        {
            stock = ReadStockScale(
                () => template.GetNumber("ScaleComponent.uniformScale"),
                () => _ = template.GetJson("ScaleComponent"));
        }
        return new(min, max, stock);
    }

    /// <summary>A wall's box from its <c>ColliderResourceComponent</c>. Walls carry no size of their own: placed as they come, they are 1.</summary>
    internal static PropModelBox? WallBox(System.Text.Json.Nodes.JsonNode? component) =>
        PropBody.Read(component) is { } body ? new(body.Largest.Low, body.Largest.High, 1) : null;

    internal static float? ReadStockScale(Func<double> readUniformScale, Action probeScaleComponent)
    {
        try
        {
            double raw = readUniformScale();
            if (!double.IsFinite(raw) || raw <= 0) return null;
            float value = (float)raw;
            return float.IsFinite(value) && value > 0 ? value : null;
        }
        catch (KeyNotFoundException)
        {
            try { probeScaleComponent(); return null; }
            catch (KeyNotFoundException e)
            {
                return e.Message.EndsWith(": no component ScaleComponent", StringComparison.Ordinal) ? 1f : null;
            }
        }
    }

    public static void Draw(KilnShaper.Preview.WorldCanvas draw, WorldPosition pivot, Quaternion turn, Vector3 scale, PropModelBox? model, Color color)
    {
        if (model is { } box && box.TryPlace(pivot, turn, scale, out var center, out var size))
            PropsClientRuntime.DrawOutline(draw, center, Quaternion.Normalize(turn), size, color);
        else draw.Marker(pivot, color, 14, MarkerShape.Diamond);
    }
}
