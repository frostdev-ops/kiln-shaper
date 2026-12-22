using Kiln;
using KilnShaper.Client;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Preview;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using KilnShaper.Tools;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>s5-holo: the held brush's hologram. It shows the cells a dab would change, asks only once the aim settles, never
/// asks while dabbing, and clears quietly on a miss or when the brush isn't in use.</summary>
public sealed class BrushHologramTests
{
    internal sealed class Held : IHeldBrushView
    {
        public bool Active { get; set; } = true;
        public bool Dabbing { get; set; }
        public long Version { get; set; } = 1;
        public ShaperToolClick? Aim { get; set; } = At(10, 5, 10);
        public Func<ShaperToolClick, ShaperArgs?> Args { get; set; } = aim => aim.Ray is { Solid: { } solid }
            ? new ShaperArgs().Set("kind", "add").Set("radius", "3").Set("center", solid).Set("at", solid).Set("stroke", 7) : null;
        public bool HologramShowing { get; set; }
        public ShaperGrid Grid { get; set; } = ShaperGrid.Default;
        public int Takes;
        public void Take() => Takes++;
        public ShaperArgs? DabArgs(ShaperToolClick aim) => Args(aim);
    }

    internal sealed class Session : IShaperSession
    {
        public bool Connected { get; set; } = true;
        public ShaperGrant Grant { get; set; } = new(true, true, "admin", ShaperTabs.All, 4_000_000, 100, 10, false, true, true, true, true, false, 64, "Ready");
        public ShaperSelectionState Selection { get; set; } = new(0, null, null, null, 0);
        public bool Temporary { get; set; }
        public List<(uint Id, string Op, ShaperArgs Args, RequestFlags Flags, long Seed)> Sent = [];
        public bool CanSend = true;
        public uint Send(string op, ShaperArgs? args = null, RequestFlags flags = RequestFlags.None, SelectionWire? selection = null, long seed = 0)
        {
            if (!CanSend) return 0;
            uint id = (uint)Sent.Count + 100;
            Sent.Add((id, op, args ?? ShaperArgs.Empty, flags, seed));
            return id;
        }
        public void Cancel(uint id) { }
        public event Action<ShaperGrant>? GrantChanged;
        public event Action<ShaperSelectionState>? SelectionChanged;
        public event Action<ShaperProgress>? Progress;
        public event Action<ShaperResult>? Result;
        public event Action<ShaperRefusal>? Refusal;
        public event Action<ShaperPreview>? Preview;
        public int Listeners => (Result?.GetInvocationList().Length ?? 0) + (Refusal?.GetInvocationList().Length ?? 0) + (Preview?.GetInvocationList().Length ?? 0);
        public void Layer(uint id, PreviewKind kind, int faces = 3, double cellSize = .5) => Preview?.Invoke(new(id, kind, cellSize, default,
            Enumerable.Range(0, faces).Select(i => new BuildSurfaceFace(new(i, 4, 2), BuildFaceDirection.PositiveY, 1, BuildBlockKind.Terrain)).ToArray(), false, faces));
        public void Answer(uint id, ShaperArgs? data = null, bool ok = true) =>
            Result?.Invoke(new(id, "brush", ok, 0, 0, "Brush stroke (one sample) would change 9 cells.", data ?? Landed()));
        public void Refuse(uint id, RefusalCode code, string text = "Aim at the ground to brush.") => Refusal?.Invoke(new(id, "brush", code, text));
        public void Raise(ShaperPreview p) => Preview?.Invoke(p);
        public void Raise(ShaperResult r) => Result?.Invoke(r);
        public void Raise(ShaperRefusal r) => Refusal?.Invoke(r);
        public void Unused() { GrantChanged?.Invoke(Grant); SelectionChanged?.Invoke(Selection); Progress?.Invoke(new(0, ShaperJobState.Running, 0, 0, "")); }
    }

    internal sealed class Batch(IReadOnlyList<WorldFace> faces, WorldFaceOptions options) : IPreviewFaceBatch
    {
        public IReadOnlyList<WorldFace> Faces { get; } = faces.ToArray();
        public WorldFaceOptions Options { get; } = options;
        public bool Live => !Disposed;
        public bool Disposed { get; private set; }
        public void Hide(bool hidden) { }
        public void Dispose() => Disposed = true;
    }

    internal sealed class Backend : IPreviewFaceBackend
    {
        public bool Available => true;
        public List<Batch> Batches = [];
        public Batch? Shown => Batches.LastOrDefault(b => !b.Disposed);
        public IPreviewFaceBatch Create(IReadOnlyList<WorldFace> faces, WorldFaceOptions options)
        {
            var b = new Batch(faces, options);
            Batches.Add(b);
            return b;
        }
    }

    private sealed class Rig : IDisposable
    {
        public readonly Session Session = new();
        public readonly Held Held = new();
        public readonly Backend Backend = new();
        public long Now;
        public ShaperClientSettings? Settings = new();
        public bool Enabled { set => Settings!.ShowBrushHologram = value; }
        public readonly BrushHologram Hologram;
        public Rig() => Hologram = new BrushHologram(Session, Held, Backend, () => Now, () => Settings);

        /// <summary>Ticks every 10 ms up to <paramref name="until"/>.</summary>
        public void RunTo(long until)
        {
            while (Now < until) { Now = Math.Min(until, Now + 10); Hologram.Tick(); }
        }

        /// <summary>Lets the aim settle, then answers the request with one layer of <paramref name="kind"/> and a ring.</summary>
        public uint ShowOne(PreviewKind kind = PreviewKind.Added)
        {
            int before = Session.Sent.Count;
            RunTo(Now + 1000);
            Assert.Equal(before + 1, Session.Sent.Count);
            uint id = Session.Sent[^1].Id;
            Session.Layer(id, kind);
            Session.Answer(id);
            return id;
        }

        public void Dispose() => Hologram.Dispose();
    }

    private static ShaperToolClick At(int x, int y, int z) => new(new(x, y, z), false, KeyMods.None, false)
    { Ray = new AimRay(new WorldPosition(0, 2, 0), System.Numerics.Vector3.UnitX, new(x, y, z), new(x, y + 1, z)) };

    /// <summary>The server's answer: where it landed and how far it reaches, in cells.</summary>
    private static ShaperArgs Landed(string at = "10,5,10", string radius = "3") =>
        new ShaperArgs().Set(BrushAim.LandedKey, at).Set(BrushAim.RadiusKey, radius).Set("cells", 9);

    // ---- debounce ----

    [Fact]
    public void Waits_for_the_aim_to_settle_before_asking()
    {
        using var rig = new Rig();
        Assert.InRange(BrushHologram.QuietMs, 150, 250);
        rig.Hologram.Tick();
        rig.RunTo(BrushHologram.QuietMs - 10);
        Assert.Empty(rig.Session.Sent);
        rig.RunTo(BrushHologram.QuietMs + 10);
        var ask = Assert.Single(rig.Session.Sent);
        Assert.Equal("brush", ask.Op);
        Assert.True(ask.Flags.HasFlag(RequestFlags.Preview));
        Assert.Equal("1", ask.Args.Get("preview.auto"));
        // Exactly what a dab would send, plus the automatic-preview marker.
        Assert.Equal("10,5,10", ask.Args.Get("center"));
        Assert.Equal("add", ask.Args.Get("kind"));
        Assert.Equal("7", ask.Args.Get("stroke"));
        // A still aim asks once.
        rig.RunTo(5000);
        Assert.Single(rig.Session.Sent);
    }

    [Fact]
    public void A_moving_aim_asks_only_after_it_stops()
    {
        using var rig = new Rig();
        rig.ShowOne();
        // Sweep across ten cells, one every 100 ms: no asks while moving.
        for (int i = 1; i <= 10; i++)
        {
            rig.Held.Aim = At(10 + i, 5, 10);
            rig.RunTo(rig.Now + 100);
        }
        Assert.Single(rig.Session.Sent);
        rig.RunTo(rig.Now + BrushHologram.QuietMs + 20);
        Assert.Equal(2, rig.Session.Sent.Count);
        Assert.Equal("20,5,10", rig.Session.Sent[^1].Args.Get("center"));
    }

    [Fact]
    public void A_new_size_or_tool_asks_again_after_the_pause()
    {
        using var rig = new Rig();
        rig.ShowOne();
        rig.Held.Version++;
        rig.RunTo(rig.Now + BrushHologram.QuietMs - 20);
        Assert.Single(rig.Session.Sent);
        rig.RunTo(rig.Now + 50);
        Assert.Equal(2, rig.Session.Sent.Count);
    }

    [Fact]
    public void Small_camera_sway_past_the_crosshair_reach_is_not_a_move()
    {
        using var rig = new Rig();
        var far = new ShaperToolClick(default, true, KeyMods.None, false) { Ray = new AimRay(new WorldPosition(1, 2, 3), new(.6f, -.8f, 0)) };
        rig.Held.Aim = far;
        rig.Held.Args = aim => aim.Ray is not null ? new ShaperArgs().Set("kind", "dig").Set("ray", "1,2,3,0.6,-0.8,0") : null;
        rig.RunTo(1000);
        Assert.Single(rig.Session.Sent);
        for (int i = 0; i < 50; i++)
        {
            rig.Held.Aim = far with { Ray = new AimRay(new WorldPosition(1.01 + i % 2 * .02, 2, 3), new(.6f, -.8f + i % 2 * .0001f, 0)) };
            rig.RunTo(rig.Now + 30);
        }
        Assert.Single(rig.Session.Sent);
        // A real turn of the view is a move.
        rig.Held.Aim = far with { Ray = new AimRay(new WorldPosition(1, 2, 3), new(.8f, -.6f, 0)) };
        rig.RunTo(rig.Now + 1000);
        Assert.Equal(2, rig.Session.Sent.Count);
    }

    [Fact]
    public void Stays_within_the_servers_three_previews_a_second()
    {
        using var rig = new Rig();
        // The aim settles for just over the pause, then moves, again and again for ten seconds.
        for (int i = 0; i < 40; i++)
        {
            rig.Held.Aim = At(10 + i, 5, 10);
            rig.RunTo(rig.Now + BrushHologram.QuietMs + 20);
            if (rig.Session.Sent.Count > 0) rig.Session.Answer(rig.Session.Sent[^1].Id);
        }
        double seconds = rig.Now / 1000.0;
        Assert.True(rig.Session.Sent.Count <= Math.Ceiling(seconds * 3) + 1, $"{rig.Session.Sent.Count} asks in {seconds} s");
        Assert.True(BrushHologram.MinGapMs >= 334);
    }

    // ---- dabbing ----

    [Fact]
    public void Never_asks_while_dabbing_and_hides_the_hologram_meanwhile()
    {
        using var rig = new Rig();
        uint first = rig.ShowOne();
        Assert.True(rig.Hologram.Showing);
        Assert.NotNull(rig.Backend.Shown);
        rig.Held.Dabbing = true;
        rig.Hologram.Tick();
        Assert.False(rig.Hologram.Showing);
        Assert.Null(rig.Backend.Shown);                 // the GPU batch is released, nothing to flicker
        Assert.Null(rig.Hologram.Ring);
        for (int i = 0; i < 20; i++)
        {
            rig.Held.Aim = At(10 + i, 5, 10);
            rig.Held.Version++;
            rig.RunTo(rig.Now + 300);
        }
        Assert.Single(rig.Session.Sent);
        // A late answer to the old request doesn't bring it back mid-stroke.
        rig.Session.Layer(first, PreviewKind.Added);
        rig.Session.Answer(first);
        Assert.False(rig.Hologram.Showing);
        // The stroke ends: the ground changed, so it asks again after the pause, even with the aim unchanged.
        rig.Held.Dabbing = false;
        rig.RunTo(rig.Now + BrushHologram.QuietMs - 20);
        Assert.Single(rig.Session.Sent);
        rig.RunTo(rig.Now + 100);
        Assert.Equal(2, rig.Session.Sent.Count);
    }

    [Fact]
    public void After_a_dab_on_the_same_spot_it_asks_again()
    {
        using var rig = new Rig();
        rig.ShowOne();
        rig.Held.Dabbing = true;
        rig.RunTo(rig.Now + 50);
        rig.Held.Dabbing = false;
        rig.RunTo(rig.Now + 1000);
        Assert.Equal(2, rig.Session.Sent.Count);
        Assert.Equal(rig.Session.Sent[0].Args.Get("center"), rig.Session.Sent[1].Args.Get("center"));
    }

    // ---- clearing ----

    [Fact]
    public void A_miss_clears_the_hologram_quietly()
    {
        using var rig = new Rig();
        rig.ShowOne();
        rig.Held.Aim = At(40, 5, 10);
        rig.RunTo(rig.Now + 1000);
        Assert.Equal(2, rig.Session.Sent.Count);
        Assert.True(rig.Hologram.Showing);              // the old one stays until the answer
        rig.Session.Refuse(rig.Session.Sent[^1].Id, RefusalCode.Nothing);
        Assert.False(rig.Hologram.Showing);
        Assert.Null(rig.Backend.Shown);
        Assert.Null(rig.Hologram.Ring);
        Assert.False(rig.Held.HologramShowing);
        // No retry loop on a miss: the aim hasn't moved.
        rig.RunTo(rig.Now + 3000);
        Assert.Equal(2, rig.Session.Sent.Count);
    }

    [Theory]
    [InlineData(RefusalCode.BadArguments)]
    [InlineData(RefusalCode.Base)]
    [InlineData(RefusalCode.TooLarge)]
    public void Any_other_refusal_also_clears_quietly(RefusalCode code)
    {
        using var rig = new Rig();
        rig.ShowOne();
        rig.Held.Version++;
        rig.RunTo(rig.Now + 1000);
        rig.Session.Refuse(rig.Session.Sent[^1].Id, code, "Brush stroke would change nothing here.");
        Assert.False(rig.Hologram.Showing);
        Assert.Null(rig.Backend.Shown);
    }

    [Fact]
    public void Putting_the_brush_away_clears_it_and_stops_asking()
    {
        using var rig = new Rig();
        uint first = rig.ShowOne();
        Assert.True(rig.Held.HologramShowing);
        rig.Held.Active = false;
        rig.Hologram.Tick();
        Assert.False(rig.Hologram.Showing);
        Assert.False(rig.Held.HologramShowing);
        Assert.Null(rig.Backend.Shown);
        Assert.Null(rig.Hologram.Ring);
        rig.Held.Aim = At(1, 1, 1);
        rig.RunTo(rig.Now + 3000);
        Assert.Single(rig.Session.Sent);
        rig.Session.Layer(first, PreviewKind.Added);    // a late answer stays hidden
        rig.Session.Answer(first);
        Assert.False(rig.Hologram.Showing);
        // Back in hand: asks again once the aim settles.
        rig.Held.Active = true;
        rig.RunTo(rig.Now + 1000);
        Assert.Equal(2, rig.Session.Sent.Count);
    }

    [Fact]
    public void The_setting_off_shows_nothing_and_asks_nothing()
    {
        using var rig = new Rig();
        rig.ShowOne();
        rig.Enabled = false;
        rig.Hologram.Tick();
        Assert.False(rig.Hologram.Showing);
        Assert.False(rig.Held.HologramShowing);
        rig.Held.Version++;
        rig.RunTo(rig.Now + 3000);
        Assert.Single(rig.Session.Sent);
    }

    [Fact]
    public void No_permission_or_no_server_asks_nothing()
    {
        using var rig = new Rig();
        rig.Session.Connected = false;
        rig.RunTo(2000);
        rig.Session.Connected = true;
        rig.Session.Grant = ShaperGrant.None;
        rig.RunTo(4000);
        rig.Session.Grant = new(true, false, "builder", ShaperTabs.Shape, 4_000_000, 100, 10, false, true, true, true, true, false, 64, "Ready");
        rig.RunTo(6000);                                // a group without the brush tab
        Assert.Empty(rig.Session.Sent);
    }

    [Fact]
    public void Where_no_dab_would_happen_there_is_no_hologram()
    {
        using var rig = new Rig();
        rig.ShowOne();
        rig.Held.Aim = new ShaperToolClick(default, true, KeyMods.None, false);   // no ray, in the air: no dab
        rig.RunTo(rig.Now + 1000);
        Assert.Single(rig.Session.Sent);
        Assert.False(rig.Hologram.Showing);
        rig.Held.Aim = null;
        rig.RunTo(rig.Now + 1000);
        Assert.Single(rig.Session.Sent);
        Assert.False(rig.Hologram.Showing);
    }

    // ---- answers ----

    [Fact]
    public void Only_its_own_latest_answers_count()
    {
        using var rig = new Rig();
        uint first = rig.ShowOne();
        var shown = rig.Backend.Shown;
        // Someone else's preview (the panel's) is not the hologram's.
        rig.Session.Layer(9999, PreviewKind.Removed);
        rig.Session.Answer(9999);
        Assert.Same(shown, rig.Backend.Shown);
        rig.Held.Aim = At(30, 5, 10);
        rig.RunTo(rig.Now + 1000);
        uint second = rig.Session.Sent[^1].Id;
        Assert.NotEqual(first, second);
        // The old request's pages arriving late change nothing; the old hologram stays until the new one is ready.
        rig.Session.Layer(first, PreviewKind.Removed);
        Assert.Same(shown, rig.Backend.Shown);
        rig.Session.Layer(second, PreviewKind.Added);
        Assert.NotSame(shown, rig.Backend.Shown);
        Assert.True(shown!.Disposed);
        Assert.Equal(second, rig.Hologram.ShownId);
    }

    [Fact]
    public void Several_colours_of_one_answer_show_together()
    {
        using var rig = new Rig();
        rig.RunTo(1000);
        uint id = rig.Session.Sent[^1].Id;
        rig.Session.Layer(id, PreviewKind.Added, 4);
        rig.Session.Layer(id, PreviewKind.Removed, 2);
        rig.Session.Answer(id);
        Assert.Equal(6, rig.Hologram.FaceCount);
        var faces = rig.Backend.Batches.Where(b => !b.Disposed).SelectMany(b => b.Faces).ToArray();
        Assert.Equal(4, faces.Count(f => f.Color == HologramLook.Colour(PreviewColour.Added)));
        Assert.Equal(2, faces.Count(f => f.Color == HologramLook.Colour(PreviewColour.Removed)));
    }

    [Fact]
    public void The_answer_may_come_before_its_pages()
    {
        using var rig = new Rig();
        uint first = rig.ShowOne();
        rig.Held.Version++;
        rig.RunTo(rig.Now + 1000);
        uint id = rig.Session.Sent[^1].Id;
        rig.Session.Answer(id, Landed("1,2,3", "2"));
        Assert.Equal(new WorldPosition(.75, 1.25, 1.75), rig.Hologram.Ring!.Value.Centre);
        Assert.NotEqual(first, rig.Hologram.ShownId);   // the old cells don't stay under the new ring
        rig.Session.Layer(id, PreviewKind.Added, 5);
        Assert.Equal(5, rig.Hologram.FaceCount);
        Assert.True(rig.Hologram.Showing);
    }

    [Fact]
    public void A_newer_automatic_preview_elsewhere_makes_it_ask_once_more()
    {
        using var rig = new Rig();
        rig.ShowOne();
        rig.Held.Version++;
        rig.RunTo(rig.Now + 1000);
        Assert.Equal(2, rig.Session.Sent.Count);
        rig.Session.Refuse(rig.Session.Sent[^1].Id, RefusalCode.Busy, "A newer preview replaced this one.");
        Assert.True(rig.Hologram.Showing);              // replaced is not news: nothing flickers
        rig.RunTo(rig.Now + 1000);
        Assert.Equal(3, rig.Session.Sent.Count);
        rig.Session.Refuse(rig.Session.Sent[^1].Id, RefusalCode.Busy, "A newer preview replaced this one.");
        rig.RunTo(rig.Now + 3000);
        Assert.Equal(3, rig.Session.Sent.Count);        // once, so a busy panel can't start a loop
        Assert.False(rig.Hologram.Showing);
    }

    [Fact]
    public void An_unsent_ask_is_tried_again_later()
    {
        using var rig = new Rig();
        rig.Session.CanSend = false;
        rig.RunTo(1000);
        Assert.Empty(rig.Session.Sent);
        rig.Session.CanSend = true;
        rig.RunTo(2000);
        Assert.Single(rig.Session.Sent);
    }

    // ---- the ring ----

    [Fact]
    public void The_ring_marks_where_it_lands_and_how_far_it_reaches()
    {
        using var rig = new Rig();
        rig.ShowOne();
        var ring = rig.Hologram.Ring!.Value;
        // Cell (10,5,10)'s middle on the default half-metre grid; 3 cells = 1.5 m.
        Assert.Equal(new WorldPosition(5.25, 2.75, 5.25), ring.Centre);
        Assert.Equal(1.5, ring.Radius);
        Assert.Equal(HologramLook.RingColour("add"), ring.Colour);
        Assert.True(rig.Held.HologramShowing);
    }

    [Theory]
    [InlineData("add", false)]
    [InlineData("dig", true)]
    [InlineData("smooth", false)]
    [InlineData("paint", false)]
    [InlineData("flatten", false)]
    [InlineData("replace", false)]
    public void The_ring_is_red_for_dig_and_blue_otherwise(string kind, bool red)
    {
        var c = HologramLook.RingColour(kind);
        Assert.Equal(red, c.R > c.B);
        var ring = HologramRing.Read(Landed(), kind, ShaperGrid.Default);
        Assert.Equal(c, ring!.Value.Colour);
    }

    [Theory]
    [InlineData(null, "2")]
    [InlineData("1,2", "2")]
    [InlineData("1,2,x", "2")]
    [InlineData("1.5,2,3", "2")]
    [InlineData("1e12,2,3", "2")]
    [InlineData("1,2,3", "-1")]
    [InlineData("1,2,3", "Infinity")]
    public void A_bad_landing_draws_no_ring(string? landed, string radius)
    {
        var data = new ShaperArgs().Set(BrushAim.RadiusKey, radius);
        if (landed is not null) data.Set(BrushAim.LandedKey, landed);
        Assert.Null(HologramRing.Read(data, "add", ShaperGrid.Default));
        Assert.Null(HologramRing.Read(Landed(), "add", new ShaperGrid(0, default)));
    }

    [Fact]
    public void A_size_zero_brush_still_shows_a_small_ring()
    {
        var ring = HologramRing.Read(Landed(radius: "0"), "add", ShaperGrid.Default);
        Assert.Equal(.25, ring!.Value.Radius);          // half a cell
        // A server with another cell size: the ring follows its grid.
        var big = HologramRing.Read(Landed("2,0,0", "4"), "add", new ShaperGrid(2, new WorldPosition(100, 0, 0)))!.Value;
        Assert.Equal(new WorldPosition(105, 1, 1), big.Centre);
        Assert.Equal(8, big.Radius);
    }

    [Fact]
    public void A_ring_only_answer_still_counts_as_showing()
    {
        using var rig = new Rig();
        rig.RunTo(1000);
        rig.Session.Answer(rig.Session.Sent[^1].Id);
        Assert.Equal(0, rig.Hologram.FaceCount);
        Assert.True(rig.Hologram.Showing);
        Assert.True(rig.Held.HologramShowing);
    }

    // ---- colours ----

    [Theory]
    [InlineData(PreviewColour.Added, "blue")]
    [InlineData(PreviewColour.Repainted, "blue")]
    [InlineData(PreviewColour.Overlap, "blue")]
    [InlineData(PreviewColour.Removed, "red")]
    public void Hologram_colours_are_see_through_blue_and_red(PreviewColour kind, string hue)
    {
        var c = HologramLook.Colour(kind);
        if (hue == "blue") Assert.True(c.B > c.R && c.B > c.G, $"{kind} should be blue: {c.R},{c.G},{c.B}");
        else Assert.True(c.R > c.G && c.R > c.B, $"{kind} should be red: {c.R},{c.G},{c.B}");
        Assert.InRange((int)c.A, 40, 128);              // a soft hologram, not solid blocks
    }

    [Fact]
    public void The_hologram_draws_with_its_own_colours_and_shows_buried_cells_faintly()
    {
        using var rig = new Rig();
        rig.ShowOne(PreviewKind.Repainted);
        var batch = rig.Backend.Shown!;
        Assert.All(batch.Faces, f => Assert.Equal(HologramLook.Colour(PreviewColour.Repainted), f.Color));
        Assert.True(batch.Options.OccludedAlpha > 0);   // a dig's cells are inside the ground
        Assert.True(batch.Options.Priority < 50);       // the panel's own preview draws on top
    }

    [Fact]
    public void The_panel_renderer_keeps_its_exact_default_colours_and_options()
    {
        var backend = new Backend();
        using var r = new PreviewRenderer(backend);
        r.Begin(1);
        foreach (var kind in Enum.GetValues<PreviewKind>())
            Assert.True(r.Add(new ShaperPreview(1, kind, .5, default,
                [new BuildSurfaceFace(new((int)kind, 0, 0), BuildFaceDirection.PositiveY, 1, BuildBlockKind.Terrain)], false, 1)));
        var batches = backend.Batches;
        Assert.Equal([new Color(65, 220, 100, 115),     // added: green
            new Color(240, 75, 65, 115),                // removed: red
            new Color(65, 135, 245, 115),               // repainted: blue
            new Color(245, 210, 65, 115)],              // touched by a paste: yellow
            batches.Select(b => Assert.Single(b.Faces).Color));
        for (int i = 0; i < 4; i++) Assert.Equal(batches[i].Faces[0].Color, SurfacePreview.Colour((PreviewColour)i));
        var options = backend.Shown!.Options;
        var plain = new WorldFaceOptions();
        Assert.Equal(WorldFaceDepth.TestedOrPlain, options.Depth);
        Assert.Equal(50, options.Priority);
        Assert.Equal(plain.OccludedAlpha, options.OccludedAlpha);
        Assert.Equal(plain.CullBackFaces, options.CullBackFaces);
        Assert.Equal(plain.DepthBias, options.DepthBias);
    }

    // ---- lifecycle ----

    [Fact]
    public void Shaper_finds_it_with_the_feature_constructor()
    {
        Assert.Contains(typeof(BrushHologram), OperationRegistry.DiscoverTypes<IShaperClientFeature>(typeof(BrushHologram).Assembly));
        Assert.NotNull(typeof(BrushHologram).GetConstructor([typeof(ModContext), typeof(IShaperSession), typeof(Func<bool>)]));
        IShaperClientFeature feature = new Rig().Hologram;
        Assert.Null(feature.ArmedTool);                 // it never takes the mouse or the wheel
        Assert.False(feature.YieldsPointer);
        Assert.False(feature.TryWheel(1, false));
        feature.Dispose();
    }

    [Fact]
    public void Dispose_releases_the_batch_and_the_session()
    {
        var rig = new Rig();
        rig.ShowOne();
        Assert.Equal(3, rig.Session.Listeners);
        rig.Hologram.Dispose();
        Assert.Equal(0, rig.Session.Listeners);
        Assert.Null(rig.Backend.Shown);
        Assert.False(rig.Held.HologramShowing);
        rig.RunTo(rig.Now + 2000);
        Assert.Single(rig.Session.Sent);
    }

    [Fact]
    public void It_never_asks_for_a_change()
    {
        using var rig = new Rig();
        for (int i = 0; i < 30; i++)
        {
            rig.Held.Aim = At(i, 5, 10);
            rig.Held.Dabbing = i % 7 == 3;
            rig.RunTo(rig.Now + 400);
        }
        Assert.NotEmpty(rig.Session.Sent);
        Assert.All(rig.Session.Sent, s => Assert.True(s.Flags.HasFlag(RequestFlags.Preview)));
    }

    [Fact]
    public void Reads_the_held_brush_hub_one_snapshot_per_tick()
    {
        HeldBrush.Reset();
        try
        {
            var view = new KilnHeldBrushView();
            view.Take();
            Assert.False(view.Active);
            Assert.Null(view.Aim);
            long before = view.Version;
            var aim = At(3, 4, 5);
            HeldBrush.Set(true, false, BrushPreset.Default with { Kind = "dig", Size = 2 }, 1, aim, 40);
            HeldBrush.UseGrid(new ShaperGrid(1, default));
            // Until the next tick's snapshot, it reads the moment it took: never half of one state and half of another.
            Assert.False(view.Active);
            Assert.Null(view.DabArgs(aim));
            view.Take();
            Assert.True(view.Active);
            Assert.False(view.Dabbing);
            Assert.True(view.Version > before);
            Assert.Equal(aim, view.Aim);
            Assert.Equal(1, view.Grid.CellSize);
            var args = view.DabArgs(aim)!;
            Assert.Equal("dig", args.Get("kind"));
            Assert.Equal(HeldBrush.Snapshot().DabArgs(aim)!.Items, args.Items);
            view.HologramShowing = true;
            Assert.True(HeldBrush.HologramShowing);
            HeldBrush.Reset();
            Assert.False(view.HologramShowing);
        }
        finally { HeldBrush.Reset(); HeldBrush.UseGrid(ShaperGrid.Default); }
    }

    [Fact]
    public void The_hologram_reads_the_held_brush_once_at_the_start_of_each_tick()
    {
        using var rig = new Rig();
        rig.Hologram.Tick();
        Assert.Equal(1, rig.Held.Takes);
        rig.RunTo(1000);
        Assert.Equal(101, rig.Held.Takes);
    }

    // ---- the Settings tab's switch ----

    [Fact]
    public void The_hologram_setting_is_on_by_default_and_saved_in_the_client_file()
    {
        Assert.True(new ShaperClientSettings().ShowBrushHologram);
        using var kiln = new Kiln.TestKit.KilnHarness();
        kiln.Run(() =>
        {
            var config = Config.Register<ShaperClientSettings>(ConfigKind.Client, "brush-hologram-test");
            Assert.True(BrushHologram.SaveSetting(config, false, out var error), error);
            Assert.False(config.Value.ShowBrushHologram);
            Assert.Contains(BrushHologram.SettingKey, File.ReadAllText(config.FilePath));
            Assert.True(BrushHologram.SaveSetting(config, true, out error), error);
            Assert.True(config.Value.ShowBrushHologram);
            Assert.False(BrushHologram.SaveSetting(null, true, out error));
            Assert.NotEmpty(error);
        });
    }

    [Fact]
    public void The_settings_tab_switch_turns_the_hologram_off_and_on()
    {
        using var kiln = new Kiln.TestKit.KilnHarness();
        kiln.Run(() =>
        {
            // Named like the mod's own (kiln-shaper-client.json), which the panel looks up.
            var config = Config.Register<ShaperClientSettings>(ConfigKind.Client, "kiln-shaper");
            using var panel = new Panel.ShaperPanel(new PanelSessionTests.Session());
            Assert.True(panel.BrushHologramShown);
            panel.SetBrushHologram(false);
            Assert.False(panel.BrushHologramShown);
            panel.Tick();
            Assert.False(config.Value.ShowBrushHologram);
            panel.SetBrushHologram(true);
            panel.Tick();
            Assert.True(config.Value.ShowBrushHologram);
        });
    }

    private static string Root([System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, ".."));

    [Fact]
    public void The_settings_tab_draws_the_switch_with_wrapped_text()
    {
        string tab = File.ReadAllText(Path.Combine(Root(), "src/Panel/ShaperPanel.Tools.Settings.cs"));
        int settingsTab = tab.IndexOf("private void DrawSettings(", StringComparison.Ordinal);
        int next = tab.IndexOf("private void ", settingsTab + 10, StringComparison.Ordinal);
        Assert.Contains("DrawBrushHologram(ui);", tab[settingsTab..next]);
        int body = tab.IndexOf("private void DrawBrushHologram(", StringComparison.Ordinal);
        Assert.True(body >= 0);
        string method = tab[body..tab.IndexOf("\n    }\n", body, StringComparison.Ordinal)];
        Assert.Contains("ui.Toggle(ShaperLocale.Get(\"panel.settings.hologram\")", method);
        Assert.Equal("Brush hologram", ShaperLocale.Get("panel.settings.hologram"));
        Assert.Contains("PanelLayout.Note(ui, ", method);
    }

    // ---- review fixes (a1d3f26) ----

    [Fact]
    public void An_answer_for_an_aim_the_player_has_left_is_not_drawn()
    {
        using var rig = new Rig();
        uint first = rig.ShowOne();                     // the hologram at (10,5,10)
        var ring = rig.Hologram.Ring;
        rig.Held.Aim = At(20, 5, 10);
        rig.RunTo(rig.Now + 1000);
        uint second = rig.Session.Sent[^1].Id;          // asked about (20,5,10)
        rig.Held.Aim = At(30, 5, 10);                   // and moved on before it answered
        rig.Hologram.Tick();
        rig.Session.Layer(second, PreviewKind.Added);
        rig.Session.Answer(second, Landed("20,5,10"));
        Assert.Equal(first, rig.Hologram.ShownId);      // the hologram already drawn stays until the new one arrives
        Assert.Equal(ring, rig.Hologram.Ring);
        rig.RunTo(rig.Now + 1000);
        uint third = rig.Session.Sent[^1].Id;
        Assert.Equal("30,5,10", rig.Session.Sent[^1].Args.Get("center"));
        rig.Session.Layer(third, PreviewKind.Added);
        rig.Session.Answer(third, Landed("30,5,10"));
        Assert.Equal(third, rig.Hologram.ShownId);
    }

    [Fact]
    public void Back_to_the_first_spot_before_the_answer_asks_again_and_drops_the_stale_hologram()
    {
        using var rig = new Rig();
        uint stale = rig.ShowOne();                     // drawn for (10,5,10)
        rig.Held.Aim = At(20, 5, 10);                   // A
        rig.RunTo(rig.Now + 1000);
        uint a = rig.Session.Sent[^1].Id;
        rig.Held.Aim = At(25, 5, 10);                   // B, briefly
        rig.RunTo(rig.Now + 50);
        rig.Held.Aim = At(20, 5, 10);                   // A again
        rig.Hologram.Tick();
        rig.Session.Layer(a, PreviewKind.Added);        // A's first answer lands now: the player left A in between
        rig.Session.Answer(a, Landed("20,5,10"));
        Assert.Equal(stale, rig.Hologram.ShownId);
        rig.RunTo(rig.Now + 1000);
        Assert.Equal(3, rig.Session.Sent.Count);        // it asks about A again
        uint again = rig.Session.Sent[^1].Id;
        Assert.Equal("20,5,10", rig.Session.Sent[^1].Args.Get("center"));
        rig.Session.Layer(again, PreviewKind.Added);
        rig.Session.Answer(again, Landed("20,5,10"));
        Assert.Equal(again, rig.Hologram.ShownId);      // the stale one doesn't stay
        Assert.Equal(new WorldPosition(10.25, 2.75, 5.25), rig.Hologram.Ring!.Value.Centre);
    }

    [Fact]
    public void The_ring_moves_with_the_cells()
    {
        using var rig = new Rig();
        rig.ShowOne();
        Assert.NotNull(rig.Hologram.Ring);
        rig.Held.Version++;
        rig.RunTo(rig.Now + 1000);
        uint id = rig.Session.Sent[^1].Id;
        rig.Session.Layer(id, PreviewKind.Added);       // the new cells replace the old ones...
        Assert.Equal(id, rig.Hologram.ShownId);
        Assert.Null(rig.Hologram.Ring);                 // ...and the old ring goes with them
        rig.Session.Answer(id, Landed("1,2,3", "2"));
        Assert.Equal(new WorldPosition(.75, 1.25, 1.75), rig.Hologram.Ring!.Value.Centre);
    }

    [Fact]
    public void Cells_that_cannot_be_drawn_take_the_ring_with_them()
    {
        using var rig = new Rig();
        rig.RunTo(1000);
        uint id = rig.Session.Sent[^1].Id;
        rig.Session.Layer(id, PreviewKind.Added);
        rig.Session.Layer(id, PreviewKind.Removed, cellSize: .25);  // a second colour on another grid: refused
        rig.Session.Answer(id);
        Assert.Equal(0, rig.Hologram.FaceCount);
        Assert.Null(rig.Hologram.Ring);
        Assert.False(rig.Hologram.Showing);
        Assert.False(rig.Held.HologramShowing);
        // The same when the answer came first.
        rig.Held.Version++;
        rig.RunTo(rig.Now + 1000);
        id = rig.Session.Sent[^1].Id;
        rig.Session.Answer(id);
        Assert.NotNull(rig.Hologram.Ring);
        rig.Session.Layer(id, PreviewKind.Added);
        rig.Session.Layer(id, PreviewKind.Removed, cellSize: .25);
        Assert.Null(rig.Hologram.Ring);
        Assert.False(rig.Hologram.Showing);
    }

    [Fact]
    public void A_failed_hook_undoes_the_ones_before_it()
    {
        var session = new Session();
        Assert.Throws<InvalidOperationException>(() => new BrushHologram(session, new Held(), new Backend(), () => 0, () => null,
            _ => throw new InvalidOperationException("no frames here")));
        Assert.Equal(0, session.Listeners);
        var log = new List<string>();
        Func<IDisposable> Hook(string name) => () => { log.Add("+" + name); return new Detach(() => log.Add("-" + name)); };
        Assert.Throws<InvalidOperationException>(() => BrushHologram.Attach(Hook("tick"), Hook("frame"), () => throw new InvalidOperationException()));
        Assert.Equal(["+tick", "+frame", "-frame", "-tick"], log);
        log.Clear();
        var all = BrushHologram.Attach(Hook("tick"), Hook("frame"));
        all.Dispose();
        all.Dispose();
        Assert.Equal(["+tick", "+frame", "-frame", "-tick"], log);
    }

    private sealed class Detach(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }

    [Fact]
    public void A_missing_settings_file_is_looked_for_at_most_once_a_second()
    {
        long now = 0;
        int finds = 0;
        string? found = null;
        var lookup = new SettingsLookup<string>(() => { finds++; return found; }, () => now);
        for (; now < 10_000; now += 10) Assert.Null(lookup.Current);
        Assert.InRange(finds, 10, 11);
        found = "settings";
        now += SettingsLookup<string>.RetryMs;
        Assert.Equal("settings", lookup.Current);
        int after = finds;
        for (int i = 0; i < 100; i++) Assert.Equal("settings", lookup.Current);
        Assert.Equal(after, finds);                     // found once, kept
    }

    [Fact]
    public void The_fallback_budget_follows_the_settings()
    {
        using var rig = new Rig();
        rig.Settings!.FallbackFaceBudget = 500;
        rig.Hologram.Tick();
        Assert.Equal(500, rig.Hologram.FallbackBudget);
        rig.Settings.FallbackFaceBudget = 50_000;       // clamped like the panel's
        rig.Hologram.Tick();
        Assert.Equal(10_000, rig.Hologram.FallbackBudget);
        rig.Settings = null;                            // unreadable: on, and the budget stays
        rig.RunTo(1000);
        Assert.Single(rig.Session.Sent);
        Assert.Equal(10_000, rig.Hologram.FallbackBudget);
    }

    // ---- end to end: the held brush, the real server pipeline and the page assembler ----

    private static (RequestPipeline Pipe, FakeWorld World, FakeReplies Replies) Server()
    {
        var world = new FakeWorld { Solid = c => c.Y < 0, ApplyEdits = true };
        for (int x = -4; x <= 4; x++)
        for (int z = -4; z <= 4; z++)
        for (int y = -3; y <= -1; y++)
            world.Cells[new(x, y, z)] = Voxel.Of(5, 255);
        var registry = new OperationRegistry();
        var settings = new ShaperServerSettings();
        var services = new ShaperServices(world, new FakeGuard(), new FakeLocator(), () => settings, registry);
        registry.Discover(services);
        ShaperStubs.RegisterMissing(registry);
        var perms = new FakePermissions();
        perms.Grant(new EntityId(5), ShaperNodes.Admin);
        var replies = new FakeReplies();
        return (new RequestPipeline(services, new ShaperPolicy(perms, () => settings), replies, () => 0), world, replies);
    }

    /// <summary>Runs the hologram's latest ask on the server and hands every answer back the way ShaperClient does.</summary>
    private static async Task<OperationOutcome> Serve(RequestPipeline pipe, FakeReplies replies, Session session)
    {
        var ask = session.Sent[^1];
        replies.Previews.Clear();
        var outcome = await pipe.Submit(new ShaperCaller(new EntityId(5), "p"), new ShaperRequest(ask.Id, ask.Op, null, ask.Args, ask.Flags, ask.Seed));
        var assembler = new PreviewAssembler();
        foreach (var (_, page) in replies.Previews)
            if (assembler.Add(page, out _) is { } done) session.Raise(done);
        if (outcome.Ok) session.Raise(new ShaperResult(ask.Id, ask.Op, true, outcome.CellsChanged, outcome.JournalId, outcome.Text, outcome.Data ?? ShaperArgs.Empty));
        else session.Raise(new ShaperRefusal(ask.Id, ask.Op, outcome.Code, outcome.Text));
        return outcome;
    }

    [Fact]
    public async Task End_to_end_a_held_dig_shows_red_cells_and_its_ring_then_a_miss_clears_it_and_nothing_changes()
    {
        HeldBrush.Reset();
        HeldBrush.UseGrid(ShaperGrid.Default);
        try
        {
            var (pipe, world, replies) = Server();
            var before = world.Cells.ToDictionary();
            // Looking straight down from 10 m, past the crosshair's reach: the server follows the ray.
            var down = new ShaperToolClick(default, true, KeyMods.None, false)
            { Ray = new AimRay(new WorldPosition(0.25, 10, 0.25), -System.Numerics.Vector3.UnitY) };
            HeldBrush.Set(true, false, new BrushPreset("dig", 1, 1, "none"), 0, down, 3);
            var session = new Session();
            var backend = new Backend();
            long now = 0;
            using var hologram = new BrushHologram(session, new KilnHeldBrushView(), backend, () => now, () => null);
            for (; now <= 400; now += 10) hologram.Tick();
            var ask = Assert.Single(session.Sent);
            Assert.True(ask.Flags.HasFlag(RequestFlags.Preview));
            var outcome = await Serve(pipe, replies, session);
            Assert.True(outcome.Ok, outcome.Text);
            Assert.True(hologram.FaceCount > 0);
            Assert.All(backend.Shown!.Faces, f => Assert.Equal(HologramLook.Red, f.Color));
            var ring = hologram.Ring!.Value;
            Assert.Equal(ShaperGrid.Default.CenterOf(new CellPos(0, -1, 0)), ring.Centre);
            Assert.Equal(.5, ring.Radius);              // 1 cell on the half-metre grid
            Assert.Equal(HologramLook.RingColour("dig"), ring.Colour);
            Assert.True(HeldBrush.HologramShowing);     // ShaperClient leaves out its aim box
            // Looking up at the sky: a miss, cleared quietly.
            HeldBrush.Set(true, false, new BrushPreset("dig", 1, 1, "none"), 0,
                down with { Ray = new AimRay(new WorldPosition(0.25, 10, 0.25), System.Numerics.Vector3.UnitY) }, 3);
            for (long until = now + 1000; now <= until; now += 10) hologram.Tick();
            Assert.Equal(2, session.Sent.Count);
            var miss = await Serve(pipe, replies, session);
            Assert.Equal(RefusalCode.Nothing, miss.Code);
            Assert.False(hologram.Showing);
            Assert.False(HeldBrush.HologramShowing);
            // Previews only: the world is as it was.
            Assert.Empty(world.Jobs);
            Assert.Equal(before, world.Cells.ToDictionary());
        }
        finally
        {
            HeldBrush.Reset();
        }
    }

}
