using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>KILN-3: the kept areas are the ones Kiln really keeps, and an area belongs to those who really wrote in it.</summary>
public sealed class KeptChunkTests
{
    private const ulong Ada = 111, Bo = 222;
    private static readonly EntityId AdaId = new(3);
    private readonly List<KeptChunk> kiln = [];
    private long now;
    private KeptAreas kept;

    public KeptChunkTests() => kept = new KeptAreas(() => kiln, () => now);

    private static CellBox Chunk(int x, int z) => new(x * 32, 0, z * 32, 4, 4, 4);

    private void Write(int x, int z, ulong owner)
    {
        if (!kiln.Any(c => (c.X, c.Z) == (x, z))) kiln.Add(new KeptChunk(x, 0, z, false));
        kept.Record(Chunk(x, z), owner);
    }

    private ulong[][] Owners() => kept.Areas().Select(a => a.Owners.ToArray()).ToArray();

    [Fact]
    public void Only_chunks_kiln_keeps_count_and_those_a_base_saves_do_not()
    {
        Write(0, 0, Ada);
        Write(10, 0, Ada);
        kept.Record(Chunk(20, 0), Ada); // nothing changed there: Kiln keeps no chunk
        Assert.Equal(2, kept.Count);
        kiln[1] = kiln[1] with { SavedByBase = true };
        now += KeptAreas.RereadMs;
        var area = Assert.Single(kept.Areas());
        Assert.Equal((new CellBox(0, 0, 0, 32, 32, 32), 1), (area.Bounds, area.Chunks));
        Assert.Equal([new CellBox(0, 0, 0, 32, 32, 32)], area.Parts);
        // The base went: the area is back, and still Ada's.
        kiln[1] = kiln[1] with { SavedByBase = false };
        now += KeptAreas.RereadMs;
        Assert.Equal([[Ada], [Ada]], Owners());
    }

    [Fact]
    public void An_area_lists_its_chunks_one_box_each()
    {
        for (int i = 0; i < 3; i++) Write(i, i, Ada);
        var area = Assert.Single(kept.Areas());
        Assert.Equal((3, new CellBox(0, 0, 0, 96, 32, 96)), (area.Chunks, area.Bounds));
        Assert.Equal([new(0, 0, 0, 32, 32, 32), new(32, 0, 32, 32, 32, 32), new(64, 0, 64, 32, 32, 32)], area.Parts);
    }

    [Fact]
    public void A_chunk_kiln_no_longer_keeps_starts_anew()
    {
        Write(0, 0, Ada);
        Write(10, 0, Ada);
        Assert.Equal(2, kept.Count);
        kept.Saved();
        kiln.RemoveAt(0); // released by another mod
        now += KeptAreas.RereadMs;
        Assert.Equal(1, kept.Count);
        Assert.True(kept.Unsaved);
        Write(0, 0, Bo);
        Assert.Equal([[Bo], [Ada]], Owners());
    }

    [Fact]
    public void Ground_nobody_is_known_for_costs_no_player_their_right()
    {
        Write(0, 0, Ada);
        kiln.Add(new KeptChunk(1, 0, 0, null)); // another mod's edit, right beside
        now += KeptAreas.RereadMs;
        Assert.Equal([[Ada], [0]], Owners());
    }

    [Fact]
    public void Without_kilns_list_the_marks_count()
    {
        kept = new KeptAreas(() => null, () => now);
        kept.Record(Chunk(0, 0), Ada);
        Assert.Equal([[Ada]], Owners());
        // A world that is only just opening: an empty list drops no marks.
        kept = new KeptAreas(() => [], () => now);
        kept.Record(Chunk(0, 0), Ada);
        Assert.Empty(kept.Areas());
        Assert.Equal(1, kept.Chunks);
    }

    [Fact]
    public void Kilns_list_is_read_at_most_every_two_seconds()
    {
        int reads = 0;
        kept = new KeptAreas(() => { reads++; return kiln; }, () => now);
        for (int i = 0; i < 20; i++) _ = kept.Count;
        Assert.Equal(1, reads);
        kept.Forget(Chunk(0, 0)); // a release counts at once
        _ = kept.Count;
        Assert.Equal(2, reads);
    }

    [Fact]
    public void Until_the_next_save_a_bases_area_tells_which_chunks_it_saves()
    {
        KeptChunk[] chunks = [new(0, 0, 0, null), new(5, 0, 0, null), new(0, 0, 1, false)];
        var told = KilnBuildWorld.WithBases(chunks, [new CellBox(-10, -10, -10, 100, 100, 200)]);
        Assert.Equal([true, null, false], told.Select(c => c.SavedByBase));
        Assert.Same(chunks, KilnBuildWorld.WithBases(chunks, []));
    }

    // ---- who wrote where ----

    private readonly FakeWorld world = new() { Kept = [] };
    private readonly OperationRegistry registry = new();

    private RequestPipeline Pipe()
    {
        var perms = new FakePermissions().Grant(AdaId, ShaperNodes.Admin);
        var services = new ShaperServices(world, new FakeGuard(), new FakeLocator(), () => new ShaperServerSettings(), registry);
        return new RequestPipeline(services, new ShaperPolicy(perms, () => new ShaperServerSettings()), new FakeReplies());
    }

    private static OperationOutcome Run(RequestPipeline pipe, string op, RequestFlags flags = RequestFlags.None) =>
        pipe.Submit(new ShaperCaller(AdaId, "Ada", Ada), new ShaperRequest(1, op, null, new ShaperArgs(), flags)).GetAwaiter().GetResult();

    private const OperationTraits Fill = OperationTraits.Edits | OperationTraits.NeedsSelection | OperationTraits.Destructive;

    [Fact]
    public void A_long_curve_marks_the_chunks_it_passes_not_its_whole_box()
    {
        CoreSelection.Register();
        // A straight diagonal of 400 cells (200 m): its box is 13 x 13 chunks.
        var points = Enumerable.Range(0, 9).Select(i => (new CellPos(i * 50, 10, i * 50), 100)).ToList();
        var road = SelectionFactory.TryCreate(new SelectionWire(SelectionShape.Curve, new CellBox(0, 0, 0, 1, 1, 1), 1, [],
            new CurveWire(0, false, 2, 6, 1, points)), out var why) ?? throw new InvalidOperationException(why);
        world.Kept = null;
        var pipe = Pipe();
        registry.Register(new TestOp("pave", Fill)
        {
            FootprintOf = s => OperationFootprint.Of(s) with { Scope = new FootprintScope(s, 1) },
            Body = _ => Task.FromResult(OperationOutcome.Done("ok", 100)),
        });
        pipe.StateOf(AdaId).SetSelection(road);
        Assert.True(Run(pipe, "pave").Ok);
        Assert.InRange(pipe.Services.Kept.Chunks, 13, 60);
    }

    [Fact]
    public void What_kiln_says_it_wrote_counts_not_the_edits_box()
    {
        var pipe = Pipe();
        registry.Register(new TestOp("fill", Fill)
        {
            Body = _ =>
            {
                pipe.Wrote(AdaId, Chunk(3, 0));
                world.Kept!.Add(new KeptChunk(3, 0, 0, false));
                // It stopped partway: the ground it changed is kept all the same.
                return Task.FromResult(OperationOutcome.Refused(RefusalCode.WorldRefused, "stopped") with { CellsChanged = 10 });
            },
        });
        pipe.StateOf(AdaId).SetSelection(new CuboidSelection(new CellBox(0, 0, 0, 320, 4, 320)));
        Assert.False(Run(pipe, "fill").Ok);
        var area = Assert.Single(pipe.Services.Kept.Areas());
        Assert.Equal((96, Ada), (area.Bounds.X, Assert.Single(area.Owners)));
    }

    [Fact]
    public void An_edit_kiln_kept_nothing_of_makes_nobody_an_owner()
    {
        // Bo's ground; Ada's edit covers it and changes something there that the save doesn't keep (water, say).
        world.Kept!.Add(new KeptChunk(3, 0, 0, false));
        var pipe = Pipe();
        pipe.Services.Kept.Record(Chunk(3, 0), Bo);
        registry.Register(new TestOp("fill", Fill) { Body = _ => Task.FromResult(OperationOutcome.Done("ok", 100)) });
        pipe.StateOf(AdaId).SetSelection(new CuboidSelection(new CellBox(0, 0, 0, 320, 4, 320)));
        Assert.True(Run(pipe, "fill").Ok);
        Assert.Equal([Bo], Assert.Single(pipe.Services.Kept.Areas()).Owners);
    }

    [Fact]
    public void An_edit_that_stopped_partway_is_recorded_without_kilns_word_too()
    {
        world.Kept = null;
        var pipe = Pipe();
        registry.Register(new TestOp("fill", Fill)
        { Body = _ => Task.FromResult(OperationOutcome.Refused(RefusalCode.WorldRefused, "stopped") with { CellsChanged = 10 }) });
        pipe.StateOf(AdaId).SetSelection(new CuboidSelection(new CellBox(0, 0, 0, 4, 4, 4)));
        Run(pipe, "fill", RequestFlags.Temporary);
        Assert.Equal(0, pipe.Services.Kept.Count);
        Run(pipe, "fill");
        Assert.Equal(1, pipe.Services.Kept.Count);
    }
}
