using Kiln;
using KilnShaper.CommandLine;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

public sealed class ClipboardTests
{
    private readonly ClipboardFixture f = new();

    [Fact]
    public async Task Copy_is_private_and_leaving_drops_the_clipboard()
    {
        await f.Select(0, 0, 0, 1, 0, 0);
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(5);
        Assert.True((await f.Run("copy")).Ok);
        Assert.Empty(f.World.Jobs);
        var other = await f.RunAs(new(9), "paste", "at=4,0,0");
        Assert.False(other.Ok);
        Assert.Contains("copy", other.Text, StringComparison.OrdinalIgnoreCase);
        f.Pipe.Forget(ClipboardFixture.Player);
        Assert.False((await f.Run("paste")).Ok);
    }

    [Theory]
    [InlineData("cut")]
    [InlineData("paste")]
    [InlineData("stack")]
    [InlineData("move")]
    public async Task Preview_matches_apply_and_typed_apply_uses_one_job(string op)
    {
        await f.Select(0, 0, 0, 1, 0, 0);
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(5);
        f.World.Cells[new(1, 0, 0)] = Voxel.Of(200, 0);
        Assert.True((await f.Run("copy")).Ok);
        string[] words = op switch
        {
            "paste" => ["at=8,0,0"],
            "stack" => ["3", "east"],
            "move" => ["1", "east"],
            _ => [],
        };
        var before = new Dictionary<CellPos, Voxel>(f.World.Cells);
        var preview = await f.RunFlags(op, RequestFlags.Preview, words);
        Assert.True(preview.Ok, preview.Text);
        Assert.Empty(f.World.Jobs);
        Assert.Equal(before, f.World.Cells);
        var faces = f.Replies.Previews.SelectMany(p => BuildSurfacePage.Decode(p.Page.Data).Faces).Select(p => p.Cell).ToHashSet();
        Assert.NotEmpty(faces);
        var apply = await f.Run(op, words);
        Assert.True(apply.Ok, apply.Text);
        Assert.Single(f.World.Jobs);
        Assert.Equal(42, apply.JournalId);
        Assert.Equal(faces, f.World.Written.Keys.ToHashSet());
    }

    [Fact]
    public async Task Stack_repeats_beyond_original_and_move_resolves_overlap()
    {
        await f.Select(0, 0, 0, 1, 0, 0);
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(5);
        f.World.Cells[new(1, 0, 0)] = Voxel.Of(9);
        Assert.True((await f.Run("stack", "3", "east")).Ok);
        Assert.Equal(6, f.World.Written.Count);
        for (int x = 0; x < 8; x++) Assert.Equal(Voxel.Of(x % 2 == 0 ? (byte)5 : (byte)9), f.World.Cells[new(x, 0, 0)]);
        f.World.Written.Clear();
        Assert.True((await f.Run("move", "1", "east")).Ok);
        Assert.Equal(Voxel.Air, f.World.Cells[new(0, 0, 0)]);
        Assert.Equal(Voxel.Of(5), f.World.Cells[new(1, 0, 0)]);
        Assert.Equal(Voxel.Of(9), f.World.Cells[new(2, 0, 0)]);
    }

    [Fact]
    public async Task Rotate_and_mirror_round_trip_and_Q_style_offsets_use_cells()
    {
        await f.Select(0, 0, 0, 1, 0, 0);
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(5);
        f.World.Cells[new(1, 0, 0)] = Voxel.Of(9);
        Assert.True((await f.Run("copy")).Ok);
        for (int i = 0; i < 4; i++) Assert.True((await f.Run("rotate", "90")).Ok);
        for (int i = 0; i < 2; i++) Assert.True((await f.Run("flip", "east-west")).Ok);
        Assert.True((await f.Run("paste", "at=4,0,0", "dy=3")).Ok);
        Assert.Equal(Voxel.Of(5), f.World.Cells[new(4, 3, 0)]);
        Assert.Equal(Voxel.Of(9), f.World.Cells[new(5, 3, 0)]);
    }

    [Fact]
    public async Task Merge_preserves_unpainted_blocks_and_replace_respects_air_switch()
    {
        await f.Select(0, 0, 0, 1, 0, 0);
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(5);
        Assert.True((await f.Run("copy")).Ok);
        f.World.Cells[new(4, 0, 0)] = Voxel.Of(200, 0);
        f.World.Cells[new(5, 0, 0)] = Voxel.Of(9);
        await f.Run("paste", "at=4,0,0", "merge=yes");
        Assert.Equal(Voxel.Of(200, 0), f.World.Cells[new(4, 0, 0)]);
        Assert.Equal(Voxel.Of(9), f.World.Cells[new(5, 0, 0)]);
        Assert.True((await f.Run("paste", "at=4,0,0", "air=yes")).Ok);
        Assert.Equal(Voxel.Of(5), f.World.Cells[new(4, 0, 0)]);
        Assert.Equal(Voxel.Air, f.World.Cells[new(5, 0, 0)]);
    }

    [Fact]
    public async Task Apply_keeps_cells_changed_after_the_snapshot()
    {
        await f.Select(0, 0, 0, 0, 0, 0);
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(5);
        Assert.True((await f.Run("copy")).Ok);
        f.World.BeforeJob = () => f.World.Cells[new(4, 0, 0)] = Voxel.Of(9);
        Assert.True((await f.Run("paste", "at=4,0,0")).Ok);
        Assert.Equal(Voxel.Of(9), f.World.Cells[new(4, 0, 0)]);
    }

    [Theory]
    [InlineData("rotate", "45")]
    [InlineData("flip", "sideways")]
    [InlineData("stack", "-1")]
    [InlineData("move", "Infinity")]
    public async Task Bad_words_refuse_without_a_job(string op, string word)
    {
        await f.Select(0, 0, 0, 0, 0, 0);
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(5);
        await f.Run("copy");
        var r = await f.Run(op, word);
        Assert.Equal(RefusalCode.BadArguments, r.Code);
        Assert.DoesNotContain("failed", r.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(f.World.Jobs);
    }

    [Fact]
    public async Task Oversized_source_refuses_before_reading_and_keeps_old_clipboard()
    {
        await f.Select(0, 0, 0, 0, 0, 0);
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(5);
        Assert.True((await f.Run("copy")).Ok);
        var old = f.Pipe.StateOf(ClipboardFixture.Player).Clipboard;
        f.World.Reads.Clear();
        // s8-1218 (owner: no size limit): only a source one array can't hold (here 3.4 billion cells) is refused.
        await f.Select(0, 0, 0, 4095, 4095, 199);
        var r = await f.Run("copy");
        Assert.Equal(RefusalCode.TooLarge, r.Code);
        Assert.Equal("That's too big to hold in one piece. Select less.", r.Text);
        Assert.Empty(f.World.Reads);
        Assert.Same(old, f.Pipe.StateOf(ClipboardFixture.Player).Clipboard);
    }

    // WorldEdit: copy remembers where the area was from the player; bare paste puts it back at that offset from where they stand now.
    [Fact]
    public async Task Bare_paste_keeps_the_copy_offset_from_the_player()
    {
        await f.Select(2, 0, 3, 3, 0, 3);
        f.World.Cells[new(2, 0, 3)] = Voxel.Of(5);
        f.World.Cells[new(3, 0, 3)] = Voxel.Of(9);
        Assert.True((await f.Run("copy")).Ok); // player stands in cell 0,0,0
        f.Locator.Positions[ClipboardFixture.Player.Value] = new(5, 0, 0); // cell 10,0,0
        Assert.True((await f.Run("paste")).Ok);
        Assert.Equal(Voxel.Of(5), f.World.Cells[new(12, 0, 3)]);
        Assert.Equal(Voxel.Of(9), f.World.Cells[new(13, 0, 3)]);
        Assert.True((await f.Run("paste", "dy=2")).Ok);
        Assert.Equal(Voxel.Of(5), f.World.Cells[new(12, 2, 3)]);
        // Explicit points still place the low corner.
        Assert.True((await f.Run("paste", "at=20,0,0")).Ok);
        Assert.Equal(Voxel.Of(5), f.World.Cells[new(20, 0, 0)]);
        Assert.True((await f.Run("paste", "x=15", "y=0", "z=0")).Ok);
        Assert.Equal(Voxel.Of(9), f.World.Cells[new(31, 0, 0)]);
    }

    [Fact]
    public async Task Turn_and_mirror_carry_the_copy_offset_around_the_player()
    {
        await f.Select(2, 0, 3, 3, 0, 3);
        f.World.Cells[new(2, 0, 3)] = Voxel.Of(5);
        f.World.Cells[new(3, 0, 3)] = Voxel.Of(9);
        Assert.True((await f.Run("copy")).Ok);
        Assert.True((await f.Run("rotate", "90")).Ok);
        f.Locator.Positions[ClipboardFixture.Player.Value] = new(5, 0, 0);
        Assert.True((await f.Run("paste")).Ok);
        // About the player's cell, a quarter turn maps (x, z) to (z, -x): 5 at (2,3) -> (3,-2), 9 at (3,3) -> (3,-3).
        Assert.Equal(Voxel.Of(5), f.World.Cells[new(13, 0, -2)]);
        Assert.Equal(Voxel.Of(9), f.World.Cells[new(13, 0, -3)]);
        Assert.True((await f.Run("rotate", "270")).Ok);
        Assert.True((await f.Run("flip", "east-west")).Ok);
        Assert.True((await f.Run("paste", "dy=1")).Ok);
        Assert.Equal(Voxel.Of(5), f.World.Cells[new(8, 1, 3)]);
        Assert.Equal(Voxel.Of(9), f.World.Cells[new(7, 1, 3)]);
    }

    [Fact]
    public async Task Quarter_turn_of_a_2x3x4_box_matches_the_hand_worked_cells()
    {
        await f.Select(0, 0, 0, 1, 2, 3);
        for (int z = 0; z < 4; z++) for (int y = 0; y < 3; y++) for (int x = 0; x < 2; x++)
            f.World.Cells[new(x, y, z)] = Voxel.Of((byte)(1 + x + 2 * y + 6 * z));
        Assert.True((await f.Run("copy")).Ok);
        Assert.True((await f.Run("rotate", "90")).Ok);
        f.World.Written.Clear();
        Assert.True((await f.Run("paste", "at=10,0,0")).Ok);
        // 2 x 3 x 4 turns into 4 x 3 x 2; cell (x, y, z) lands at (z, y, 1 - x).
        for (int z = 0; z < 4; z++) for (int y = 0; y < 3; y++) for (int x = 0; x < 2; x++)
            Assert.Equal(Voxel.Of((byte)(1 + x + 2 * y + 6 * z)), f.World.Cells[new(10 + z, y, 1 - x)]);
        var keys = f.World.Written.Keys.ToArray();
        Assert.Equal((10, 13), (keys.Min(k => k.X), keys.Max(k => k.X)));
        Assert.Equal((0, 1), (keys.Min(k => k.Z), keys.Max(k => k.Z)));
    }

    [Fact]
    public void Quarter_turn_moves_a_prop_with_its_cell_and_adds_a_quarter_yaw()
    {
        var cells = new KilnShaper.Core.Cell[24];
        var clip = new KilnShaper.Core.Clipboard.CellClipboard(2, 3, 4, cells,
            [new KilnShaper.Core.Clipboard.PropRecord(Guid.NewGuid(), new(0.5f, 1.5f, 3.5f), Yaw: 0)]);
        var turned = clip.Rotate(90);
        Assert.Equal((4, 3, 2), (turned.Bounds.SizeX, turned.Bounds.SizeY, turned.Bounds.SizeZ));
        var p = turned.Props[0];
        // Centre of cell (0,1,3) -> centre of cell (3,1,1).
        Assert.Equal(new System.Numerics.Vector3(3.5f, 1.5f, 1.5f), p.Position);
        Assert.Equal(Math.PI / 2, p.Yaw, 9);
    }
}

internal sealed class ClipboardFixture
{
    public static readonly EntityId Player = new(5);
    public FakeWorld World { get; } = new() { ApplyEdits = true };
    public FakeGuard Guard { get; } = new();
    public FakeLocator Locator { get; } = new();
    public FakePermissions Permissions { get; } = new();
    public FakeReplies Replies { get; } = new();
    public ShaperServerSettings Settings { get; } = new();
    public ShaperServices Services { get; }
    public RequestPipeline Pipe { get; }
    private uint id;
    public ClipboardFixture()
    {
        var registry = new OperationRegistry();
        Services = new(World, Guard, Locator, () => Settings, registry);
        registry.Discover(Services);
        ShaperStubs.RegisterMissing(registry);
        Permissions.Grant(Player, ShaperNodes.Admin).Grant(new(9), ShaperNodes.Admin);
        Locator.Positions[Player.Value] = default;
        Pipe = new(Services, new(Permissions, () => Settings), Replies);
    }
    public async Task Select(int x, int y, int z, int xx, int yy, int zz)
    {
        Assert.True((await Run("pos1", $"{x},{y},{z}")).Ok);
        Assert.True((await Run("pos2", $"{xx},{yy},{zz}")).Ok);
    }
    public Task<OperationOutcome> Run(string op, params string[] words) => RunFlags(op, RequestFlags.None, words);
    public Task<OperationOutcome> RunFlags(string op, RequestFlags flags, params string[] words) => RunAs(Player, op, flags, words);
    public Task<OperationOutcome> RunAs(EntityId player, string op, params string[] words) => RunAs(player, op, RequestFlags.None, words);
    private Task<OperationOutcome> RunAs(EntityId player, string op, RequestFlags flags, string[] words)
    {
        var p = ShaperCommandLine.Parse(words, op, false, out var error) ?? throw new InvalidOperationException(error);
        return Pipe.Submit(new(player, "builder", FromCommand: true), new(++id, p.Op, null, p.Args, flags | p.Flags, 77));
    }
}
