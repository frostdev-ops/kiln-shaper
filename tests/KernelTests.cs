using Kiln;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>The kernel adapters (src/Ops): a preview sends K3 surface pages built from the same plan the apply writes,
/// and changes nothing.</summary>
public sealed class KernelTests
{
    private static readonly EntityId Root = new(5), Ada = new(3);
    private const byte Dirt = 5, Stone = 9, Brick = 200, Plank = 210;
    private readonly FakeWorld world = new() { ApplyEdits = true };
    private readonly FakePermissions perms = new();
    private readonly FakeReplies replies = new();
    private readonly OperationRegistry registry = new();
    private readonly ShaperServerSettings settings = new();
    private readonly FakeGuard guard = new();
    private readonly RequestPipeline pipe;
    private uint nextId = 1;

    public KernelTests()
    {
        var services = new ShaperServices(world, guard, new FakeLocator(), () => settings, registry);
        registry.Discover(services);
        ShaperStubs.RegisterMissing(registry);
        KilnShaper.Adapters.CoreSelection.Register(); // round areas, as the mod does when it starts
        pipe = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), replies);
        perms.Grant(Root, ShaperNodes.Admin);
        perms.Grant(Ada, ShaperNodes.Use);
        // Ground (dirt) below y=0 with a stone vein, an unpainted brick block and a painted plank on top.
        for (int x = -3; x <= 13; x++)
        for (int z = -3; z <= 13; z++)
        for (int y = -4; y < 0; y++)
            world.Cells[new CellPos(x, y, z)] = Voxel.Of(x == 5 && y == -2 ? Stone : Dirt, 255);
        world.Cells[new CellPos(3, 0, 3)] = Voxel.Of(Brick, 0);
        world.Blocks[new CellPos(3, 0, 3)] = true;
        world.Cells[new CellPos(6, 0, 6)] = Voxel.Of(Plank, 7);
        // Stale material on an air cell next to a surface (not a block).
        world.Cells[new CellPos(7, 0, 7)] = Voxel.Of(Brick, 0);
        world.Blocks[new CellPos(7, 0, 7)] = false;
    }

    private async Task Select(int x0, int y0, int z0, int x1, int y1, int z1)
    {
        Assert.True((await Run("pos1", RequestFlags.None, 0, $"{x0},{y0},{z0}")).Ok);
        Assert.True((await Run("pos2", RequestFlags.None, 0, $"{x1},{y1},{z1}")).Ok);
    }

    private Task<OperationOutcome> Run(string op, RequestFlags flags, long seed, params string[] words)
    {
        var p = KilnShaper.CommandLine.ShaperCommandLine.Parse(words, op, false, out var error) ?? throw new InvalidOperationException(error);
        return pipe.Submit(new ShaperCaller(Root, "root"), new ShaperRequest(nextId++, p.Op, null, p.Args, flags | p.Flags, seed));
    }

    private sealed record Round(OperationOutcome Preview, List<BuildSurfacePage> Pages, Dictionary<PreviewKind, List<BuildSurfaceFace>> Faces,
        OperationOutcome Apply, Dictionary<CellPos, (Voxel Before, Voxel After)> Applied, bool CountEmpty);

    /// <summary>Preview, check it changed nothing, then apply with the same words and seed.</summary>
    private async Task<Round> PreviewThenApply(string op, long seed, params string[] words)
    {
        var before = new Dictionary<CellPos, Voxel>(world.Cells);
        replies.Previews.Clear();
        int jobs = world.Jobs.Count;
        var preview = await Run(op, RequestFlags.Preview, seed, words);
        Assert.True(preview.Ok, preview.Text);
        Assert.Equal(jobs, world.Jobs.Count);
        Assert.Equal(before, world.Cells);
        Assert.Equal(0L, preview.CellsChanged);
        var pages = new List<BuildSurfacePage>();
        var faces = new Dictionary<PreviewKind, List<BuildSurfaceFace>>();
        foreach (var (_, page) in replies.Previews)
        {
            Assert.True(page.Data.Length <= ShaperProtocol.PreviewPageBytes + 1024);
            var decoded = BuildSurfacePage.Decode(page.Data);
            pages.Add(decoded);
            if (!faces.TryGetValue(page.Kind, out var list)) faces[page.Kind] = list = [];
            list.AddRange(decoded.Faces);
        }
        if (preview.Data!.GetInt("added") + preview.Data.GetInt("removed") + preview.Data.GetInt("repainted") > 0) Assert.NotEmpty(pages);
        else Assert.Empty(pages);
        world.Written.Clear();
        var apply = await Run(op, RequestFlags.None, seed, words);
        Assert.True(apply.Ok, apply.Text);
        var applied = world.Written.ToDictionary(kv => kv.Key, kv => (before.TryGetValue(kv.Key, out var b) ? b : default, kv.Value));
        return new Round(preview, pages, faces, apply, applied, words.Contains("fragments=yes"));
    }

    private bool BlockAt(CellPos p, Dictionary<CellPos, Voxel> cells) =>
        cells.TryGetValue(p, out var v) && (v.IsBuilding ? v.Fill != 0 || world.Blocks.GetValueOrDefault(p, true) : v.Fill != 0);

    /// <summary>The preview's faces are exactly where the apply changed cells: every face's cell was changed in the way its
    /// colour says, and every changed cell on the outside of its colour's volume has a face.</summary>
    private void PreviewMatchesApply(Round r)
    {
        var after = new Dictionary<CellPos, Voxel>(world.Cells);
        var before = new Dictionary<CellPos, Voxel>(after);
        foreach (var (p, (b, _)) in r.Applied) before[p] = b;
        // Explicit occupancy answers describe the original fixture (including stale material on air), not a block
        // just written there. A written building stays occupied even when its paint byte is zero.
        bool Occupied(Dictionary<CellPos, Voxel> cells, CellPos p) =>
            ReferenceEquals(cells, after) && r.Applied.TryGetValue(p, out var change)
                ? change.After.IsBuilding || change.After.Fill != 0
                : BlockAt(p, cells);
        PreviewKind KindOf(CellPos p) =>
            !Occupied(before, p) && Occupied(after, p) ? PreviewKind.Added
            : Occupied(before, p) && !Occupied(after, p) ? PreviewKind.Removed
            : PreviewKind.Repainted;
        bool Visible(CellPos p) => Occupied(before, p) || Occupied(after, p);
        int count = r.CountEmpty ? r.Applied.Count : r.Applied.Keys.Count(Visible);
        Assert.Equal(count, r.Preview.Data!.GetInt("cells"));
        Assert.Equal(count, r.Apply.Data!.GetInt("cells"));
        var faceCells = new Dictionary<PreviewKind, HashSet<CellPos>>();
        foreach (var (kind, faces) in r.Faces)
        {
            faceCells[kind] = [];
            foreach (var f in faces)
            {
                Assert.True(r.Applied.ContainsKey(f.Cell), $"{kind} face at {f.Cell} but the apply left it alone");
                Assert.True(Visible(f.Cell));
                Assert.Equal(KindOf(f.Cell), kind);
                faceCells[kind].Add(f.Cell);
            }
        }
        CellPos[] sides = [new(-1, 0, 0), new(1, 0, 0), new(0, -1, 0), new(0, 1, 0), new(0, 0, -1), new(0, 0, 1)];
        foreach (var p in r.Applied.Keys)
        {
            if (!Visible(p)) continue;
            var kind = KindOf(p);
            bool shows = sides.Any(d =>
            {
                var n = new CellPos(p.X + d.X, p.Y + d.Y, p.Z + d.Z);
                return !(r.Applied.ContainsKey(n) && Visible(n) && KindOf(n) == kind);
            });
            if (shows) Assert.True(faceCells.TryGetValue(kind, out var set) && set.Contains(p), $"{kind} cell {p} has no face");
        }
    }

    [Fact]
    public async Task Fill_family_previews_what_it_applies()
    {
        await Select(0, -2, 0, 9, 2, 9);
        // A weighted mix with air: which cells fill depends on the seed, and the preview must use the same one.
        var r = await PreviewThenApply("set", 77, $"pattern={Plank}:2,air:1");
        PreviewMatchesApply(r);
        Assert.True(r.Faces.ContainsKey(PreviewKind.Added));
        Assert.True(r.Faces.ContainsKey(PreviewKind.Removed));
        Assert.True(r.Faces.ContainsKey(PreviewKind.Repainted));
        await Select(0, 0, 0, 9, 4, 9);
        PreviewMatchesApply(await PreviewThenApply("walls", 1, $"{Stone}"));
        PreviewMatchesApply(await PreviewThenApply("outline", 1, $"{Brick}"));
        await Select(0, -4, 0, 9, 4, 9);
        PreviewMatchesApply(await PreviewThenApply("hollow", 1, "2"));
        PreviewMatchesApply(await PreviewThenApply("overlay", 1, $"{Stone}"));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Building_fill_writes_unpainted_blocks_and_can_clean_an_existing_wall(bool direct, bool patches)
    {
        world.DirectCells = direct;
        world.PatchCells = patches;
        world.OccupancyFromVoxel = true; // Kiln.Build: a building material is occupied even with paint 0.
        await Select(30, 1, 30, 33, 20, 89); // The reported 4 x 20 x 60 wall, away from the fixture.
        const byte refinedStone = 128;
        var fresh = await PreviewThenApply("set", 1, $"material={refinedStone}");
        PreviewMatchesApply(fresh);
        Assert.Equal(4800, fresh.Applied.Count);
        Assert.All(fresh.Applied.Values, c => Assert.Equal(Voxel.Of(refinedStone, 0), c.After));
        var box = new CellBox(30, 1, 30, 4, 20, 60);
        var readback = KernelOperation.Volume(box, world.Read(box));
        Assert.All(readback.Cells.ToArray(), c => Assert.Equal(Core.MaterialClass.Block, c.Class));

        // An old Shaper wall has the correct material but paint 255. Refilling must clear that paint,
        // rather than treating equal material ids as a no-op. Do not touch cells outside the selection.
        foreach (var p in fresh.Applied.Keys) world.Cells[p] = Voxel.Of(refinedStone, 255);
        var repaired = await PreviewThenApply("set", 1, $"material={refinedStone}");
        PreviewMatchesApply(repaired);
        Assert.Equal(4800, repaired.Applied.Count);
        Assert.All(repaired.Applied.Values, c => Assert.Equal(Voxel.Of(refinedStone, 0), c.After));
        Assert.Equal(Voxel.Of(Dirt), world.Cells[new CellPos(0, -1, 0)]);
    }

    [Fact]
    public async Task Mixed_fill_uses_full_terrain_and_unpainted_buildings()
    {
        await Select(30, 1, 30, 33, 20, 89);
        var r = await PreviewThenApply("set", 77, "pattern=128:1,143:1,5:1,air:1");
        PreviewMatchesApply(r);
        Assert.Equal(new byte[] { 5, 128, 143 }, r.Applied.Values.Select(c => c.After.Material).Distinct().Order().ToArray());
        Assert.All(r.Applied.Values, c => Assert.Equal(c.After.IsBuilding ? (byte)0 : (byte)255, c.After.Fill));
    }

    [Fact]
    public void Material_cells_keep_air_and_terrain_fill_separate_from_building_paint()
    {
        Assert.Equal(Core.Cell.Air, KernelArgs.Cell(0));
        for (int material = 1; material <= 255; material++)
        {
            var cell = KernelArgs.Cell((byte)material);
            Assert.Equal((byte)material, cell.Material);
            Assert.False(cell.IsAir);
            Assert.Equal(material < 128 ? (byte)255 : (byte)0, cell.Fill);
        }
    }

    [Fact]
    public async Task Replace_changes_only_the_from_material()
    {
        await Select(0, -4, 0, 9, 0, 9);
        var r = await PreviewThenApply("replace", 1, $"from={Stone}", $"material={Brick}");
        PreviewMatchesApply(r);
        Assert.All(r.Applied.Values, c => Assert.Equal(Stone, c.Before.Material));
        Assert.Equal(10, r.Applied.Count); // the vein: x=5, y=-2, z 0..9
        // Command form: replace <from> <to>.
        var again = await Run("replace", RequestFlags.None, 1, $"{Brick}", $"{Dirt}");
        Assert.True(again.Ok, again.Text);
    }

    [Fact]
    public async Task Terrain_tools_preview_what_they_apply()
    {
        await Select(0, -4, 0, 9, 3, 9);
        PreviewMatchesApply(await PreviewThenApply("raise", 1, "2"));
        PreviewMatchesApply(await PreviewThenApply("lower", 1, "cells=3"));
        PreviewMatchesApply(await PreviewThenApply("flatten", 1, "height=6"));
        // The area was just levelled to y=1. Check a real bump instead of expecting flat ground to erode.
        var flat = await Run("smooth", RequestFlags.Preview, 1, "strength=1");
        Assert.Equal(RefusalCode.BadArguments, flat.Code);
        Assert.Contains("would change nothing", flat.Text);
        world.Cells[new(2, 2, 2)] = Voxel.Of(Dirt);
        PreviewMatchesApply(await PreviewThenApply("smooth", 1, "strength=1"));
        PreviewMatchesApply(await PreviewThenApply("tapestry", 1, $"{Stone}"));
        var dig = await PreviewThenApply("excavate", 1, "ground");
        PreviewMatchesApply(dig);
        Assert.True(dig.Faces.ContainsKey(PreviewKind.Removed));
        // Digging ground leaves blocks: the unpainted brick (a block per Kiln.Build) stays.
        Assert.Equal(Voxel.Of(Brick, 0), world.Cells[new CellPos(3, 0, 3)]);
    }

    [Theory]
    [InlineData("smooth", "strength=1")]
    [InlineData("flatten", "y=-2")]
    [InlineData("brush", "dig")]
    public async Task Empty_cell_material_writes_are_not_previewed_or_counted_as_repaints(string op, string word)
    {
        world.DirectCells = world.PatchCells = true;
        world.CellHistory = new FakeCellHistory(world);
        for (int x = 0; x <= 4; x++)
        for (int z = 0; z <= 4; z++)
            if (!world.Cells.GetValueOrDefault(new CellPos(x, 0, z)).IsBuilding)
                world.Cells[new CellPos(x, 0, z)] = Voxel.Of(Dirt, 0);
        if (op == "smooth")
        {
            world.Cells[new CellPos(1, 0, 1)] = Voxel.Of(Dirt, 255);
            world.Cells[new CellPos(1, 1, 1)] = Voxel.Of(Stone, 0);
        }
        await Select(0, -2, 0, 4, 3, 4);
        var before = world.Cells.Where(c => c.Value.Raw != 0).ToDictionary();
        string[] words = op == "brush" ? [word, "size=3", "strength=1", "at=1,-1,1"] : [word];
        var r = await PreviewThenApply(op, 1, words);
        bool Empty(Voxel c) => !c.IsBuilding && c.Fill == 0;
        var hidden = r.Applied.Where(c => Empty(c.Value.Before) && Empty(c.Value.After)).Select(c => c.Key).ToHashSet();
        Assert.NotEmpty(hidden);
        Assert.DoesNotContain(r.Faces.Values.SelectMany(f => f), f => hidden.Contains(f.Cell));
        int repainted = r.Applied.Values.Count(c => !Empty(c.Before) && !Empty(c.After));
        Assert.Equal(repainted, r.Preview.Data!.GetInt("repainted"));
        Assert.Equal(repainted, r.Apply.Data!.GetInt("repainted"));
        Assert.Equal(r.Applied.Count - hidden.Count, r.Preview.Data.GetInt("cells"));
        Assert.Equal(r.Applied.Count - hidden.Count, r.Apply.Data.GetInt("cells"));
        if (repainted == 0)
        {
            Assert.False(r.Faces.ContainsKey(PreviewKind.Repainted));
            Assert.DoesNotContain("repainted", r.Preview.Text);
            Assert.DoesNotContain("repainted", r.Apply.Text);
        }
        Assert.True((await Run("undo", RequestFlags.None, 2)).Ok);
        Assert.Equal(before, world.Cells.Where(c => c.Value.Raw != 0).ToDictionary());
    }

    [Fact]
    public async Task Fragment_repair_previews_and_removes_only_detached_debris_without_reshaping_ground()
    {
        var debris = new CellPos(1, 2, 1);
        var joinedDebris = new CellPos(2, 2, 1);
        var connected = new CellPos(1, 0, 1);
        world.Cells[debris] = Voxel.Of(Dirt, 1);
        world.Cells[joinedDebris] = Voxel.Of(Dirt, 40);
        world.Cells[connected] = Voxel.Of(Dirt, 1); // Connected to the full ground at y=-1.
        await Select(0, -2, 0, 4, 3, 4);
        var before = new Dictionary<CellPos, Voxel>(world.Cells);
        var r = await PreviewThenApply("smooth", 1, "fragments=yes");
        PreviewMatchesApply(r);
        // Only the debris loses fill; every other change is the ground's material on an empty cell right above it.
        Assert.Equal(new[] { debris, joinedDebris }, r.Applied.Where(c => c.Value.Before.Fill != c.Value.After.Fill).Select(c => c.Key).OrderBy(p => p.X));
        Assert.Single(world.Jobs);
        Assert.True(r.Apply.JournalId > 0);
        Assert.Equal(Voxel.Air, r.Applied[debris].After);
        Assert.Equal(Voxel.Air, r.Applied[joinedDebris].After);
        foreach (var (p, c) in r.Applied)
            if (p != debris && p != joinedDebris)
            {
                Assert.Equal(Voxel.Air, c.Before);
                Assert.Equal(Voxel.Of(Dirt, 0), c.After);
                Assert.False(world.Cells.GetValueOrDefault(p + new CellPos(0, -1, 0)).IsAir);
            }
        foreach (var (p, cell) in before)
            if (p != debris && p != joinedDebris) Assert.Equal(cell, world.Cells[p]);
    }

    [Theory]
    [InlineData("smooth", "strength=1")]
    [InlineData("flatten", "y=-2")]
    public async Task Repair_right_after_smooth_or_level_finds_nothing_and_undo_restores_the_ground(string op, string word)
    {
        world.DirectCells = world.PatchCells = true;
        world.CellHistory = new FakeCellHistory(world);
        // Ground as the game leaves it: the empty cell right above it carries its material. A bump to reshape.
        world.Cells[new CellPos(1, 0, 1)] = Voxel.Of(Dirt);
        for (int x = -3; x <= 6; x++)
        for (int z = -3; z <= 6; z++)
        {
            var top = new CellPos(x, world.Cells.GetValueOrDefault(new CellPos(x, 0, z)).Fill != 0 ? 1 : 0, z);
            if (world.Cells.GetValueOrDefault(top).Raw == 0) world.Cells[top] = Voxel.Of(Dirt, 0);
        }
        await Select(0, -2, 0, 4, 3, 4);
        var before = world.Cells.Where(c => c.Value.Raw != 0).ToDictionary();
        var r = await PreviewThenApply(op, 1, word);
        PreviewMatchesApply(r);
        if (op == "flatten") Assert.Contains(r.Applied.Values, c => c.Before.Fill != 0 && c.After.Fill == 0);
        // Emptied ground keeps its material; nothing Shaper wrote is left for the repair.
        foreach (var (p, c) in r.Applied.Where(c => c.Value.Before.Fill != 0 && c.Value.After.Fill == 0))
        {
            var below = world.Cells.GetValueOrDefault(p + new CellPos(0, -1, 0));
            if (below.Fill != 0) Assert.Equal(Voxel.Of(below.Material, 0), c.After);
            else Assert.True(c.After.Material is 0 or Dirt, c.After.ToString());
        }
        var repair = await Run("smooth", RequestFlags.None, 2, "fragments=yes");
        Assert.Contains("would change nothing", repair.Text);
        Assert.Equal(0L, repair.CellsChanged);
        var undo = await Run("undo", RequestFlags.None, 3);
        Assert.True(undo.Ok, undo.Text);
        Assert.Equal(before, world.Cells.Where(c => c.Value.Raw != 0).ToDictionary());
    }

    [Fact]
    public async Task Fragment_repair_resets_old_ground_material_left_above_painted_soil_without_changing_fill()
    {
        const byte Fertile = 80;
        // Paint fertile soil over the dirt: the empty cells above keep the dirt's material, as Kiln's paint leaves them.
        for (int x = 0; x <= 4; x++)
        for (int z = 0; z <= 4; z++)
        {
            world.Cells[new CellPos(x, -1, z)] = Voxel.Of(Fertile, 140);
            world.Cells[new CellPos(x, 0, z)] = Voxel.Of(Dirt, 0);
        }
        world.Cells[new CellPos(2, 0, 2)] = Voxel.Air; // emptied by an older Smooth
        world.Cells[new CellPos(1, 2, 1)] = Voxel.Of(Fertile, 0); // a material on an empty cell touching nothing
        await Select(0, -2, 0, 4, 3, 4);
        var before = new Dictionary<CellPos, Voxel>(world.Cells);
        var r = await PreviewThenApply("smooth", 1, "fragments=yes");
        PreviewMatchesApply(r);
        Assert.All(r.Applied.Values, c => Assert.Equal(0, c.Before.Fill + c.After.Fill));
        for (int x = 0; x <= 4; x++)
        for (int z = 0; z <= 4; z++)
        {
            Assert.Equal(Voxel.Of(Fertile, 0), world.Cells[new CellPos(x, 0, z)]);
            Assert.Equal(Voxel.Of(Fertile, 140), world.Cells[new CellPos(x, -1, z)]);
        }
        Assert.Equal(Voxel.Air, world.Cells[new CellPos(1, 2, 1)]);
        foreach (var (p, cell) in before) Assert.Equal(cell.Fill, world.Cells[p].Fill);
        // Done in one go: a second repair finds nothing.
        var again = await Run("smooth", RequestFlags.None, 2, "fragments=yes");
        Assert.Contains("would change nothing", again.Text);
        Assert.Equal(0L, again.CellsChanged);
    }

    [Fact]
    public async Task Mistyped_fragment_repair_is_refused_instead_of_smoothing_the_surface()
    {
        await Select(0, -2, 0, 4, 3, 4);
        var before = new Dictionary<CellPos, Voxel>(world.Cells);
        var result = await Run("smooth", RequestFlags.None, 1, "fragments=maybe");
        Assert.Equal(RefusalCode.BadArguments, result.Code);
        Assert.Empty(world.Jobs);
        Assert.Equal(before, world.Cells);
    }

    [Fact]
    public async Task Panel_repair_is_refused_by_a_server_without_fragment_repair_instead_of_smoothing_everything()
    {
        var debris = new CellPos(1, 2, 1);
        world.Cells[debris] = Voxel.Of(Dirt, 1);
        world.Cells[new CellPos(2, 0, 2)] = Voxel.Of(Dirt, 255); // A bump full-strength smoothing would reshape.
        await Select(0, -2, 0, 4, 3, 4);
        using var panel = new KilnShaper.Panel.ShaperPanel(new PanelSessionTests.Session());
        Assert.True(panel.Choose("ground", "ground.area.smooth"));
        PanelFragmentRepairTests.SetRepair(panel, true);
        var draft = panel.DraftFor(panel.CurrentVariant!);
        ShaperArgs Args(bool fragments)
        {
            var args = new ShaperArgs();
            foreach (var (key, value) in draft.Parameters!)
                if (fragments || key != "fragments") args.Set(key, value);
            return args;
        }
        var before = new Dictionary<CellPos, Voxel>(world.Cells);
        // A 1.3.0 server (same protocol) ignores fragments=yes: what it sees is the request without it.
        var old = await pipe.Submit(new ShaperCaller(Root, "root"), new ShaperRequest(nextId++, draft.Operation, null, Args(false), RequestFlags.None, 1));
        Assert.Equal(RefusalCode.BadArguments, old.Code);
        Assert.Empty(world.Jobs);
        Assert.Equal(before, world.Cells);
        var repair = await pipe.Submit(new ShaperCaller(Root, "root"), new ShaperRequest(nextId++, draft.Operation, null, Args(true), RequestFlags.None, 1));
        Assert.True(repair.Ok, repair.Text);
        Assert.Equal(Voxel.Air, world.Cells.GetValueOrDefault(debris));
        foreach (var (p, cell) in before)
            if (p != debris) Assert.Equal(cell, world.Cells[p]);
    }

    [Fact]
    public async Task Masonry_builds_only_in_empty_cells()
    {
        await Select(0, 0, 0, 9, 3, 9);
        var r = await PreviewThenApply("masonry", 1, $"{Plank}", "BoxWalls");
        PreviewMatchesApply(r);
        Assert.All(r.Applied.Values, c => Assert.True(c.Before.Fill == 0));
        // The unpainted brick block at 3,0,3 counts as filled; the stale air at 7,0,7 doesn't matter (not on a wall).
        Assert.DoesNotContain(new CellPos(3, 0, 3), r.Applied.Keys);
        Assert.Equal(RefusalCode.BadArguments, (await Run("masonry", RequestFlags.Preview, 1, $"{Plank}", "tower")).Code);
    }

    [Fact]
    public async Task Masonry_on_an_anchor_stands_whole_on_it_and_is_checked_there()
    {
        await Select(40, 5, 40, 42, 7, 44);
        world.Cells[new CellPos(60, 8, 60)] = Voxel.Of(Stone, 255);
        var r = await Run("masonry", RequestFlags.None, 1, $"{Plank}", "solid", "anchor=60,8,60");
        Assert.True(r.Ok, r.Text);
        var built = world.Cells.Where(c => c.Value.Material == Plank && c.Key.X >= 40).Select(c => c.Key).ToArray();
        Assert.Equal(3 * 3 * 5, built.Length);
        Assert.Equal((60, 9, 60, 62, 11, 64), (built.Min(p => p.X), built.Min(p => p.Y), built.Min(p => p.Z), built.Max(p => p.X), built.Max(p => p.Y), built.Max(p => p.Z)));
        Assert.DoesNotContain(world.Cells, c => c.Value.Material == Plank && c.Key.X is >= 40 and <= 42);
        guard.Protected.Add((new CellBox(62, 10, 64, 1, 1, 1), new GuardedObject(new EntityId(99), "Flame Altar", new WorldPosition(31, 5, 32))));
        Assert.Equal(RefusalCode.Protected, (await Run("masonry", RequestFlags.None, 1, $"{Plank}", "solid", "anchor=60,8,60")).Code);
    }

    [Fact]
    public async Task Shapes_preview_what_they_apply()
    {
        await Select(0, 0, 0, 12, 12, 12);
        PreviewMatchesApply(await PreviewThenApply("sphere", 3, $"pattern={Stone}:1,{Brick}:1", "radius=4"));
        await Select(20, 0, 20, 32, 12, 32);
        PreviewMatchesApply(await PreviewThenApply("cyl", 3, $"{Brick}", "3", "5"));
        PreviewMatchesApply(await PreviewThenApply("cone", 3, $"{Brick}", "radius=4", "height=6"));
        PreviewMatchesApply(await PreviewThenApply("hollowsphere", 3, $"{Brick}", "thickness=2"));
        PreviewMatchesApply(await PreviewThenApply("arch", 3, $"{Brick}", "radius=5", "height=6", "thickness=2"));
        PreviewMatchesApply(await PreviewThenApply("line", 3, $"{Plank}", "thickness=3"));
        PreviewMatchesApply(await PreviewThenApply("pyramid", 3, $"{Stone}"));
        PreviewMatchesApply(await PreviewThenApply("ellipsoid", 3, $"{Plank}", "radius=2", "height=9"));
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2 + 1)] // an even thickness reaches as far as the odd one above it, thinner at its corners
    [InlineData(5, 5)]
    public async Task A_level_thick_line_is_as_thick_as_asked(int thickness, int across)
    {
        // UXB-1: both corners in one row.
        await Select(40, 20, 40, 60, 20, 40);
        var r = await PreviewThenApply("line", 1, $"{Plank}", $"thickness={thickness}");
        PreviewMatchesApply(r);
        var middle = r.Applied.Keys.Where(c => c.X == 50).ToArray();
        Assert.Equal((across, across), (middle.Max(c => c.Y) - middle.Min(c => c.Y) + 1, middle.Max(c => c.Z) - middle.Min(c => c.Z) + 1));
        Assert.Equal((20, 40), ((middle.Max(c => c.Y) + middle.Min(c => c.Y)) / 2, (middle.Max(c => c.Z) + middle.Min(c => c.Z)) / 2));
    }

    [Fact]
    public async Task A_thick_line_is_checked_over_everything_it_reaches()
    {
        settings.Find("builder")!.MaxSelectionCells = 100;
        async Task<OperationOutcome> Line(EntityId who, params string[] words)
        {
            var p = KilnShaper.CommandLine.ShaperCommandLine.Parse([$"{Plank}", .. words], "line", false, out _)!;
            foreach (var (op, at) in new[] { ("pos1", "40,20,40"), ("pos2", "60,20,40") })
                Assert.True((await pipe.Submit(new ShaperCaller(who, "p"), new ShaperRequest(nextId++, op, null, new ShaperArgs().Set("pos", at), RequestFlags.None))).Ok);
            return await pipe.Submit(new ShaperCaller(who, "p"), new ShaperRequest(nextId++, p.Op, null, p.Args, RequestFlags.Preview));
        }
        // The group's size limit counts the line's own area (21 cells marked, 25 x 5 x 5 changed at most).
        Assert.True((await Line(Ada)).Ok);
        Assert.Equal(RefusalCode.TooLarge, (await Line(Ada, "thickness=5")).Code);
        // An altar well outside the marked row, inside a very thick line.
        guard.Protected.Add((new CellBox(50, 38, 40, 1, 1, 1), new GuardedObject(new EntityId(99), "Flame Altar", new WorldPosition(25, 19, 20))));
        Assert.True((await Line(Root, "thickness=5")).Ok);
        Assert.Equal(RefusalCode.Protected, (await Line(Root, "thickness=41")).Code);
        // Too thick to count: refused, never a small wrong number the limits let through.
        Assert.Equal(RefusalCode.BadArguments, (await Line(Root, "thickness=1000000000")).Code);
    }

    [Fact]
    public async Task Any_other_marked_shape_still_cuts_a_thick_line()
    {
        await Select(40, 20, 40, 60, 40, 60);
        var ball = SelectionFactory.TryCreate(new SelectionWire(SelectionShape.Ellipsoid, new CellBox(40, 20, 40, 21, 21, 21), 1, []), out _)!;
        pipe.StateOf(Root).SetSelection(ball);
        var r = await PreviewThenApply("line", 1, $"{Plank}", "thickness=9");
        PreviewMatchesApply(r);
        Assert.All(r.Applied.Keys, c => Assert.True(ball.Contains(c)));
    }

    [Fact]
    public async Task Recolour_refuses_a_mix_it_can_t_paint_whatever_the_seed()
    {
        await Select(0, -2, 0, 2, -1, 2);
        // One in a thousand: which one the seed finds first must not decide whether it works.
        for (long seed = 1; seed <= 40; seed++)
        {
            var air = await Run("tapestry", RequestFlags.Preview, seed, $"pattern={Stone}:1000,air:1");
            Assert.Equal("Recolour needs a material, not air.", air.Text);
            var both = await Run("tapestry", RequestFlags.Preview, seed, $"pattern={Stone}:1000,{Brick}:1");
            Assert.Equal(RefusalCode.BadArguments, both.Code);
        }
        Assert.True((await Run("tapestry", RequestFlags.Preview, 1, $"pattern={Stone}:3,12:1")).Ok);
    }

    [Fact]
    public async Task A_sphere_of_radius_r_is_2r_plus_1_wide_around_the_selection_centre()
    {
        await Select(0, 0, 0, 20, 20, 20);
        var r = await PreviewThenApply("sphere", 1, $"{Stone}", "radius=3");
        Assert.Equal("7,7,7,7,7,7", r.Preview.Data!.GetString("box"));
    }

    [Fact]
    public async Task The_same_seed_gives_the_same_mix_and_another_seed_another()
    {
        await Select(30, 0, 30, 39, 3, 39);
        var a = await Run("set", RequestFlags.Preview, 5, $"pattern={Stone}:1,{Brick}:1");
        var pagesA = replies.Previews.Select(p => Convert.ToHexString(p.Page.Data)).ToList();
        replies.Previews.Clear();
        var b = await Run("set", RequestFlags.Preview, 5, $"pattern={Stone}:1,{Brick}:1");
        Assert.Equal(pagesA, replies.Previews.Select(p => Convert.ToHexString(p.Page.Data)).ToList());
        replies.Previews.Clear();
        await Run("set", RequestFlags.Preview, 6, $"pattern={Stone}:1,{Brick}:1");
        Assert.NotEqual(pagesA, replies.Previews.Select(p => Convert.ToHexString(p.Page.Data)).ToList());
        Assert.True(a.Ok && b.Ok);
    }

    [Fact]
    public async Task The_apply_leaves_cells_someone_changed_since_the_read()
    {
        await Select(40, 0, 40, 41, 0, 41);
        var spot = new CellPos(40, 0, 40);
        world.BeforeJob = () => world.Cells[spot] = Voxel.Of(Plank, 3);
        var r = await Run("set", RequestFlags.None, 1, $"{Stone}");
        Assert.True(r.Ok, r.Text);
        Assert.Equal(Voxel.Of(Plank, 3), world.Cells[spot]);
        Assert.Equal(Voxel.Of(Stone, 255), world.Cells[new CellPos(41, 0, 41)]);
    }

    [Fact]
    public async Task Big_previews_are_thinned_evenly_and_still_decode()
    {
        settings.PreviewFaces = 1000;
        await Select(0, 10, 0, 39, 19, 39);
        replies.Previews.Clear();
        var r = await Run("set", RequestFlags.Preview, 1, $"{Stone}");
        Assert.True(r.Ok, r.Text);
        var pages = replies.Previews.Select(p => BuildSurfacePage.Decode(p.Page.Data)).ToList();
        Assert.All(pages, p => Assert.True(p.Thinned));
        Assert.InRange(pages.Sum(p => p.Faces.Count), 1, 1000);
        Assert.Equal(r.Data!.GetInt("faces"), pages.Sum(p => p.Faces.Count));
        Assert.Empty(world.Jobs);
    }

    [Fact]
    public async Task Nothing_to_change_and_bad_words_are_refused_before_any_write()
    {
        await Select(50, 5, 50, 52, 6, 52);
        Assert.Equal(RefusalCode.BadArguments, (await Run("excavate", RequestFlags.None, 1)).Code); // only air there
        Assert.Equal(RefusalCode.BadArguments, (await Run("set", RequestFlags.None, 1, "lava-ish")).Code);
        Assert.Equal(RefusalCode.BadArguments, (await Run("set", RequestFlags.None, 1, $"{Stone}", "mask=sparkly")).Code);
        Assert.Equal(RefusalCode.BadArguments, (await Run("hollow", RequestFlags.None, 1, "0")).Code);
        Assert.Equal(RefusalCode.BadArguments, (await Run("smooth", RequestFlags.None, 1, "strength=3")).Code);
        Assert.Empty(world.Jobs);
    }

    [Fact]
    public async Task Ground_tools_refuse_a_building_material_for_new_ground()
    {
        await Select(0, -1, 0, 3, 3, 3);
        var r = await Run("raise", RequestFlags.Preview, 1, "2", $"material={Brick}");
        Assert.Equal(RefusalCode.BadArguments, r.Code);
        Assert.Contains("ground material", r.Text);
    }

    [Fact]
    public void Masks_combine_surface_state_and_materials()
    {
        var volume = KernelOperation.Volume(new CellBox(0, 0, 0, 3, 1, 1),
            [Voxel.Of(Dirt, 255), Voxel.Of(Brick, 0), default]);
        Assert.NotNull(KernelArgs.Mask("surface,solid,ground", out _));
        var blocks = KernelArgs.Mask("blocks", out _)!;
        Assert.True(blocks.Matches(volume, new(1, 0, 0), volume[new(1, 0, 0)])); // unknown unpainted brick = a block
        Assert.False(blocks.Matches(volume, new(0, 0, 0), volume[new(0, 0, 0)]));
        var air = KernelArgs.Mask("air", out _)!;
        Assert.True(air.Matches(volume, new(2, 0, 0), volume[new(2, 0, 0)]));
        var ids = KernelArgs.Mask($"{Dirt},{Brick}", out _)!;
        Assert.True(ids.Matches(volume, new(0, 0, 0), volume[new(0, 0, 0)]));
        Assert.Null(KernelArgs.Mask("lava", out var error));
        Assert.Contains("lava", error);
        // Kiln.Build said the stale-material cell is air.
        var told = KernelOperation.Volume(new CellBox(0, 0, 0, 1, 1, 1), [Voxel.Of(Brick, 0)], _ => false);
        Assert.True(told[new(0, 0, 0)].IsAir);
    }

    [Fact]
    public async Task A_player_s_edits_are_checked_like_any_other()
    {
        settings.Find("builder")!.MaxSelectionCells = 10;
        Assert.True((await pipe.Submit(new ShaperCaller(Ada, "ada"), new ShaperRequest(1, "pos1", null, new ShaperArgs().Set("pos", "0,0,0"), RequestFlags.None))).Ok);
        Assert.True((await pipe.Submit(new ShaperCaller(Ada, "ada"), new ShaperRequest(2, "pos2", null, new ShaperArgs().Set("pos", "9,0,9"), RequestFlags.None))).Ok);
        var r = await pipe.Submit(new ShaperCaller(Ada, "ada"),
            new ShaperRequest(3, "set", null, new ShaperArgs().Set("material", Stone), RequestFlags.Preview));
        Assert.Equal(RefusalCode.TooLarge, r.Code);
        Assert.Empty(world.Reads);
    }
}
