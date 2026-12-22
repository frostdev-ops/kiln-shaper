using Kiln;
using KilnShaper.Core.Clipboard;
using KilnShaper.Core.Schematics;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Share;
using KilnShaper.Site;
using KilnShaper.Tests.Fakes;
using Xunit;
using CoreCell = KilnShaper.Core.Cell;

namespace KilnShaper.Tests;

/// <summary>A saved Blueprint keeps the shape it was copied with (DATA-16), one without its terrain leaves the ground alone,
/// and saving does its work off the server's tick (PERF-3).</summary>
public sealed class BlueprintShapeTests
{
    private const byte Dirt = 1, Wood = 140;

    private static void Fill(FakeWorld w, int x0, int y0, int z0, int size, byte material)
    {
        for (int z = z0; z < z0 + size; z++)
        for (int y = y0; y < y0 + size; y++)
        for (int x = x0; x < x0 + size; x++) w.Cells[new CellPos(x, y, z)] = Voxel.Of(material, 255);
    }

    /// <summary>A 9-cell ball of air with one block in its middle, selected; the ground at 40,0,40 is solid.</summary>
    private static async Task<ClipboardFixture> Ball()
    {
        var f = new ClipboardFixture();
        KilnShaper.Adapters.CoreSelection.Register();
        f.World.Cells[new CellPos(4, 4, 4)] = Voxel.Of(Wood, 255);
        Fill(f.World, 40, 0, 40, 9, Dirt);
        await f.Select(0, 0, 0, 8, 8, 8);
        var ball = await f.Run("sel", "sphere");
        Assert.True(ball.Ok, ball.Text);
        return f;
    }

    private static void AssertBallCleared(FakeWorld w)
    {
        Assert.Equal(Voxel.Of(Dirt, 255), w.Cells[new CellPos(40, 0, 40)]); // a corner of the box, outside the ball
        Assert.Equal(Voxel.Of(Dirt, 255), w.Cells[new CellPos(48, 8, 48)]);
        Assert.Equal(Voxel.Of(Wood, 255), w.Cells[new CellPos(44, 4, 44)]);
        Assert.True(w.Cells[new CellPos(44, 6, 44)].IsAir);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_saved_ball_pasted_with_its_air_clears_a_ball_not_its_box(bool fromClipboard)
    {
        var f = await Ball();
        if (fromClipboard) Assert.True((await f.Run("copy")).Ok);
        var saved = fromClipboard ? await f.Run("schem", "save", "ball", "clipboard=yes") : await f.Run("schem", "save", "ball");
        Assert.True(saved.Ok, saved.Text);
        f.Pipe.StateOf(ClipboardFixture.Player).Clipboard = null;
        DecodeCache.Clear();
        Assert.True((await f.Run("schem", "load", "ball")).Ok);
        var pasted = await f.Run("paste", "air=yes", "at=40,0,40");
        Assert.True(pasted.Ok, pasted.Text);
        AssertBallCleared(f.World);
    }

    [Fact]
    public async Task A_ball_filtered_for_sharing_keeps_its_shape_and_a_whole_box_saves_none()
    {
        var f = await Ball();
        Assert.True((await f.Run("schem", "save", "ball")).Ok);
        Assert.True(f.Services.Schematics.TryGet(ClipboardFixture.Player, "ball", out var bytes));
        Assert.NotNull(ShareFiles.Validate(bytes).Shaper!.Included);
        Assert.NotNull(ShareFiles.Validate(ShareExports.FilterSchematic(bytes, includeTerrain: true, includeProps: false)).Shaper!.Included);
        await f.Select(0, 0, 0, 8, 8, 8);
        Assert.True((await f.Run("sel", "box")).Ok);
        Assert.True((await f.Run("schem", "save", "box")).Ok);
        Assert.True(f.Services.Schematics.TryGet(ClipboardFixture.Player, "box", out bytes));
        Assert.Null(ShareFiles.Validate(bytes).Shaper!.Included);
    }

    [Fact]
    public async Task A_damaged_shape_is_refused_before_anything_is_loaded()
    {
        var f = await Ball();
        Assert.True((await f.Run("schem", "save", "ball")).Ok);
        Assert.True(f.Services.Schematics.TryGet(ClipboardFixture.Player, "ball", out var bytes));
        var header = ShareFiles.Validate(bytes);
        foreach (string bad in (string[])["not base64!", SchematicShape.Encode(new bool[5], out _)!, Convert.ToBase64String(new byte[40])])
        {
            using var input = new MemoryStream(bytes);
            using var output = new MemoryStream();
            SchematicHeaders.Write(input, output, header.Shaper! with { Included = bad });
            Assert.True(f.Services.Schematics.Accept(ClipboardFixture.Player, "bad", output.ToArray()));
            DecodeCache.Clear();
            var loaded = await f.Run("schem", "load", "bad");
            Assert.False(loaded.Ok);
            Assert.Null(f.Pipe.StateOf(ClipboardFixture.Player).Clipboard);
        }
    }

    [Fact]
    public async Task A_building_without_its_terrain_leaves_the_ground_alone_when_pasted_with_air()
    {
        var f = new ClipboardFixture();
        // A 5-cell cube of ground with a cellar: blocks at two corners of it, one empty cell inside.
        Fill(f.World, 0, 0, 0, 5, Dirt);
        f.World.Cells[new CellPos(0, 0, 0)] = Voxel.Of(Wood, 255);
        f.World.Cells[new CellPos(4, 4, 4)] = Voxel.Of(Wood, 255);
        f.World.Cells[new CellPos(2, 2, 2)] = Voxel.Air;
        Fill(f.World, 40, 0, 40, 5, Dirt);
        await f.Select(0, 0, 0, 4, 4, 4);
        Assert.True((await f.Run("schem", "save", "cellar", "terrain=no")).Ok);
        DecodeCache.Clear();
        Assert.True((await f.Run("schem", "load", "cellar")).Ok);
        var pasted = await f.Run("paste", "air=yes", "at=40,0,40");
        Assert.True(pasted.Ok, pasted.Text);
        Assert.Equal(Voxel.Of(Wood, 255), f.World.Cells[new CellPos(44, 4, 44)]);
        Assert.True(f.World.Cells[new CellPos(42, 2, 42)].IsAir);
        Assert.Equal(Voxel.Of(Dirt, 255), f.World.Cells[new CellPos(41, 1, 41)]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Saving_builds_the_file_off_the_tick(bool fromClipboard)
    {
        using var tick = new TickThread();
        var f = await Ball();
        Assert.True((await f.Run("copy")).Ok);
        var tasks = new PoolTasks();
        f.Services.Tasks = tasks;
        string[] words = fromClipboard ? ["save", "ball", "clipboard=yes", "site=yes"] : ["save", "ball"];
        var saved = await tick.Run(() => f.Run("schem", words));
        Assert.True(saved.Ok, saved.Text);
        var run = Assert.Single(tasks.Runs, r => r.Name == "shaper.schem.save");
        Assert.NotEqual(tick.ThreadId, run.Thread);
        Assert.True(f.Services.Schematics.TryGet(ClipboardFixture.Player, "ball", out var bytes));
        Assert.Equal(fromClipboard, SchematicSitePackage.IsPackage(bytes));
    }

    [Fact]
    public async Task Site_settings_too_large_for_a_file_are_left_out_with_a_word_about_it()
    {
        var f = new ClipboardFixture();
        const int size = 128;
        var cells = new CoreCell[size * size * size];
        cells[0] = CoreCell.Of(Wood, 255);
        // Marks without any pattern don't pack: over the 196 KiB a package's mask may take.
        var clear = new bool[cells.Length];
        var random = new Random(1);
        for (int i = 1; i < clear.Length; i++) clear[i] = random.Next(2) == 0;
        var clip = new CellClipboard(size, size, size, cells);
        clip = clip.WithSite(ClipboardSite.Create(clip, clear, new bool[cells.Length], 0, 0, false));
        var store = new ClipboardStore();
        f.Pipe.StateOf(ClipboardFixture.Player).Clipboard = store;
        Assert.True(store.TrySet(clip, null));
        var saved = await f.Run("schem", "save", "large", "clipboard=yes");
        Assert.True(saved.Ok, saved.Text);
        Assert.Contains("too large to keep its settings for Fit it to the ground", saved.Text);
        Assert.True(f.Services.Schematics.TryGet(ClipboardFixture.Player, "large", out var bytes));
        Assert.False(SchematicSitePackage.IsPackage(bytes));
        Assert.Equal(cells.Length, ShareFiles.Validate(bytes).CellCount);
    }

    [Fact]
    public async Task Loading_works_without_knowing_where_the_player_stands()
    {
        var f = await Ball();
        Assert.True((await f.Run("schem", "save", "ball")).Ok);
        f.Pipe.StateOf(ClipboardFixture.Player).Clipboard = null;
        f.Locator.Positions.Clear();
        var loaded = await f.Run("schem", "load", "ball");
        Assert.True(loaded.Ok, loaded.Text);
        Assert.StartsWith("Loaded", loaded.Text);
        Assert.NotNull(((ClipboardStore)f.Pipe.StateOf(ClipboardFixture.Player).Clipboard!).Value);
    }
}
