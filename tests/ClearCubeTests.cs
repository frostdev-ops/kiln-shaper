using Kiln;
using KilnShaper.Client;
using KilnShaper.CommandLine;
using KilnShaper.Operations;
using KilnShaper.Panel;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>Red-first host and panel tests for the simpler big-cube clearing tool (Nova1021, 12-07).</summary>
public sealed class ClearCubeTests
{
    private static readonly EntityId Nova = new(21);
    private const byte Stone = 128, Dirt = 3;

    private sealed class Rig
    {
        public readonly FakeWorld World = new();
        public readonly FakePermissions Perms = new();
        public readonly FakeGuard Guard = new();
        public readonly FakeLocator Locator = new();
        public readonly ShaperServerSettings Settings = new();
        public readonly ShaperServices Services;
        public readonly RequestPipeline Pipe;

        public Rig(bool survival = false)
        {
            World.ApplyEdits = true;
            World.DirectCells = true;
            World.CellHistory = new FakeCellHistory(World);
            Settings.RequireMaterials = survival;
            Locator.Positions[Nova.Value] = new WorldPosition(0, 0, 0);
            var registry = new OperationRegistry();
            Services = new ShaperServices(World, Guard, Locator, () => Settings, registry);
            registry.Discover(Services);
            ShaperStubs.RegisterMissing(registry);
            Pipe = new RequestPipeline(Services, new ShaperPolicy(Perms, () => Settings), new FakeReplies());
            Perms.Grant(Nova, ShaperNodes.Use);
        }

        public async Task<OperationOutcome> Run(string op, RequestFlags flags, params string[] words)
        {
            var p = ShaperCommandLine.Parse(words, op, false, out var err) ?? throw new InvalidOperationException(err);
            return await Pipe.Submit(new(Nova, "nova", 0, true), new(1, p.Op, null, p.Args, p.Flags | flags));
        }

        public void FillSolid(CellBox box, byte material = Dirt)
        {
            for (int z = box.Z; z < box.Z + box.SizeZ; z++)
            for (int y = box.Y; y < box.Y + box.SizeY; y++)
            for (int x = box.X; x < box.X + box.SizeX; x++)
                World.Cells[new CellPos(x, y, z)] = new Voxel((ushort)(material | 0xFF00));
        }
    }

    [Fact]
    public async Task ClearCube_clears_without_setting_pos1_or_pos2_previews_and_supports_undo()
    {
        var rig = new Rig();
        rig.FillSolid(new CellBox(-6, -2, -6, 12, 12, 12), Dirt);

        // No selection set! Preview a 4x4x4 cube anchored bottom at (0,0,0) -> x in [-2..1], y in [0..3], z in [-2..1]
        var preview = await rig.Run("clearcube", RequestFlags.Preview, "4", "at=0,0,0");
        Assert.True(preview.Ok, preview.Text);
        Assert.Equal(64, preview.Data!.GetLong("cells"));
        Assert.Equal(Dirt, rig.World.Cells[new CellPos(0, 0, 0)].Material); // untouched by preview

        var cleared = await rig.Run("clearcube", RequestFlags.None, "4", "at=0,0,0");
        Assert.True(cleared.Ok, cleared.Text);
        Assert.Equal(64, cleared.CellsChanged);
        Assert.Equal(0, rig.World.Cells.GetValueOrDefault(new CellPos(0, 0, 0)).Raw);
        Assert.Equal(0, rig.World.Cells.GetValueOrDefault(new CellPos(1, 3, 1)).Raw);
        // Floor right below y=0 stays intact (bottom anchor never digs under feet!)
        Assert.Equal(Dirt, rig.World.Cells[new CellPos(0, -1, 0)].Material);
        // Cells outside the 4x4x4 cube stay intact
        Assert.Equal(Dirt, rig.World.Cells[new CellPos(2, 0, 0)].Material);
        Assert.Equal(Dirt, rig.World.Cells[new CellPos(0, 4, 0)].Material);

        // Undo brings all 64 cells back in one step!
        var undo = await rig.Run("undo", RequestFlags.None);
        Assert.True(undo.Ok, undo.Text);
        Assert.Equal(Dirt, rig.World.Cells[new CellPos(0, 0, 0)].Material);
        Assert.Equal(Dirt, rig.World.Cells[new CellPos(1, 3, 1)].Material);
    }

    [Fact]
    public async Task ClearCube_supports_center_anchor_custom_height_and_player_feet_fallback()
    {
        var rig = new Rig();
        rig.Locator.Positions[Nova.Value] = new WorldPosition(5.0, 5.0, 5.0); // Cell (10, 10, 10) at 0.5m cells
        rig.FillSolid(new CellBox(6, 6, 6, 10, 10, 10), Stone);

        // Centered 4x4x4 at player feet (no at= arg needed!) -> x,y,z in [8..11]
        var centered = await rig.Run("clearcube", RequestFlags.None, "4", "anchor=center");
        Assert.True(centered.Ok, centered.Text);
        Assert.Equal(64, centered.CellsChanged);
        Assert.Equal(0, rig.World.Cells.GetValueOrDefault(new CellPos(8, 8, 8)).Raw);
        Assert.Equal(0, rig.World.Cells.GetValueOrDefault(new CellPos(11, 11, 11)).Raw);
        Assert.Equal(Stone, rig.World.Cells[new CellPos(7, 10, 10)].Material);
    }

    [Fact]
    public async Task ClearCube_enforces_bounded_size_and_respects_protected_objects_and_survival_mode_is_free()
    {
        var rig = new Rig(survival: true);
        rig.FillSolid(new CellBox(-3, 0, -3, 6, 6, 6), Stone);

        // Too small (< 2) or too large (> 64) refused cleanly
        var tooSmall = await rig.Run("clearcube", RequestFlags.None, "1", "at=0,0,0");
        Assert.False(tooSmall.Ok);
        Assert.Equal(RefusalCode.BadArguments, tooSmall.Code);

        var tooBig = await rig.Run("clearcube", RequestFlags.None, "65", "at=0,0,0");
        Assert.False(tooBig.Ok);
        Assert.Equal(RefusalCode.BadArguments, tooBig.Code);

        // Protected Flame Altar inside cube blocks non-admin clearing
        rig.Guard.Protected.Add((new CellBox(0, 0, 0, 1, 1, 1), new GuardedObject(new EntityId(99), "Flame Altar", new WorldPosition(0, 0.5, 0))));
        var guarded = await rig.Run("clearcube", RequestFlags.None, "4", "at=0,0,0");
        Assert.False(guarded.Ok);
        Assert.Equal(RefusalCode.Protected, guarded.Code);
        rig.Guard.Protected.Clear();

        // Survival mode with unavailable/empty material bank still clears free (clearing to air costs 0!)
        var free = await rig.Run("clearcube", RequestFlags.None, "4", "at=0,0,0");
        Assert.True(free.Ok, free.Text);
        Assert.Equal(64, free.CellsChanged);
    }

    [Fact]
    public void Panel_exposes_Clear_cube_aimed_tool_with_preview_apply_and_Shift_wheel_resize()
    {
        var fill = ShaperJobs.ById("fill")!;
        var clearCube = Assert.Single(fill.Variants, v => v.Id == "fill.clearcube");
        Assert.Equal("clearcube", clearCube.Op);
        Assert.Equal(JobKind.Aimed, clearCube.Kind);
        Assert.False(clearCube.NeedsMaterial);
        Assert.True(PanelArt.HasGlyph(clearCube.Icon));
        Assert.Equal("tapestry", fill.Variants[^1].Op);

        var session = new PanelSessionTests.Session();
        using var panel = new ShaperPanel(session);
        Assert.True(panel.Choose("fill", "fill.clearcube"));
        Assert.NotNull(panel.ArmedTool);
        Assert.Contains("16", panel.ArmedTool!.Summary);

        // Shift+wheel steps size by 2 cells (16 -> 18)
        Assert.True(panel.ArmedTool.TryWheel(1, KeyMods.Shift, vertical: false));
        Assert.Contains("18", panel.ArmedTool.Summary);

        // First click stages preview at aim cell with exact 18x18x18 cube footprint!
        panel.ArmedTool.Primary(new ShaperToolClick(new CellPos(10, 4, 10), false, KeyMods.None, false));
        var preview = Assert.Single(session.Sent);
        Assert.Equal("clearcube", preview.Op);
        Assert.True(preview.Flags.HasFlag(RequestFlags.Preview));
        Assert.Equal("18", preview.Args.Get("size"));
        Assert.Equal("10,4,10", preview.Args.Get("at"));
        Assert.NotNull(preview.Selection);
        Assert.Equal(new CellBox(1, 4, 1, 18, 18, 18), preview.Selection!.Bounds);
        Assert.True(preview.Args.Items.Count + 6 <= ShaperProtocol.MaxArgs);

        // Answer preview with surface faces -> Ready -> second click at same cell applies!
        session.Surface(preview.Id, 6);
        session.Answer(preview.Id);
        panel.Tick();
        Assert.Equal(PreviewPhase.Ready, panel.State.Phase);
        panel.ArmedTool.Primary(new ShaperToolClick(new CellPos(10, 4, 10), false, KeyMods.None, false));
        Assert.Equal(2, session.Sent.Count);
        Assert.Equal("clearcube", session.Sent[1].Op);
        Assert.False(session.Sent[1].Flags.HasFlag(RequestFlags.Preview));
        Assert.Equal("18", session.Sent[1].Args.Get("size"));
        Assert.Equal("10,4,10", session.Sent[1].Args.Get("at"));

        // Q+wheel shifts vertical offset cleanly on next aim click!
        session.Answer(session.Sent[1].Id);
        panel.Tick();
        Assert.True(panel.ArmedTool.TryWheel(2, KeyMods.None, vertical: true));
        panel.ArmedTool.Primary(new ShaperToolClick(new CellPos(10, 4, 10), false, KeyMods.None, false));
        Assert.Equal(3, session.Sent.Count);
        Assert.Equal("10,6,10", session.Sent[2].Args.Get("at"));
    }
}
