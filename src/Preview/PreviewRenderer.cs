using System.Numerics;
using Kiln;
using KilnShaper.Protocol;

namespace KilnShaper.Preview;

/// <summary>Thin render seam: TestKit has no K4 fake, so host tests record these calls instead of claiming GPU coverage.</summary>
public interface IPreviewFaceBatch : IDisposable
{
    bool Live { get; }
    void Hide(bool hidden);
}
public interface IPreviewFaceBackend
{
    bool Available { get; }
    IPreviewFaceBatch Create(IReadOnlyList<WorldFace> faces, WorldFaceOptions options);
}
public sealed class KilnFaceBackend : IPreviewFaceBackend
{
    public bool Available => Render.FacesAvailable;
    public IPreviewFaceBatch Create(IReadOnlyList<WorldFace> faces, WorldFaceOptions options) => new Batch(Render.CreateFaces(faces.ToArray(), options));
    private sealed class Batch(WorldFaceBatch batch) : IPreviewFaceBatch
    {
        public bool Live => batch.State == WorldFaceBatchState.Live;
        public void Hide(bool hidden) => batch.SetOptions(batch.Options with { Hidden = hidden });
        public void Dispose() => batch.Dispose();
    }
}

/// <summary>One preview, up to four colours and 50k faces altogether. Replacement and Esc always release the old GPU batch.</summary>
public sealed class PreviewRenderer(IPreviewFaceBackend backend) : IDisposable
{
    private IPreviewFaceBatch? batch;
    private readonly Dictionary<PreviewKind, ShaperPreview> layers = [];
    private WorldFace[] faces = [];
    public uint Id { get; private set; }
    public WorldPosition Origin { get; private set; }
    public bool Thinned { get; private set; }
    public int FaceCount => faces.Length;
    public int FallbackBudget { get; set; } = 2_000;
    public (WorldPosition Min, WorldPosition Max, Color Colour)? Box { get; private set; }
    /// <summary>Optional colour for each kind (s5-holo: the brush hologram's blue and red). Null: <see cref="SurfacePreview.Colour"/>.</summary>
    public Func<PreviewColour, Color>? Colours { get; init; }
    /// <summary>Optional change to the GPU batch's options (s5-holo: see-through where buried, its own priority). Null: the defaults.</summary>
    public Func<WorldFaceOptions, WorldFaceOptions>? Style { get; init; }
    public void Begin(uint id)
    {
        Clear(); Id = id;
    }
    public void ShowBox(WorldPosition min, WorldPosition max, Color colour) => Box = (min, max, colour);
    public bool Add(ShaperPreview preview)
    {
        if (Id == 0 || preview.Id != Id || !Enum.IsDefined(preview.Kind) ||
            !double.IsFinite(preview.CellSize) || preview.CellSize <= 0 || preview.CellSize > 1024 ||
            !Valid(preview.Origin.X) || !Valid(preview.Origin.Y) || !Valid(preview.Origin.Z) ||
            preview.Faces.Count > SurfacePreview.FaceLimit) return false;
        if (layers.Count > 0 && (layers.Values.First().Origin != preview.Origin || layers.Values.First().CellSize != preview.CellSize)) return false;
        var count = layers.Where(x => x.Key != preview.Kind).Sum(x => x.Value.Faces.Count) + preview.Faces.Count;
        if (count > SurfacePreview.FaceLimit) return false;
        foreach (var f in preview.Faces)
            if (!Enum.IsDefined(f.Direction) || !Enum.IsDefined(f.Kind)) return false;
        var reference = layers.Where(x => x.Key != preview.Kind).SelectMany(x => x.Value.Faces).Concat(preview.Faces).FirstOrDefault().Cell;
        var batchOrigin = new WorldPosition(preview.Origin.X + reference.X * preview.CellSize,
            preview.Origin.Y + reference.Y * preview.CellSize, preview.Origin.Z + reference.Z * preview.CellSize);
        if (!Valid(batchOrigin.X) || !Valid(batchOrigin.Y) || !Valid(batchOrigin.Z)) return false;
        layers[preview.Kind] = preview with { Faces = preview.Faces.ToArray() };
        Origin = batchOrigin;
        Thinned = layers.Values.Any(x => x.Thinned);
        faces = layers.OrderBy(x => x.Key).SelectMany(x => x.Value.Faces.Select(f => WorldFace.CellSide(
            new Vector3((float)(((long)f.Cell.X - reference.X) * preview.CellSize), (float)(((long)f.Cell.Y - reference.Y) * preview.CellSize), (float)(((long)f.Cell.Z - reference.Z) * preview.CellSize)),
            (float)preview.CellSize, (WorldCellSide)f.Direction, ColourOf((PreviewColour)x.Key)))).ToArray();
        batch?.Dispose(); batch = null;
        if (backend.Available && faces.Length > 0 && faces.All(InNativeRange))
        {
            var options = new WorldFaceOptions { Origin = Origin, Depth = WorldFaceDepth.TestedOrPlain, Priority = 50 };
            batch = backend.Create(faces, Style is { } style ? style(options) with { Origin = Origin } : options);
            if (!batch.Live) { batch.Dispose(); batch = null; }
        }
        return true;
    }
    private Color ColourOf(PreviewColour kind) => Colours?.Invoke(kind) ?? SurfacePreview.Colour(kind);
    private static bool InNativeRange(WorldFace f)
    {
        bool In(Vector3 p) => Math.Abs(p.X) <= 65536 && Math.Abs(p.Y) <= 65536 && Math.Abs(p.Z) <= 65536;
        return In(f.Corner) && In(f.Corner + f.EdgeU) && In(f.Corner + f.EdgeV) && In(f.Corner + f.EdgeU + f.EdgeV);
    }
    private static bool Valid(double v) => double.IsFinite(v) && Math.Abs(v) <= 1e9;
    public int DrawFallback(Action<WorldFace, WorldPosition> draw, bool hudShown = true)
    {
        batch?.Hide(!hudShown);
        if (!hudShown || batch is { Live: true }) return 0;
        int n = Math.Min(Math.Clamp(FallbackBudget, 0, SurfacePreview.FaceLimit), faces.Length);
        for (int i = 0; i < n; i++) draw(faces[(int)((long)i * faces.Length / n)], Origin);
        return n;
    }
    public void Frame(RenderFrameEvent frame)
    {
        if (Box is { } b && frame.PlayHudShown) frame.World.Box(b.Min, b.Max, b.Colour);
        DrawFallback((face, origin) =>
        {
            Span<Vector2> points = stackalloc Vector2[4];
            Span<Vector3> corners = [face.Corner, face.Corner + face.EdgeU, face.Corner + face.EdgeU + face.EdgeV, face.Corner + face.EdgeV];
            for (int i = 0; i < 4; i++)
            {
                var c = corners[i];
                if (!frame.Camera.Project(new(origin.X + c.X, origin.Y + c.Y, origin.Z + c.Z), frame.Width, frame.Height, out points[i], out _)) return;
            }
            frame.PlayHud.FillPolygon(points, face.Color);
        }, frame.PlayHudShown);
    }
    public void Clear()
    {
        batch?.Dispose(); batch = null; layers.Clear(); faces = []; Id = 0; Box = null; Thinned = false;
    }
    public void Dispose() => Clear();
}
