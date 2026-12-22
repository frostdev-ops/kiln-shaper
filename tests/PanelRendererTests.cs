using System.Numerics;
using Kiln;
using KilnShaper.PlanView;
using KilnShaper.Preview;
using KilnShaper.Protocol;
using Xunit;
namespace KilnShaper.Tests;
public sealed class PanelRendererTests
{
    private sealed class Batch(WorldFace[] faces, WorldFaceOptions options) : IPreviewFaceBatch
    {
        private bool live = true;
        public int LiveReads, HideCalls;
        public Action? Reading;
        public bool Live { get { LiveReads++; Reading?.Invoke(); return live && !Disposed; } set => live = value; }
        public WorldFace[] Faces => faces;
        public WorldFaceOptions Options => options;
        public bool Disposed, Hidden = options.Hidden;
        public void Hide(bool hidden) { Hidden = hidden; HideCalls++; }
        public void Dispose() => Disposed = true;
    }
    private sealed class Backend : IPreviewFaceBackend
    {
        public bool Available { get; set; } = true;
        public List<Batch> Batches = [];
        public Action? Creating;
        public IPreviewFaceBatch Create(IReadOnlyList<WorldFace> f, WorldFaceOptions o)
        { Creating?.Invoke(); var b = new Batch([.. f], o); Batches.Add(b); return b; }
    }
    private static ShaperPreview Layer(uint id = 1, PreviewKind kind = PreviewKind.Added, int count = 2) =>
        new(id, kind, .5, default, Enumerable.Repeat(new BuildSurfaceFace(new(1, 2, 3), BuildFaceDirection.PositiveY, 1, BuildBlockKind.Terrain), count).ToArray(), false, count);
    private static int Drawn(PreviewRenderer r, bool hud = true)
    {
        int n = 0;
        Assert.Equal(r.DrawFallback(0, (_, _, _) => n++, hud), n);
        return n;
    }

    [Fact] public void Native_batch_uses_depth_priority_and_is_released_on_replace_and_drop()
    {
        var backend = new Backend(); using var r = new PreviewRenderer(backend); r.Begin(1); Assert.True(r.Add(Layer()));
        Assert.Equal(WorldFaceDepth.TestedOrPlain, backend.Batches[0].Options.Depth); Assert.True(backend.Batches[0].Options.Priority > 0);
        Assert.Equal(0, Drawn(r));
        Assert.Equal(0, Drawn(r, hud: false)); Assert.True(backend.Batches[0].Hidden);
        Assert.Equal(0, Drawn(r)); Assert.False(backend.Batches[0].Hidden);
        Assert.True(r.Add(Layer(count: 3))); Assert.True(backend.Batches[0].Disposed); Assert.Equal(3, r.FaceCount);
        r.Clear(); Assert.True(backend.Batches[1].Disposed); Assert.Equal(0, r.FaceCount);
    }

    [Fact] public void A_preview_of_three_colours_makes_one_batch_per_colour_and_never_makes_one_again()
    {
        var backend = new Backend(); using var r = new PreviewRenderer(backend); r.Begin(1);
        PreviewKind[] kinds = [PreviewKind.Repainted, PreviewKind.Added, PreviewKind.Removed]; // as the pages happen to arrive
        for (int i = 0; i < kinds.Length; i++) Assert.True(r.Add(Layer(kind: kinds[i], count: 10 + i)));
        Assert.Equal([10, 11, 12], backend.Batches.Select(b => b.Faces.Length));
        Assert.All(backend.Batches, b => Assert.False(b.Disposed));
        for (int i = 0; i < kinds.Length; i++)
            Assert.All(backend.Batches[i].Faces, f => Assert.Equal(SurfacePreview.Colour((PreviewColour)kinds[i]), f.Color));
        Assert.Equal(33, r.FaceCount);
        r.Clear(); Assert.All(backend.Batches, b => Assert.True(b.Disposed));
    }

    [Fact] public void A_resting_preview_costs_no_calls_into_Kiln_per_frame()
    {
        long now = 1000;
        var backend = new Backend(); using var r = new PreviewRenderer(backend, () => now); r.Begin(1);
        r.Add(Layer()); r.Add(Layer(kind: PreviewKind.Removed));
        Assert.Equal(0, Drawn(r));
        foreach (var b in backend.Batches) b.LiveReads = b.HideCalls = 0;
        for (int i = 0; i < 120; i++) { now += 17; Assert.Equal(0, Drawn(r)); } // two seconds
        Assert.All(backend.Batches, b => { Assert.Equal(0, b.HideCalls); Assert.InRange(b.LiveReads, 1, 5); });
        // and none at all in memory
        Action<int, WorldFace, WorldPosition> nothing = static (_, _, _) => { };
        for (int i = 0; i < 100; i++) r.DrawFallback(0, nothing);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++) r.DrawFallback(0, nothing);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact] public void A_preview_dropped_while_a_frame_looks_at_it_is_not_drawn_by_hand()
    {
        var backend = new Backend(); using var r = new PreviewRenderer(backend); r.Begin(1); r.Add(Layer());
        backend.Batches[0].Reading = r.Clear; // the owner, on its own thread
        Assert.Equal(0, Drawn(r));
        Assert.True(backend.Batches[0].Disposed);
    }

    [Fact] public void A_later_kind_lies_over_an_earlier_one_whichever_page_came_first()
    {
        var backend = new Backend(); using var r = new PreviewRenderer(backend) { Style = HologramLook.Style }; r.Begin(1);
        foreach (var kind in new[] { PreviewKind.Touched, PreviewKind.Added, PreviewKind.Removed }) Assert.True(r.Add(Layer(kind: kind)));
        // Kiln draws the higher priority last, and of two equal ones the older
        Assert.Equal([backend.Batches[1], backend.Batches[2], backend.Batches[0]], backend.Batches.OrderBy(b => b.Options.Priority));
        Assert.Equal(3, backend.Batches.Select(b => b.Options.Priority).Distinct().Count());
        Assert.All(backend.Batches, b => Assert.InRange(b.Options.Priority, HologramLook.Priority, 49)); // under the panel's
    }

    [Fact] public async Task A_frame_does_not_wait_for_a_colour_that_is_being_made()
    {
        var backend = new Backend(); using var r = new PreviewRenderer(backend); r.Begin(1); r.Add(Layer());
        using var making = new ManualResetEventSlim(); using var done = new ManualResetEventSlim();
        backend.Creating = () => { making.Set(); done.Wait(TimeSpan.FromSeconds(20)); };
        var add = Task.Run(() => r.Add(Layer(kind: PreviewKind.Removed)), TestContext.Current.CancellationToken);
        Assert.True(making.Wait(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken));
        Assert.Equal(0, Drawn(r)); Assert.Equal(2, r.FaceCount); // the frame goes on with what is there
        done.Set();
        Assert.True(await add); Assert.Equal(4, r.FaceCount);
    }

    [Fact] public void A_preview_that_arrives_under_a_menu_stays_hidden_until_the_menu_closes()
    {
        var backend = new Backend(); using var r = new PreviewRenderer(backend);
        Drawn(r, hud: false);
        r.Begin(1); r.Add(Layer()); Assert.True(backend.Batches[0].Hidden);
        Drawn(r, hud: false); Assert.True(backend.Batches[0].Hidden);
        Drawn(r); Assert.False(backend.Batches[0].Hidden);
    }

    [Fact] public void Missing_or_failed_native_faces_use_a_bounded_fallback()
    {
        long now = 0;
        var backend = new Backend { Available = false }; using var r = new PreviewRenderer(backend, () => now) { FallbackBudget = 1 };
        r.Begin(1); r.Add(Layer()); Assert.Equal(1, Drawn(r));
        Assert.Equal(0, Drawn(r, hud: false));
        backend.Available = true; r.Add(Layer()); backend.Batches[0].Live = false;
        Assert.Equal(1, Drawn(r));
        r.Add(Layer()); Assert.Equal(0, Drawn(r));
        backend.Batches[1].Live = false; now += 1000; Assert.Equal(1, Drawn(r)); // it ended later
    }

    [Theory] [InlineData(0, 0)] [InlineData(1, 1)] [InlineData(7, 7)] [InlineData(100, 30)]
    public void The_fallback_is_spread_over_every_colour_and_the_same_each_frame(int budget, int expected)
    {
        using var r = new PreviewRenderer(new Backend { Available = false }) { FallbackBudget = budget }; r.Begin(1);
        r.Add(Layer(count: 20)); r.Add(Layer(kind: PreviewKind.Removed, count: 10));
        List<Color> one = [], two = [];
        Assert.Equal(expected, r.DrawFallback(one, (l, f, _) => l.Add(f.Color)));
        r.DrawFallback(two, (l, f, _) => l.Add(f.Color));
        Assert.Equal(one, two);
        if (expected >= 7) Assert.InRange(one.Count(c => c == SurfacePreview.Colour(PreviewColour.Removed)), expected / 3 - 1, expected / 3 + 1);
    }

    [Fact] public void Faces_are_rebased_near_the_preview_instead_of_exceeding_the_native_origin_range()
    {
        var backend = new Backend(); using var r = new PreviewRenderer(backend); r.Begin(1);
        BuildSurfaceFace At(int x) => new(new(x, 2, 3), BuildFaceDirection.PositiveY, 1, BuildBlockKind.Terrain);
        Assert.True(r.Add(Layer() with { Faces = [At(500_000)] })); Assert.Equal(250_000, backend.Batches[0].Options.Origin.X);
        // each colour from its own first face: the two are too far apart for one batch
        Assert.True(r.Add(Layer(kind: PreviewKind.Removed) with { Faces = [At(0)] })); Assert.Equal(0, backend.Batches[1].Options.Origin.X);
        // one colour that spans more than a batch reaches is drawn by hand
        Assert.True(r.Add(Layer(kind: PreviewKind.Touched) with { Faces = [At(0), At(500_000)] })); Assert.Equal(2, backend.Batches.Count);
        Assert.Equal(2, Drawn(r));
    }
    [Fact] public void All_colours_share_one_fifty_thousand_face_budget()
    {
        using var r = new PreviewRenderer(new Backend { Available = false }); r.Begin(1);
        Assert.True(r.Add(Layer(count: 30_000))); Assert.False(r.Add(Layer(kind: PreviewKind.Touched, count: 20_001)));
        Assert.Equal(30_000, r.FaceCount); Assert.False(r.Add(Layer(id: 2)));
    }
}
