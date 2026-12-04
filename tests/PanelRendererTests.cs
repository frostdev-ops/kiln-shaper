using Kiln;
using KilnShaper.Preview;
using KilnShaper.Protocol;
using Xunit;
namespace KilnShaper.Tests;
public sealed class PanelRendererTests
{
    private sealed class Batch : IPreviewFaceBatch
    {
        public bool Live { get; set; } = true;
        public bool Disposed, Hidden;
        public void Hide(bool hidden) => Hidden = hidden;
        public void Dispose() => Disposed = true;
    }
    private sealed class Backend : IPreviewFaceBackend
    {
        public bool Available { get; set; } = true;
        public List<Batch> Batches = [];
        public WorldFaceOptions? Options;
        public IPreviewFaceBatch Create(IReadOnlyList<WorldFace> f, WorldFaceOptions o)
        { Options = o; var b = new Batch(); Batches.Add(b); return b; }
    }
    private static ShaperPreview Layer(uint id = 1, PreviewKind kind = PreviewKind.Added, int count = 2) =>
        new(id, kind, .5, default, Enumerable.Repeat(new BuildSurfaceFace(new(1, 2, 3), BuildFaceDirection.PositiveY, 1, BuildBlockKind.Terrain), count).ToArray(), false, count);
    [Fact] public void Native_batch_uses_depth_priority_and_is_released_on_replace_and_drop()
    {
        var backend = new Backend(); using var r = new PreviewRenderer(backend); r.Begin(1); Assert.True(r.Add(Layer()));
        Assert.Equal(WorldFaceDepth.TestedOrPlain, backend.Options!.Depth); Assert.True(backend.Options.Priority > 0);
        Assert.Equal(0, r.DrawFallback((_, _) => Assert.Fail("Native batch should draw")));
        r.DrawFallback((_, _) => { }, false); Assert.True(backend.Batches[0].Hidden);
        r.Add(Layer(kind: PreviewKind.Removed)); Assert.True(backend.Batches[0].Disposed);
        r.Clear(); Assert.True(backend.Batches[1].Disposed);
    }
    [Fact] public void Missing_or_failed_native_faces_use_a_bounded_fallback()
    {
        var backend = new Backend { Available = false }; using var r = new PreviewRenderer(backend) { FallbackBudget = 1 };
        r.Begin(1); r.Add(Layer()); int n = 0; Assert.Equal(1, r.DrawFallback((_, _) => n++)); Assert.Equal(1, n);
        Assert.Equal(0, r.DrawFallback((_, _) => n++, false));
        backend.Available = true; r.Add(Layer()); backend.Batches[0].Live = false;
        Assert.Equal(1, r.DrawFallback((_, _) => n++));
    }
    [Fact] public void Faces_are_rebased_near_the_preview_instead_of_exceeding_the_native_origin_range()
    {
        var backend = new Backend(); using var r = new PreviewRenderer(backend); r.Begin(1);
        var layer = Layer() with { Faces = [new(new(500_000, 2, 3), BuildFaceDirection.PositiveY, 1, BuildBlockKind.Terrain)] };
        Assert.True(r.Add(layer)); Assert.Equal(250_000, backend.Options!.Origin.X);
    }
    [Fact] public void All_colours_share_one_fifty_thousand_face_budget()
    {
        using var r = new PreviewRenderer(new Backend { Available = false }); r.Begin(1);
        Assert.True(r.Add(Layer(count: 30_000))); Assert.False(r.Add(Layer(kind: PreviewKind.Touched, count: 20_001)));
        Assert.Equal(30_000, r.FaceCount); Assert.False(r.Add(Layer(id: 2)));
    }
}
