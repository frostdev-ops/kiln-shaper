using System.Numerics;
using Kiln;

namespace KilnShaper.Preview;

public enum PreviewColour { Added, Removed, Repainted, Overlap }
public sealed record SurfaceEnvelope(uint Id, int Page, int Pages, double CellSize, WorldPosition Origin, PreviewColour Colour, byte[] Data);

/// <summary>A bounded, request-scoped K3 surface assembly. Nothing is published until every nonoverlapping page arrives.
/// Callers serialize access with their UI/frame lock. The server supplies grid origin and cell size, including on joined clients.</summary>
public sealed class SurfacePreview
{
    public const int FaceLimit = 50_000;
    private readonly Dictionary<int, (BuildSurfacePage Page, PreviewColour Colour)> pages = [];
    private SurfaceEnvelope? first;
    private BuildSurfacePage? header;
    public uint Id { get; private set; }
    public bool Complete { get; private set; }
    public bool Thinned { get; private set; }
    public WorldPosition Origin { get; private set; }
    public IReadOnlyList<WorldFace> Faces { get; private set; } = [];
    public IReadOnlyList<BuildSurfaceFace> RawFaces { get; private set; } = [];
    public int TotalFaces { get; private set; }
    public double CellSize { get; private set; }
    public void Begin(uint id)
    {
        if (id == 0) throw new ArgumentOutOfRangeException(nameof(id));
        Clear(); Id = id;
    }
    public bool Accept(SurfaceEnvelope e)
    {
        // Bound the encoded payload before Decode allocates its face array.
        if (Id == 0 || e.Id != Id || Complete || e.Pages is < 1 or > 256 || e.Page < 0 || e.Page >= e.Pages ||
            pages.ContainsKey(e.Page) || !Enum.IsDefined(e.Colour) || e.Data is null || e.Data.Length > 61_024 ||
            !double.IsFinite(e.CellSize) || e.CellSize <= 0 || e.CellSize > 1024 ||
            !Valid(e.Origin.X) || !Valid(e.Origin.Y) || !Valid(e.Origin.Z)) return false;
        BuildSurfacePage p;
        try { p = BuildSurfacePage.Decode(e.Data); }
        catch (ArgumentException) { return false; }
        if (p.RetainedFaces > FaceLimit || (p.RetainedFaces == 0 && e.Pages != 1)) return false;
        if (first is not null && (first.Pages != e.Pages || first.CellSize != e.CellSize || first.Origin != e.Origin ||
            header!.Box != p.Box || header.TotalFaces != p.TotalFaces || header.RetainedFaces != p.RetainedFaces)) return false;
        foreach (var other in pages.Values)
            if (p.Offset < other.Page.Offset + other.Page.Faces.Count && other.Page.Offset < p.Offset + p.Faces.Count) return false;
        if (first is null) { first = e with { Data = [] }; header = p; Origin = e.Origin; }
        pages.Add(e.Page, (p, e.Colour));
        if (pages.Count != e.Pages) return true;
        if (pages.Values.Sum(x => x.Page.Faces.Count) != p.RetainedFaces)
        {
            // The complete set has a hole. Keep it invalid rather than drawing a plausible but wrong preview.
            pages.Clear(); first = null; header = null;
            return false;
        }
        var faces = new WorldFace[p.RetainedFaces];
        var raw = new BuildSurfaceFace[p.RetainedFaces];
        foreach (var (page, kind) in pages.Values)
        {
            for (var i = 0; i < page.Faces.Count; i++)
            {
                var face = page.Faces[i];
                raw[page.Offset + i] = face;
                var min = new Vector3((float)(face.Cell.X * e.CellSize), (float)(face.Cell.Y * e.CellSize), (float)(face.Cell.Z * e.CellSize));
                faces[page.Offset + i] = WorldFace.CellSide(min, (float)e.CellSize, (WorldCellSide)face.Direction, Colour(kind));
            }
        }
        Faces = Array.AsReadOnly(faces); RawFaces = Array.AsReadOnly(raw); CellSize = e.CellSize;
        TotalFaces = p.TotalFaces; Thinned = p.Thinned; Complete = true;
        // Release decoded pages as soon as the bounded render geometry exists.
        pages.Clear(); first = null; header = null;
        return true;
    }
    private static bool Valid(double v) => double.IsFinite(v) && Math.Abs(v) <= 1e9;
    public void Clear()
    {
        pages.Clear(); first = null; header = null; Id = 0; Complete = Thinned = false;
        Faces = []; RawFaces = []; TotalFaces = 0; CellSize = 0; Origin = default;
    }
    public static Color Colour(PreviewColour kind) => kind switch
    {
        PreviewColour.Added => new(65, 220, 100, 115),
        PreviewColour.Removed => new(240, 75, 65, 115),
        PreviewColour.Repainted => new(65, 135, 245, 115),
        PreviewColour.Overlap => new(245, 210, 65, 115),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
    /// <summary>Evenly thin on every frame, bounding projection work as well as polygon calls. Never accumulates across frames.</summary>
    public int Fallback(int budget, Action<WorldFace> draw)
    {
        var n = Math.Min(Math.Clamp(budget, 0, FaceLimit), Faces.Count);
        for (var i = 0; i < n; i++) draw(Faces[(int)((long)i * Faces.Count / n)]);
        return n;
    }
}
