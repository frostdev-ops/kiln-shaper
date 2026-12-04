using Kiln;
using KilnShaper.Protocol;

namespace KilnShaper;

/// <summary>The preview channel. The server reads a surface (K3, <c>Build.Surface</c>), splits its compact pages into
/// <see cref="ShaperPreviewPage"/> messages (<see cref="Split"/>, or <see cref="Operations.OperationContext.Preview(BuildSurface, PreviewKind)"/>);
/// the client joins them per request and colour (<see cref="PreviewAssembler"/>) and hands each finished
/// <see cref="ShaperPreview"/> to whoever draws it.</summary>
public static class PreviewPages
{
    /// <summary>One message per page, numbered, with the grid's cell size and origin.</summary>
    public static IReadOnlyList<ShaperPreviewPage> Split(uint requestId, IEnumerable<byte[]> pages, PreviewKind kind, double cellSize,
        WorldPosition origin)
    {
        var list = pages.ToList();
        var result = new ShaperPreviewPage[list.Count];
        for (int i = 0; i < list.Count; i++)
            result[i] = new ShaperPreviewPage(requestId, i, list.Count, cellSize, origin, kind, list[i]);
        return result;
    }
}

/// <summary>A finished preview of one colour: every face of one request's pages of one <see cref="PreviewKind"/>.</summary>
/// <param name="Id">The request id.</param>
/// <param name="Kind">What the faces show.</param>
/// <param name="CellSize">The server grid's cell size in metres.</param>
/// <param name="Origin">The server grid's origin.</param>
/// <param name="Faces">The faces, in world cells.</param>
/// <param name="Thinned">The server left faces out to stay in budget.</param>
/// <param name="TotalFaces">Faces before thinning.</param>
public sealed record ShaperPreview(uint Id, PreviewKind Kind, double CellSize, WorldPosition Origin,
    IReadOnlyList<BuildSurfaceFace> Faces, bool Thinned, int TotalFaces);

/// <summary>Joins preview pages into <see cref="ShaperPreview"/>s, per request and colour. A page of a newer request drops
/// the older ones' unfinished pages. Client main thread.</summary>
public sealed class PreviewAssembler
{
    private readonly Dictionary<PreviewKind, Preview.SurfacePreview> pending = [];
    private readonly HashSet<PreviewKind> finished = [];
    private uint newest;
    private int retained;

    /// <summary>Adds a page; returns the finished preview when this page completes it, else null. Bad pages are dropped
    /// (<paramref name="error"/> says why).</summary>
    public ShaperPreview? Add(ShaperPreviewPage page, out string? error)
    {
        error = null;
        if (page.Id == 0 || !Enum.IsDefined(page.Kind)) { error = "Invalid preview."; return null; }
        if (page.Id < newest) return null;
        if (page.Id > newest) { Clear(); newest = page.Id; }
        if (finished.Contains(page.Kind)) return null;
        if (!pending.TryGetValue(page.Kind, out var p))
        {
            p = new Preview.SurfacePreview(); p.Begin(page.Id); pending.Add(page.Kind, p);
        }
        if (!p.Accept(new(page.Id, page.Page, page.Pages, page.CellSize, page.Origin, (Preview.PreviewColour)page.Kind, page.Data)))
        {
            error = "Invalid or repeated preview page.";
            return null;
        }
        if (!p.Complete) return null;
        pending.Remove(page.Kind); finished.Add(page.Kind);
        if (retained + p.RawFaces.Count > Preview.SurfacePreview.FaceLimit) { error = "Preview is too large."; return null; }
        retained += p.RawFaces.Count;
        return new ShaperPreview(page.Id, page.Kind, p.CellSize, p.Origin, p.RawFaces, p.Thinned, p.TotalFaces);
    }

    /// <summary>Drops everything (preview closed).</summary>
    public void Clear()
    {
        pending.Clear(); finished.Clear(); newest = 0; retained = 0;
    }
}
