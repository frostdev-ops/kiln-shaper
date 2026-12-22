using Kiln;
using KilnShaper.CommandLine;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>Kept areas, undo and selection replies (audit of 1.7.2).</summary>
public sealed class SelectAuditTests
{
    private const int Chunk = 32; // cells along a kept chunk's edge
    private static readonly EntityId Ada = new(3), Root = new(5);
    private readonly FakeWorld world = new();
    private readonly FakeGuard guard = new();
    private readonly FakePermissions perms = new();
    private readonly FakeLocator locator = new();
    private readonly FakeReplies replies = new();
    private readonly OperationRegistry registry = new();
    private readonly ShaperServerSettings settings = new();
    private readonly List<string> log = [];
    private readonly ShaperServices services;
    private readonly RequestPipeline pipe;

    public SelectAuditTests()
    {
        services = new ShaperServices(world, guard, locator, () => settings, registry, log: log.Add);
        registry.Discover(services);
        ShaperStubs.RegisterMissing(registry);
        pipe = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), replies);
        perms.Grant(Ada, ShaperNodes.Use);
        perms.Grant(Root, ShaperNodes.Admin);
    }

    private OperationOutcome Sh(EntityId who, ulong steam, params string[] words) => Sh(who, steam, RequestFlags.None, words);

    private OperationOutcome Sh(EntityId who, ulong steam, RequestFlags flags, params string[] words)
    {
        var p = ShaperCommandLine.Parse(words, null, false, out var error) ?? throw new InvalidOperationException(error);
        return pipe.Submit(new ShaperCaller(who, "p", steam, true), new ShaperRequest(1, p.Op, null, p.Args, p.Flags | flags)).GetAwaiter().GetResult();
    }

    private static CellBox ChunkAt(int x, int y, int z) => new(x * Chunk, y * Chunk, z * Chunk, Chunk, Chunk, Chunk);

    private static bool Overlaps(CellBox a, CellBox b) =>
        a.X < b.End.X && b.X < a.End.X && a.Y < b.End.Y && b.Y < a.End.Y && a.Z < b.End.Z && b.Z < a.End.Z;

    // DATA-1: an L's bounding box also holds its empty corner, where someone else had built.
    [Fact]
    public void Releasing_an_area_leaves_other_areas_inside_its_bounding_box_alone()
    {
        services.Kept.Record(new CellBox(0, 0, 0, 6 * Chunk, 4, 4), 111);
        services.Kept.Record(new CellBox(0, 0, 0, 4, 4, 6 * Chunk), 111);
        var theirs = ChunkAt(4, 0, 4);
        services.Kept.Record(theirs, 222);
        Assert.Equal(2, services.Kept.Count);

        var r = Sh(Ada, 111, "release", "1");

        Assert.True(r.Ok, r.Text);
        Assert.NotEmpty(world.Released);
        Assert.DoesNotContain(world.Released, b => Overlaps(b, theirs));
        var left = Assert.Single(services.Kept.Areas());
        Assert.Equal([222UL], left.Owners);
        Assert.Equal(theirs, left.Bounds);
        // Every chunk of the L was released.
        for (int i = 0; i < 6; i++)
        {
            Assert.Contains(world.Released, b => b.Contains(new CellPos(i * Chunk, 0, 0)));
            Assert.Contains(world.Released, b => b.Contains(new CellPos(0, 0, i * Chunk)));
        }
    }

    // Kiln.Build walks every kept chunk per call, so a big solid area must not take a call per chunk.
    [Fact]
    public void A_big_area_is_released_in_few_boxes_that_Kiln_takes()
    {
        services.Kept.Record(new CellBox(0, 0, 0, 20 * Chunk, 5 * Chunk, 20 * Chunk), 111);

        Assert.True(Sh(Ada, 111, "release", "1").Ok);

        Assert.Equal(0, services.Kept.Count);
        Assert.InRange(world.Released.Count, 1, 40); // 2,000 chunks
        Assert.Equal(20L * 5 * 20 * Chunk * Chunk * Chunk, world.Released.Sum(b => b.Count));
        Assert.All(world.Released, b => Assert.True(b.Count <= 4_194_304 && b.SizeX <= 4096 && b.SizeY <= 4096 && b.SizeZ <= 4096, $"{b}"));
    }

    // DATA-8: the numbers follow the areas' sizes, so one that grows takes another one's number.
    [Fact]
    public void Release_takes_the_area_the_player_previewed_not_the_one_that_got_its_number()
    {
        services.Kept.Record(ChunkAt(0, 0, 0), 111);
        services.Kept.Record(ChunkAt(100, 0, 0), 222);
        var mine = ChunkAt(0, 0, 0);
        Assert.True(Sh(Root, 999, RequestFlags.Preview, "release", "1").Ok);

        services.Kept.Record(new CellBox(100 * Chunk, 0, 0, 3 * Chunk, 4, 4), 222); // now the largest: number 1
        var r = Sh(Root, 999, "release", "1");

        Assert.True(r.Ok, r.Text);
        Assert.Equal([mine], world.Released);
        Assert.Equal([222UL], Assert.Single(services.Kept.Areas()).Owners);
    }

    [Fact]
    public void Release_refuses_an_area_that_changed_since_the_player_looked()
    {
        services.Kept.Record(ChunkAt(0, 0, 0), 111);
        Assert.True(Sh(Root, 999, RequestFlags.Preview, "release", "1").Ok);
        services.Kept.Record(ChunkAt(1, 0, 0), 222); // someone builds against it: one area of both now

        var r = Sh(Root, 999, "release", "1");

        Assert.False(r.Ok);
        Assert.Contains("changed", r.Text);
        Assert.Empty(world.Released);
        // Looking again (the panel's preview, or the list) is what makes it releasable.
        Assert.True(Sh(Root, 999, RequestFlags.Preview, "release", "1").Ok);
        Assert.True(Sh(Root, 999, "release", "1").Ok);
        Assert.Equal(0, services.Kept.Count);
    }

    [Fact]
    public void A_number_from_the_list_keeps_meaning_the_area_it_was_listed_for()
    {
        services.Kept.Record(new CellBox(0, 0, 0, 2 * Chunk, 4, 4), 111);
        services.Kept.Record(ChunkAt(100, 0, 0), 111);
        Assert.Equal(2, Sh(Ada, 111, "kept").Data!.GetInt("count"));

        Assert.True(Sh(Ada, 111, "release", "1").Ok);
        // The other area is number 1 now. Typing the same line again doesn't release it by surprise.
        var again = Sh(Ada, 111, "release", "1");
        Assert.False(again.Ok);
        Assert.Contains("changed", again.Text);
        Assert.Equal(1, services.Kept.Count);
        Assert.True(Sh(Ada, 111, "release", "2").Ok);
        Assert.Equal(0, services.Kept.Count);
    }

    // KILN-2: the preview shows the chunks that go, not the box around them.
    [Fact]
    public void Release_previews_exactly_the_chunks_that_go()
    {
        services.Kept.Record(new CellBox(0, 0, 0, 2 * Chunk, 4, 4), 111);
        services.Kept.Record(new CellBox(0, 0, 0, 4, 4, 2 * Chunk), 111); // an L of three chunks

        var r = Sh(Ada, 111, RequestFlags.Preview, "release", "1");

        Assert.True(r.Ok, r.Text);
        var page = Assert.Single(replies.Previews).Page;
        Assert.Equal((PreviewKind.Removed, 16.0), (page.Kind, page.CellSize)); // whole chunks as cells
        var faces = BuildSurfacePage.Decode(page.Data).Faces;
        Assert.Equal([new CellPos(0, 0, 0), new CellPos(0, 0, 1), new CellPos(1, 0, 0)],
            faces.Select(f => f.Cell).Distinct().OrderBy(c => c.X).ThenBy(c => c.Z));
        Assert.Equal(3 * 6 - 2 * 2, faces.Count); // none between neighbours
        Assert.Equal(16, r.Data!.GetDouble(Panel.ShaperPreviewKeys.SizeX), 6); // the label is on one chunk, not around the empty corner
        // The client takes it.
        var client = new Preview.SurfacePreview();
        client.Begin(page.Id);
        Assert.True(client.Accept(new(page.Id, page.Page, page.Pages, page.CellSize, page.Origin, (Preview.PreviewColour)page.Kind, page.Data)));
        Assert.True(client.Complete);
    }

    // /sh release asks for a number "from /sh kept", which only said how many areas there are.
    [Fact]
    public void A_typed_kept_lists_the_numbers_and_where_the_areas_are()
    {
        locator.Positions[Ada.Value] = new WorldPosition(8, 1, 8);
        services.Kept.Record(ChunkAt(0, 0, 0), 111);
        services.Kept.Record(new CellBox(0, 0, 10 * Chunk, 2 * Chunk, 4, 4), 111);
        services.Kept.Record(ChunkAt(100, 0, 0), 222);

        var r = Sh(Ada, 111, "kept");
        Assert.Contains("1: 2 parts (about 152 m north), 2: 1 part (right next to you).", r.Text);
        Assert.DoesNotContain("3: ", r.Text); // someone else's
        // The panel draws the rows itself.
        var panel = pipe.Submit(new ShaperCaller(Ada, "p", 111), new ShaperRequest(1, "kept", null, new ShaperArgs(), RequestFlags.None)).GetAwaiter().GetResult();
        Assert.DoesNotContain("parts", panel.Text);
    }

    [Fact]
    public void A_long_typed_kept_says_how_to_read_on()
    {
        for (int i = 0; i < 14; i++) services.Kept.Record(ChunkAt(i * 10, 0, 0), 111);
        Assert.Contains("And 2 more: /sh kept offset=12", Sh(Ada, 111, "kept").Text);
        var rest = Sh(Ada, 111, "kept", "offset=12").Text;
        Assert.Contains("13: 1 part", rest);
        Assert.DoesNotContain("more:", rest);
    }

    // ---- a size limit counts every box right ----

    private void Limit(long cells) =>
        settings.Builder.MaxSelectionCells = settings.Trusted.MaxSelectionCells = settings.Limited.MaxSelectionCells = cells;

    private OperationOutcome Send(EntityId who, string op, SelectionWire area, params string[] words)
    {
        var args = new ShaperArgs();
        for (int i = 0; i < words.Length; i++) args.Set(ShaperArgs.PositionalKey(i), words[i]);
        return pipe.Submit(new ShaperCaller(who, "p", 0, false), new ShaperRequest(1, op, area, args, RequestFlags.None)).GetAwaiter().GetResult();
    }

    [Fact]
    public void A_size_limit_refuses_a_box_with_more_cells_than_a_number_can_hold()
    {
        Limit(1_000);
        var box = new CellBox(0, 0, 0, 4_194_304, 2_097_152, 2_097_152);
        var sent = Send(Ada, "set", new SelectionWire(SelectionShape.Cuboid, box, 1, []), "1");
        Assert.Equal(RefusalCode.TooLarge, sent.Code);
        Assert.Contains("1,000", sent.Text); // the limit's own words, not a later check's
        // The same area by its corners, then used.
        Assert.True(Sh(Ada, 0, "pos1", "pos=0,0,0").Ok);
        Assert.True(Sh(Ada, 0, "pos2", "pos=4194303,2097151,2097151").Ok);
        var typed = Sh(Ada, 0, "set", "1");
        Assert.Equal(RefusalCode.TooLarge, typed.Code);
        Assert.Contains("1,000", typed.Text);
        Assert.Empty(world.Jobs);
    }

    // Marking a new area goes through a huge box, from the old corner to the new one: only the edit checks the size.
    [Fact]
    public void A_box_over_the_limit_can_be_marked_but_not_filled()
    {
        Limit(1_000);
        Assert.True(Sh(Ada, 0, "pos1", "pos=0,0,0").Ok);
        Assert.True(Sh(Ada, 0, "pos2", "pos=999,99,999").Ok);
        Assert.Equal(RefusalCode.TooLarge, Sh(Ada, 0, "set", "1").Code);
        Assert.True(Sh(Ada, 0, "pos1", "pos=995,95,995").Ok);
        Assert.True(Sh(Ada, 0, "set", "1").Ok);
    }

    [Fact]
    public void Corners_too_far_apart_for_a_box_are_refused_and_change_nothing()
    {
        Assert.True(Sh(Ada, 0, "pos1", "pos=-2000000000,0,0").Ok);
        var r = Sh(Ada, 0, "pos2", "pos=2000000000,0,0");
        Assert.Equal(RefusalCode.BadArguments, r.Code);
        Assert.Contains("past the edge", r.Text);
        Assert.Null(pipe.StateOf(Ada).Selection);
        Assert.Null(pipe.StateOf(Ada).Pos2);
    }
}
