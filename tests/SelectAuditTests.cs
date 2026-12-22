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

        Assert.True(Sh(Ada, 111, "kept").Ok);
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

        Assert.True(Sh(Ada, 111, "kept").Ok);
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

    // The panel's own way: the preview's answer names the area, and Enter sends that back.
    [Fact]
    public void Enter_releases_the_previewed_area_also_when_the_list_was_read_again_meanwhile()
    {
        services.Kept.Record(new CellBox(0, 0, 0, 2 * Chunk, 4, 4), 111);
        services.Kept.Record(ChunkAt(100, 0, 0), 222);
        string token = Sh(Root, 999, RequestFlags.Preview, "release", "1").Data!.GetString(Panel.ShaperPreviewKeys.Token);
        Assert.NotEmpty(token);
        services.Kept.Record(new CellBox(100 * Chunk, 0, 0, 5 * Chunk, 4, 4), 222); // the largest now
        Assert.Equal(2, Sh(Root, 999, "kept").Data!.GetInt("count"));                // so the list calls it number 1

        var r = Sh(Root, 999, "release", "1", "preview.token=" + token);

        Assert.True(r.Ok, r.Text);
        Assert.Equal([new CellBox(0, 0, 0, 2 * Chunk, Chunk, Chunk)], world.Released);
        Assert.Equal([222UL], Assert.Single(services.Kept.Areas()).Owners);
    }

    [Fact]
    public void Enter_releases_nothing_when_the_previewed_area_changed_and_the_list_was_read_again()
    {
        services.Kept.Record(ChunkAt(0, 0, 0), 111);
        string token = Sh(Root, 999, RequestFlags.Preview, "release", "1").Data!.GetString(Panel.ShaperPreviewKeys.Token);
        services.Kept.Record(ChunkAt(1, 0, 0), 222); // someone builds against it
        Assert.True(Sh(Root, 999, "kept").Ok);

        var r = Sh(Root, 999, "release", "1", "preview.token=" + token);

        Assert.False(r.Ok);
        Assert.Contains("changed", r.Text);
        Assert.Empty(world.Released);
    }

    [Fact]
    public void A_preview_token_is_no_way_to_someone_elses_area()
    {
        services.Kept.Record(ChunkAt(0, 0, 0), 222);
        string token = Sh(Root, 999, RequestFlags.Preview, "release", "1").Data!.GetString(Panel.ShaperPreviewKeys.Token);
        Assert.Equal(RefusalCode.NoPermission, Sh(Ada, 111, "release", "1", "preview.token=" + token).Code);
        Assert.Empty(world.Released);
    }

    [Fact]
    public void A_number_from_a_later_page_keeps_its_meaning_when_the_first_page_is_read_again()
    {
        for (int i = 0; i < 14; i++) services.Kept.Record(ChunkAt(i * 10, 0, 0), 111);
        Assert.True(Sh(Ada, 111, "kept", "offset=12").Ok); // 13 is the area at x = 120 chunks
        services.Kept.Record(ChunkAt(131, 0, 0), 111);       // the one at 130 is the largest now: every other one moves up
        Assert.True(Sh(Ada, 111, "kept").Ok);

        Assert.True(Sh(Ada, 111, "release", "13").Ok);

        Assert.Equal([ChunkAt(120, 0, 0)], world.Released);
    }

    // The numbers move with every edit, and a release can't be undone: a number never shown means nothing.
    [Fact]
    public void A_typed_number_the_player_never_saw_releases_nothing()
    {
        services.Kept.Record(ChunkAt(0, 0, 0), 111);
        var r = Sh(Ada, 111, "release", "1");
        Assert.False(r.Ok);
        Assert.Contains("/sh kept", r.Text);
        Assert.Empty(world.Released);
        Assert.True(Sh(Ada, 111, RequestFlags.Preview, "release", "1").Ok); // a preview shows it
        Assert.True(Sh(Ada, 111, "release", "1").Ok);
    }

    // Only the chunks go, so what stands in an L's empty corner doesn't keep the L.
    [Fact]
    public void A_release_asks_for_the_chunks_that_go_not_the_box_around_them()
    {
        services.Kept.Record(new CellBox(0, 0, 0, 6 * Chunk, 4, 4), 111);
        services.Kept.Record(new CellBox(0, 0, 0, 4, 4, 6 * Chunk), 111);
        Assert.True(Sh(Ada, 111, "kept").Ok);
        AltarAt(new CellPos(4 * Chunk, 5, 4 * Chunk));
        AltarAt(new CellPos(5, Chunk + 1, 5)); // over it, not on it
        var there = new CellPos(3 * Chunk + 5, 5, 5);
        AltarAt(there);
        Assert.Equal(RefusalCode.Protected, Sh(Ada, 111, "release", "1").Code);
        Assert.Empty(world.Released);
        guard.Protected.RemoveAll(p => p.Box.Min == there);
        Assert.True(Sh(Ada, 111, "release", "1").Ok);
    }

    // As for an edit: nobody finds altars and full chests by asking about an area far away.
    [Fact]
    public void A_refused_release_names_only_what_the_player_could_see()
    {
        services.Kept.Record(ChunkAt(0, 0, 0), 111);
        Assert.True(Sh(Ada, 111, "kept").Ok);
        AltarAt(new CellPos(5, 5, 5));
        locator.Positions[Ada.Value] = new WorldPosition(5000, 0, 0);
        Assert.Equal("Something protected is in that area.", Sh(Ada, 111, "release", "1").Text);
        locator.Positions[Ada.Value] = new WorldPosition(12, 2, 2);
        Assert.Contains("Flame Altar (about 10 m west)", Sh(Ada, 111, "release", "1").Text);
        Assert.Empty(world.Released);
    }

    [Fact]
    public async Task A_release_that_is_canceled_partway_says_so_and_is_logged()
    {
        settings.EditMsPerTick = 0.25;
        var state = pipe.StateOf(Root);
        state.SetSelection(new CuboidSelection(new CellBox(0, 0, 0, 25_600, 64, 25_600))); // 10,000 boxes for Kiln
        using var cancel = new CancellationTokenSource();
        int ticks = 0;
        OperationContext Asked() => new(new ShaperCaller(Root, "root"), new ShaperRequest(1, "release", null, new ShaperArgs().Set("area", "selection"), RequestFlags.None),
            state, world, new ShaperPolicy(perms, () => settings).GrantFor(Root), null, null, null, cancel.Token, services, () => { if (++ticks == 3) cancel.Cancel(); return Task.CompletedTask; });

        var r = await new ReleaseOperation(services).RunAsync(Asked());

        Assert.False(r.Ok);
        Assert.InRange(world.Released.Count, 3, 9_999);
        Assert.Contains("already released", r.Text);
        Assert.Contains(log, l => l.Contains("released part of", StringComparison.Ordinal) && l.Contains($"({world.Released.Count} chunks)"));
        // Canceled before anything went.
        world.Released.Clear();
        Assert.Contains("Nothing was changed", (await new ReleaseOperation(services).RunAsync(Asked())).Text);
        Assert.Empty(world.Released);
    }

    // DATA-6: Kiln.Build stops a reversal when a tile doesn't load; the entry stays, and undoing again finishes it.
    [Fact]
    public void An_undo_that_stops_partway_says_how_to_finish_it()
    {
        world.HistoryThrows = _ => new BuildException("history: the voxel tiles under 0,0,0 +8x8x8 did not load", 1);
        var r = Sh(Ada, 0, "undo");
        Assert.False(r.Ok);
        Assert.Equal("Undo stopped because part of the area isn't loaded. Go closer and undo again to finish it.", r.Text);
        Assert.Contains(log, l => l.Contains("did not load"));
        world.HistoryThrows = null;
        Assert.True(Sh(Ada, 0, "undo").Ok);
    }

    [Fact]
    public void Several_undos_that_stop_partway_still_say_what_was_undone()
    {
        world.HistoryList.AddRange([new(9, "Walls", 5, default), new(8, "Fill", 7, default), new(7, "Paste", 11, default)]);
        world.HistoryThrows = n => n == 2 ? new BuildException("history: a voxel tile unloaded during reversal", 1) : null;
        var r = Sh(Ada, 0, "undo", "3");
        Assert.True(r.Ok, r.Text);
        Assert.Equal(1, r.Data!.GetInt("steps"));
        Assert.Contains("10 cells back", r.Text);
        Assert.Contains("Stopped after 1 of 3.", r.Text);
        Assert.Contains("undo again to finish it", r.Text);
        Assert.Equal(2, world.Undos.Count);
    }

    [Fact]
    public void A_redo_that_stops_partway_says_redo()
    {
        world.RedoList.Add(new(9, "Walls", 5, default));
        world.HistoryThrows = _ => new BuildException("kiln.build edit failed (7); see kiln.log", 7);
        var r = Sh(Ada, 0, "redo");
        Assert.False(r.Ok);
        Assert.Equal("Redo stopped before it was finished. Redo again to finish it.", r.Text);
    }

    // Going closer helps only where Kiln names ground that isn't loaded.
    [Fact]
    public void An_undo_that_Kiln_can_not_do_here_does_not_send_the_player_closer()
    {
        world.HistoryThrows = _ => new KilnUnavailableException("kiln.build", "the service did not load");
        var r = Sh(Ada, 0, "undo");
        Assert.False(r.Ok);
        Assert.DoesNotContain("closer", r.Text);
    }

    // PLAY-25: "선택 영역을 west 방향으로 3칸 늘렸습니다."
    [Theory]
    [InlineData("expand", "west", "서쪽")]
    [InlineData("contract", "east", "동쪽")]
    [InlineData("shift", "up", "위쪽")]
    [InlineData("shift", "down", "아래쪽")]
    [InlineData("expand", "north", "북쪽")]
    [InlineData("expand", "south", "남쪽")]
    public void Korean_replies_name_the_direction_in_Korean(string op, string typed, string said)
    {
        pipe.SetLanguage(Ada, "ko-kr");
        Assert.True(Sh(Ada, 0, "pos1", "pos=0,0,0").Ok);
        Assert.True(Sh(Ada, 0, "pos2", "pos=9,9,9").Ok);
        var r = Sh(Ada, 0, op, "3", typed);
        Assert.True(r.Ok, r.Text);
        Assert.Contains(said, r.Text);
        Assert.DoesNotMatch("[A-Za-z]", r.Text.Split('.')[0]); // the sentence that names it; the size after it has an "m"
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

    // "Jump to" showed changes past the 64th (historyEntries can be 1,024) and then said they weren't in the history.
    [Fact]
    public void Undo_jumps_to_a_change_past_the_64th()
    {
        for (int i = 100; i > 0; i--) world.HistoryList.Add(new(i, "Fill", 1, default));
        var r = Sh(Ada, 0, "undo", "to=20");
        Assert.True(r.Ok, r.Text);
        Assert.Equal(81, world.Undos.Count);
    }

    [Fact]
    public void Cancel_stops_between_two_undos()
    {
        world.HistoryList.AddRange([new(9, "Walls", 5, default), new(8, "Fill", 7, default), new(7, "Paste", 11, default)]);
        world.HistoryThrows = n => { if (n == 2) pipe.Cancel(Ada, 0); return null; };
        var r = Sh(Ada, 0, "undo", "3");
        Assert.True(r.Ok, r.Text);
        Assert.Equal(2, r.Data!.GetInt("steps"));
        Assert.Contains("Stopped after 2 of 3.", r.Text);
    }

    // ---- undo and redo get the checks every other edit gets ----

    private static readonly CellBox Ground = new(0, 0, 0, 4, 4, 4);

    // A 4 x 4 x 4 fill by Ada that Kiln's (fake) history can take back.
    private void Fill(EntityId who, int x = 0, string material = "1")
    {
        world.CellHistory ??= new FakeCellHistory(world);
        Assert.True(Sh(who, 0, "pos1", $"pos={x},0,0").Ok);
        Assert.True(Sh(who, 0, "pos2", $"pos={x + 3},3,3").Ok);
        var r = Sh(who, 0, "set", material);
        Assert.True(r.Ok, r.Text);
        Assert.Equal(64, Solid(x));
    }

    private int Solid(int x = 0) => world.Cells.Count(c => c.Key.X >= x && c.Key.X < x + 4 && !c.Value.IsAir);

    private void BaseOver(CellBox box, bool mine = false) => guard.Bases.Add(new TouchedBase("Bob's base", box, mine, mine ? "" : "You can't build in Bob's base."));

    private void AltarAt(CellPos p) => guard.Protected.Add((new CellBox(p.X, p.Y, p.Z, 1, 1, 1),
        new GuardedObject(new EntityId(77), "Flame Altar", world.CornerOf(p))));

    [Fact]
    public void Redo_changes_nothing_in_a_base_founded_there_since()
    {
        perms.Grant(Ada, ShaperNodes.Bases);
        Fill(Ada);
        Assert.True(Sh(Ada, 0, "undo").Ok);
        Assert.Equal(0, Solid());
        BaseOver(Ground);

        var preview = Sh(Ada, 0, RequestFlags.Preview, "redo");
        var r = Sh(Ada, 0, "redo");

        Assert.Equal((RefusalCode.Base, RefusalCode.Base), (preview.Code, r.Code));
        Assert.Contains("Bob's base", r.Text);
        Assert.Contains("stays in your history", r.Text);
        Assert.Equal(0, Solid());
        guard.Bases.Clear(); // the base is gone, or they were invited
        Assert.True(Sh(Ada, 0, "redo").Ok);
        Assert.Equal(64, Solid());
    }

    [Fact]
    public void Undo_takes_no_ground_from_under_a_protected_object()
    {
        Fill(Ada);
        AltarAt(new CellPos(1, 3, 1));

        var r = Sh(Ada, 0, "undo");

        Assert.Equal(RefusalCode.Protected, r.Code);
        Assert.Contains("Flame Altar", r.Text);
        Assert.Equal(64, Solid());
        guard.Protected.Clear();
        Assert.True(Sh(Ada, 0, "undo").Ok);
        Assert.Equal(0, Solid());
    }

    [Fact]
    public void Undo_follows_rights_taken_away_since_the_edit()
    {
        perms.Grant(Ada, ShaperNodes.Bases);
        BaseOver(Ground, mine: true);
        Fill(Ada);
        perms.Nodes[Ada.Value].Remove(ShaperNodes.Bases);
        Assert.Equal(RefusalCode.Base, Sh(Ada, 0, "undo").Code);
        perms.Grant(Ada, ShaperNodes.Bases);
        Assert.True(Sh(Ada, 0, "undo").Ok);
    }

    // A paste or cut can hold objects: without the right to change objects its undo and redo stay where they are.
    [Theory]
    [InlineData("undo")]
    [InlineData("redo")]
    public void A_step_with_objects_needs_the_right_to_change_objects(string step)
    {
        world.CellHistory = null;
        (step == "undo" ? world.HistoryList : world.RedoList).Add(new HistoryEntry(9, "Paste", 12, DateTimeOffset.UnixEpoch) { Objects = 2 });
        world.NextUndo = new HistoryStep(9, "Paste", 12, 0, true, "");

        var r = Sh(Ada, 0, step);

        Assert.Equal(RefusalCode.NoProps, r.Code);
        Assert.Contains("stays in your history", r.Text);
        Assert.Empty(world.Undos);
        Assert.Empty(world.Redos);
        perms.Grant(Ada, ShaperNodes.Props);
        Assert.True(Sh(Ada, 0, step).Ok);
        Assert.Single(step == "undo" ? world.Undos : world.Redos);
    }

    [Fact]
    public void Several_undos_stop_at_the_first_refused_one()
    {
        Fill(Ada, 0);
        Fill(Ada, 100);
        Fill(Ada, 200);
        BaseOver(new CellBox(100, 0, 0, 4, 4, 4));

        var preview = Sh(Ada, 0, RequestFlags.Preview, "undo", "3");
        Assert.Equal(1, preview.Data!.GetInt("steps"));
        Assert.Contains("Bob's base", preview.Text);
        var r = Sh(Ada, 0, "undo", "3");

        Assert.True(r.Ok, r.Text);
        Assert.Equal(1, r.Data!.GetInt("steps"));
        Assert.Contains("Bob's base", r.Text);
        Assert.Contains("Stopped after 1 of 3.", r.Text);
        Assert.Equal((64, 64, 0), (Solid(0), Solid(100), Solid(200)));
    }

    [Fact]
    public void An_admin_undoes_in_any_base_and_says_so_for_protected_objects()
    {
        Fill(Root);
        BaseOver(Ground);
        AltarAt(new CellPos(1, 3, 1));
        var typed = Sh(Root, 0, "undo");
        Assert.Equal(RefusalCode.Protected, typed.Code);
        Assert.Contains("add -p", typed.Text);
        var key = pipe.Submit(new ShaperCaller(Root, "p"), new ShaperRequest(1, "undo", null, new ShaperArgs(), RequestFlags.None)).GetAwaiter().GetResult();
        // for a game from before the History card's button; a newer one names that (AnywayWords)
        Assert.Equal("Flame Altar is protected. To do it anyway, type /sh undo -p. This change stays in your history.", key.Text);
        Assert.True(Sh(Root, 0, "undo", "-p").Ok);
        Assert.Equal(0, Solid());
    }

    private OperationOutcome FromPanel(EntityId who, string op, ShaperArgs? args = null, RequestFlags flags = RequestFlags.None) =>
        pipe.Submit(new ShaperCaller(who, "p"), new ShaperRequest(1, op, null, args ?? new ShaperArgs(), flags)).GetAwaiter().GetResult();

    // What the History card's button sends.
    private OperationOutcome Anyway(EntityId who, string op, OperationOutcome stopped) => FromPanel(who, op,
        new ShaperArgs().Set("to", stopped.Data!.GetLong(ShaperProtocol.AnywayKey)).Set(HistoryStepOperation.ShownSteps, 1), RequestFlags.IncludeProtected);

    [Fact]
    public void An_admin_s_panel_is_told_which_step_was_stopped_and_can_make_that_one_alone()
    {
        Fill(Root);
        Fill(Root, 100);
        long newest = world.History(pipe.StateOf(Root).HistoryOwner)[0].JournalId;
        AltarAt(new CellPos(101, 3, 1));
        AltarAt(new CellPos(1, 3, 1));
        var no = FromPanel(Root, "undo");
        Assert.Equal(RefusalCode.Protected, no.Code);
        Assert.Equal(newest, no.Data!.GetLong(ShaperProtocol.AnywayKey));
        string why = no.Data.GetString(ShaperProtocol.AnywayWhyKey);
        Assert.StartsWith("Flame Altar", why);
        Assert.EndsWith(" is protected.", why);
        Assert.Contains(no.Data.GetString(ShaperProtocol.AnywayTypedKey), no.Text);

        Assert.True(Anyway(Root, "undo", no).Ok);
        Assert.Equal((64, 0), (Solid(0) , Solid(100)));      // the other one stands
        Assert.Equal(RefusalCode.Protected, FromPanel(Root, "undo").Code); // and is stopped as before
        Assert.Equal(64, Solid(0));

        var again = FromPanel(Root, "redo");
        Assert.Equal((RefusalCode.Protected, newest), (again.Code, again.Data!.GetLong(ShaperProtocol.AnywayKey)));
        Assert.True(Anyway(Root, "redo", again).Ok);
        Assert.Equal((64, 64), (Solid(0), Solid(100)));
    }

    [Fact]
    public void The_button_never_takes_back_a_change_made_since()
    {
        Fill(Root);
        AltarAt(new CellPos(1, 3, 1));
        var no = FromPanel(Root, "undo");
        Fill(Root, 100);
        Assert.False(Anyway(Root, "undo", no).Ok);
        Assert.Equal((64, 64), (Solid(0), Solid(100)));
    }

    [Fact]
    public void A_step_stopped_after_others_is_told_with_what_was_done_and_its_preview_names_nothing_that_isn_t_there()
    {
        Fill(Root);
        Fill(Root, 100);
        long older = world.History(pipe.StateOf(Root).HistoryOwner)[1].JournalId;
        AltarAt(new CellPos(1, 3, 1));
        var shown = FromPanel(Root, "undo", new ShaperArgs().Set("count", 2), RequestFlags.Preview);
        Assert.True(shown.Ok, shown.Text);
        Assert.Contains("is protected. This change stays in your history.", shown.Text);
        Assert.DoesNotContain("anyway", shown.Text);
        Assert.False(shown.Data!.Has(ShaperProtocol.AnywayKey));

        var done = FromPanel(Root, "undo", new ShaperArgs().Set("count", 2));
        Assert.True(done.Ok, done.Text);
        Assert.Equal((older, 1), (done.Data!.GetLong(ShaperProtocol.AnywayKey), done.Data.GetInt("steps")));
        Assert.True(Anyway(Root, "undo", done).Ok);
        Assert.Equal((0, 0), (Solid(0), Solid(100)));
    }

    [Fact]
    public void Only_an_admin_s_panel_is_told_and_only_an_admin_gets_past_it()
    {
        Fill(Ada);
        AltarAt(new CellPos(1, 3, 1));
        var no = FromPanel(Ada, "undo");
        Assert.Equal(RefusalCode.Protected, no.Code);
        Assert.Null(no.Data);
        Assert.DoesNotContain("-p", no.Text);
        Assert.DoesNotContain("anyway", no.Text);
        Assert.False(FromPanel(Ada, "undo", null, RequestFlags.IncludeProtected).Ok);
        Assert.Equal(64, Solid());
        // typed, an admin reads what to type and nothing about a button
        Fill(Root, 100);
        AltarAt(new CellPos(101, 3, 1));
        Assert.Null(Sh(Root, 0, "undo").Data);
    }

    // What an admin changed with -p can go back without it: the object was there when they said so.
    [Fact]
    public void An_admins_include_protected_counts_for_its_undo()
    {
        AltarAt(new CellPos(1, 3, 1));
        world.CellHistory = new FakeCellHistory(world);
        Assert.True(Sh(Root, 0, "pos1", "pos=0,0,0").Ok);
        Assert.True(Sh(Root, 0, "pos2", "pos=3,3,3").Ok);
        Assert.True(Sh(Root, 0, "set", "1", "-p").Ok);
        Assert.True(Sh(Root, 0, "undo").Ok);
        Assert.Equal(0, Solid());
    }

    [Fact]
    public void An_undo_elsewhere_is_not_held_up_by_a_base()
    {
        Fill(Ada);
        BaseOver(new CellBox(500, 0, 0, 64, 64, 64));
        AltarAt(new CellPos(40, 0, 0));
        Assert.True(Sh(Ada, 0, "undo").Ok);
    }

    private const OperationTraits BrushDab = OperationTraits.Edits | OperationTraits.Destructive | OperationTraits.Brush;

    // The dabs of one held stroke, then its undo entry.
    private void Stroke(IEnumerable<OperationFootprint> dabs) => Stroke(dabs.Select(d => (d, (CellPos[]?)[])));

    // With the cells each dab fills (null: it writes nothing at all).
    private void Stroke(IEnumerable<(OperationFootprint Dab, CellPos[]? Fills)> dabs)
    {
        var state = pipe.StateOf(Ada);
        world.HistoryList.Add(new(1, "Before", 1, default));
        HistoryAreas.Of(state).Settle(state, world);
        var ctx = new OperationContext(new ShaperCaller(Ada, "p"), Dab(7), state, world, new ShaperPolicy(perms, () => settings).GrantFor(Ada), null, null, null, default, services);
        foreach (var (dab, fills) in dabs)
        {
            HistoryAreas.Open(state, world, Dab(7), dab, BrushDab, false);
            if (fills is null) continue;
            var plan = Ops.KernelPlan.From([.. fills.Select(c => new Core.CellChange(new(c.X, c.Y, c.Z), Core.Cell.Air, new(Voxel.Of(5, 255).Raw, false)))], dab.Box!.Value);
            foreach (var top in HistoryAreas.Writing(ctx)) top.Add(plan);
        }
        world.HistoryList.Insert(0, new(2, "Smooth", 1, default));
    }

    // A dab that was refused, or had nothing to change, did nothing an undo could take back.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void A_dab_that_wrote_nothing_does_not_hold_up_its_strokes_undo(int idle)
    {
        Stroke(Enumerable.Range(0, 3).Select(i => (new OperationFootprint(new CellBox(i * 100, 0, 0, 8, 8, 8), 0),
            i == idle ? null : new[] { new CellPos(i * 100 + 1, 7, 1) })));
        AltarAt(new CellPos(idle * 100 + 1, 8, 1)); // right on top of where it was
        AltarAt(new CellPos(idle * 100 + 1, 4, 1)); // and in the middle
        var r = Sh(Ada, 0, "undo");
        Assert.True(r.Ok, r.Text);
        AltarAt(new CellPos((idle + 1) % 3 * 100 + 1, 8, 1)); // on what another dab filled
        Assert.Equal(RefusalCode.Protected, Sh(Ada, 0, "undo").Code);
    }

    // Past the most areas a stroke keeps, two dabs become one area. What they did stays known, also when the newest dab lies closest to its
    // neighbour.
    [Theory]
    [InlineData(false)]
    [InlineData(true)] // and the newest was refused
    public void What_two_dabs_filled_stays_known_when_they_become_one_area(bool idle)
    {
        const int last = HistoryAreas.MostParts;
        static CellBox At(int i) => i < last ? new(i * 100, 0, 0, 8, 8, 8) : new((last - 1) * 100 + 8, 0, 0, 40, 8, 8); // the last one right beside the one before
        Stroke(Enumerable.Range(0, last + 1).Select(i => (new OperationFootprint(At(i), 0), i < last ? new[] { new CellPos(At(i).X, 7, 1) } : idle ? null : [])));
        AltarAt(new CellPos(At(last).X + 30, 8, 1)); // the last one filled nothing there
        Assert.True(Sh(Ada, 0, "undo").Ok);
        foreach (int i in new[] { 0, 1, last / 2, last - 1 })
        {
            guard.Protected.Clear();
            AltarAt(new CellPos(At(i).X, 8, 1));
            Assert.Equal(RefusalCode.Protected, Sh(Ada, 0, "undo").Code);
        }
        guard.Protected.Clear();
        AltarAt(new CellPos(last / 2 * 100 + 50, 8, 1)); // between two that stayed apart
        Assert.True(Sh(Ada, 0, "undo").Ok);
        Assert.InRange(HistoryAreas.Of(pipe.StateOf(Ada)).Parts(2), 1, HistoryAreas.MostParts);
    }

    // A held stroke is one undo entry of many dabs: checked along the stroke, not over the whole box around it.
    [Fact]
    public void A_strokes_undo_is_checked_along_the_stroke()
    {
        // an L, 200 dabs each way
        Stroke(Enumerable.Range(0, 400).Select(i => new OperationFootprint(i < 200 ? new CellBox(i * 2, 0, 0, 8, 8, 8) : new CellBox(400, 0, (i - 200) * 2, 8, 8, 8), 0)));

        AltarAt(new CellPos(100, 4, 300)); // inside the box around the stroke, far from it
        Assert.True(Sh(Ada, 0, "undo").Ok);
        Assert.InRange(guard.ProtectedCalls, 1, 8);
        Assert.Equal(guard.ProtectedCalls, guard.LightCalls); // no bodies measured, as for the dabs themselves
        AltarAt(new CellPos(404, 4, 300)); // on it
        Assert.Equal(RefusalCode.Protected, Sh(Ada, 0, "undo").Code);
    }

    // Smoothing round and round your own Flame Altar never touched it, so nothing stands in the way of taking it back.
    [Fact]
    public void A_stroke_around_an_altar_can_be_undone()
    {
        Stroke(Enumerable.Range(0, 720).Select(i => new OperationFootprint(
            new CellBox((int)(40 * Math.Cos(i * Math.Tau / 36)), 0, (int)(40 * Math.Sin(i * Math.Tau / 36)), 8, 8, 8), 0)));
        AltarAt(new CellPos(4, 4, 4));

        var r = Sh(Ada, 0, "undo");

        Assert.True(r.Ok, r.Text);
        Assert.InRange(guard.ProtectedCalls, 1, 2 * 720);
        AltarAt(new CellPos(44, 4, 4)); // where the ring passes
        Assert.Equal(RefusalCode.Protected, Sh(Ada, 0, "undo").Code);
    }

    private static OperationFootprint Ball(int x, int y, int z, int radius) =>
        new(new CellBox(x - radius, y - radius, z - radius, 2 * radius + 1, 2 * radius + 1, 2 * radius + 1), 0)
        {
            Scope = new FootprintScope(Adapters.CoreSelection.From(Core.Selections.Selection.Sphere(new Core.CellPos(x, y, z), radius)), 1),
        };

    // A dab that knows its shape keeps it for its undo.
    [Fact]
    public void A_round_dabs_undo_is_checked_by_the_ball_not_its_box()
    {
        Stroke(Enumerable.Range(0, 60).Select(i => Ball(i, 0, 0, 40)));
        AltarAt(new CellPos(30, 38, 38)); // in the corner of every box, outside every ball
        Assert.True(Sh(Ada, 0, "undo").Ok);
        AltarAt(new CellPos(30, 30, 0));
        Assert.Equal(RefusalCode.Protected, Sh(Ada, 0, "undo").Code);
    }

    [Fact]
    public void A_small_dab_in_the_corner_of_a_round_ones_box_counts_too()
    {
        Stroke([Ball(0, 0, 0, 40), Ball(36, 36, 36, 3)]);
        AltarAt(new CellPos(36, 36, 36));
        Assert.Equal(RefusalCode.Protected, Sh(Ada, 0, "undo").Code);
    }

    // A very long stroke: old and new dabs alike stay checked, close to where they were.
    [Fact]
    public void A_very_long_stroke_keeps_a_bounded_number_of_areas()
    {
        Stroke(Enumerable.Range(0, 5000).Select(i => new OperationFootprint(new CellBox(i * 2, 0, i % 2 * 4, 8, 8, 8), 0)));
        AltarAt(new CellPos(3000, 4, 40)); // beside it
        Assert.True(Sh(Ada, 0, "undo").Ok);
        foreach (int x in new[] { 1, 3001, 9999 })
        {
            guard.Protected.Clear();
            AltarAt(new CellPos(x, 4, 5));
            Assert.Equal(RefusalCode.Protected, Sh(Ada, 0, "undo").Code);
        }
        Assert.InRange(HistoryAreas.Of(pipe.StateOf(Ada)).Parts(2), 1, HistoryAreas.MostParts);
    }

    // An area too wide to remember column by column: one that is only repainted still keeps nothing back, any other may have changed anything.
    [Fact]
    public void A_very_wide_area_remembers_only_whether_its_ground_changed()
    {
        var top = new TopLayer(new CellBox(0, 0, 0, 5000, 4, 5000));
        CellBox spot = new(7, 3, 7, 2, 1, 2);
        Assert.True(top.Loses(spot, redo: false)); // it said nothing yet
        top.Begin();
        top.Add(new CellPos(9, 3, 9), (255, 255));
        top.Add(new CellPos(9, 2, 9), (0, 255)); // under the top layer
        Assert.True(top.Quiet);
        Assert.False(top.Loses(spot, redo: false));
        top.Add(new CellPos(4000, 3, 4000), (0, 255));
        top.Begin();
        top.Add(new CellPos(9, 3, 9), (255, 255));
        Assert.False(top.Quiet);
        Assert.True(top.Loses(spot, redo: false));
    }

    // An edit planned from the ground (a Blueprint fitted to its site) learns its area late.
    [Fact]
    public void An_area_noted_right_before_the_edit_writes_counts_for_its_undo()
    {
        var state = pipe.StateOf(Ada);
        world.HistoryList.Add(new(1, "Before", 1, default));
        HistoryAreas.Open(state, world, new ShaperRequest(1, "paste", null, new ShaperArgs(), RequestFlags.None),
            new OperationFootprint(null, 64), OperationTraits.Edits | OperationTraits.Destructive, false);
        HistoryAreas.Note(new OperationContext(new ShaperCaller(Ada, "p"), new ShaperRequest(1, "paste", null, new ShaperArgs(), RequestFlags.None),
            state, world, new ShaperPolicy(perms, () => settings).GrantFor(Ada), null, null, null, default, services), Ground);
        world.HistoryList.Insert(0, new(2, "Paste", 1, default));
        AltarAt(new CellPos(1, 3, 1));
        Assert.Equal(RefusalCode.Protected, Sh(Ada, 0, "undo").Code);
        guard.Protected.Clear();
        Assert.True(Sh(Ada, 0, "undo").Ok);
    }

    // Areas of changes that are gone (a new edit drops the redo list, the history has a depth) don't pile up.
    [Fact]
    public void Areas_of_changes_that_left_the_history_are_forgotten()
    {
        var state = pipe.StateOf(Ada);
        var areas = HistoryAreas.Of(state);
        for (int i = 1; i <= 50; i++)
        {
            HistoryAreas.Open(state, world, new ShaperRequest(1, "set", null, new ShaperArgs(), RequestFlags.None),
                new OperationFootprint(new CellBox(i * 10, 0, 0, 4, 4, 4), 0), OperationTraits.Edits, false);
            world.HistoryList.Insert(0, new(i, "Edit", 1, default));
            if (world.HistoryList.Count > 5) world.HistoryList.RemoveAt(5);
        }
        areas.Settle(state, world);
        Assert.Equal(5, areas.Entries);
        // One that was undone keeps its area for the redo.
        world.RedoList.Add(world.HistoryList[0]);
        world.HistoryList.RemoveAt(0);
        areas.Settle(state, world);
        Assert.Equal(5, areas.Entries);
        BaseOver(new CellBox(500, 0, 0, 4, 4, 4));
        Assert.Equal(RefusalCode.Base, Sh(Ada, 0, "redo").Code);
    }

    // Kiln finishes a small undo inside the call, so a jump far back would do all of them in one tick.
    [Fact]
    public async Task A_jump_far_back_goes_over_several_ticks()
    {
        int ticks = 0;
        var paced = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), replies, null, () => { ticks++; return Task.CompletedTask; });
        for (int i = 40; i > 0; i--) world.HistoryList.Add(new(i, "Fill", 1, default));
        world.HistoryThrows = _ => { Thread.Sleep(1); return null; };
        var r = await paced.Submit(new ShaperCaller(Ada, "p"), new ShaperRequest(1, "undo", null, new ShaperArgs().Set("to", 1), RequestFlags.None));
        Assert.True(r.Ok, r.Text);
        Assert.Equal(40, world.Undos.Count);
        Assert.InRange(ticks, 10, 200);
    }

    private static ShaperRequest Dab(long stroke) => new(1, "brush", null, new ShaperArgs().Set(Ops.BrushAim.StrokeKey, stroke), RequestFlags.None);

    // Two strokes, then another edit: each entry keeps its own area.
    [Fact]
    public void Each_entry_keeps_its_own_area()
    {
        var state = pipe.StateOf(Ada);
        void Edit(long id, int x, ShaperRequest request)
        {
            HistoryAreas.Open(state, world, request, new OperationFootprint(new CellBox(x, 0, 0, 4, 4, 4), 0), OperationTraits.Edits, false);
            world.HistoryList.Insert(0, new(id, "Edit " + id, 1, default));
        }
        var set = new ShaperRequest(1, "set", null, new ShaperArgs(), RequestFlags.None);
        Edit(1, 0, Dab(1));
        Edit(2, 100, Dab(2));
        Edit(3, 200, set);
        HistoryAreas.Of(state).Settle(state, world);
        BaseOver(new CellBox(100, 0, 0, 4, 4, 4));
        Assert.True(Sh(Ada, 0, "undo").Ok);
        world.HistoryList.RemoveAt(0);
        Assert.Equal(RefusalCode.Base, Sh(Ada, 0, "undo").Code);
        world.HistoryList.RemoveAt(0);
        Assert.True(Sh(Ada, 0, "undo").Ok);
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
        world.AssertUntouched();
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

    // ---- the curve ----

    [Fact]
    public void A_curve_that_would_pass_the_worlds_edge_is_refused_in_plain_words()
    {
        Adapters.CoreSelection.Register();
        Assert.True(Sh(Ada, 0, "curve", "add", "pos=2147483600,5,5").Ok);
        var move = Sh(Ada, 0, "curve", "move", "pos=2147483647,5,5");
        Assert.Equal(RefusalCode.TooLarge, move.Code);
        Assert.Contains("too far", move.Text);
        var thicker = Sh(Ada, 0, "curve", "radius=60");
        Assert.Equal(RefusalCode.TooLarge, thicker.Code);
        Assert.Contains("too big", thicker.Text);
        Assert.Equal(2147483600, CurveSelections.Held(pipe.StateOf(Ada))!.Points[0].Cell.X);
        Assert.Empty(log);
    }

    [Fact]
    public void Moving_a_curves_point_to_you_needs_a_world()
    {
        Adapters.CoreSelection.Register();
        Assert.True(Sh(Ada, 0, "curve", "add", "pos=5,5,5").Ok);
        locator.Positions[Ada.Value] = new WorldPosition(1, 1, 1);
        world.Available = false;
        Assert.Equal(RefusalCode.Unavailable, Sh(Ada, 0, "curve", "move").Code);
    }

    [Fact]
    public void Curve_mode_ends_with_the_session()
    {
        var session = new PanelSessionTests.Session();
        using var feature = new CurveClientFeature(session, () => true, _ => { }, _ => { });
        Assert.True(feature.TryCommand("sel", new ShaperArgs().Set("shape", "curve")));
        session.Connected = false;
        session.GrantChange();
        Assert.False(feature.On);
        // The next server starts with boxes: clicks set corners again until a curve is picked.
        session.Connected = true;
        session.GrantChange();
        Assert.False(feature.On);
        Assert.Null(feature.ArmedTool);
    }

    // ---- help ----

    private sealed class ObjectOp(string id) : ShaperOperation
    {
        public override string Id => id;
        public override string DisplayName => "Object";
        public override ShaperTabs Tab => ShaperTabs.Props;
        public override OperationTraits Traits => OperationTraits.Edits;
        public override string? PermissionNode => ShaperNodes.Props;
        public override string Usage => id + " <object>";
        public override Task<OperationOutcome> RunAsync(OperationContext context) => Done("");
    }

    [Fact]
    public void Help_leaves_out_what_needs_a_right_the_player_lacks()
    {
        registry.Register(new ObjectOp("prop-audit"));
        Assert.DoesNotContain("/sh help props", Sh(Ada, 0, "help").Text);
        Assert.DoesNotContain("prop-audit", Sh(Ada, 0, "help", "props").Text);
        Assert.Equal(RefusalCode.NoPermission, Sh(Ada, 0, "help", "prop-audit").Code);
        perms.Grant(Ada, ShaperNodes.Props);
        Assert.Contains("prop-audit", Sh(Ada, 0, "help", "props").Text);
        Assert.True(Sh(Ada, 0, "help", "prop-audit").Ok);
        Assert.Contains("prop-audit", Sh(Root, 0, "help", "props").Text);
    }

    [Fact]
    public void One_cell_back_is_said_as_one()
    {
        world.NextUndo = new(1, "Fill", 1, 1, false, "");
        world.HistoryList.Add(new(1, "Fill", 2, default));
        Assert.Contains("1 cell back as it was. 1 cell was left alone because someone changed it since.", Sh(Ada, 0, "undo").Text);
    }
}
