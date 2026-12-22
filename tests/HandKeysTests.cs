using System.Numerics;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using Xunit;
using Rig = KilnShaper.Tests.ModeToolPickingTests.Rig;

namespace KilnShaper.Tests;

/// <summary>ux-hand: Esc one layer at a time (running change, preview, tool, area), and R, M and the wheel act on what is in the hand.</summary>
public sealed class HandKeysTests
{
    private static void Run(Action<Rig> test) => ModeToolPickingTests.Run(test);

    private static readonly SelectionWire Box = new(SelectionShape.Cuboid, new(0, 0, 0, 6, 1, 6), 36, []);

    private static void Mark(Rig r, uint revision = 5)
    {
        r.Client.OnSelection(new(revision, Box, new(0, 0, 0), new(5, 0, 5), 36));
        r.Panel.Tick(); // the panel hears of it on its tick, and drops the preview of the old area
    }

    private static void AimAt(Rig r, CellPos cell, bool air = false)
    {
        var eye = new WorldPosition(0, 0, 0);
        var at = r.Client.Grid.CenterOf(cell);
        r.Client.SetTarget(new(cell, air, new(eye, Vector3.Normalize(new((float)at.X, (float)at.Y, (float)at.Z))), air ? ShaperTargetKind.Air : ShaperTargetKind.Terrain));
        r.Tick();
    }

    private static void Press(Rig r, uint key)
    {
        r.Tick();
        r.Input.Press(key);
        r.Input.Release(key);
    }

    private static void Wheel(Rig r, int steps, KeyMods mods = KeyMods.None)
    {
        r.Tick();
        r.Input.Options.OnWheel!(new ToolInputWheel(steps, false, mods));
    }

    [Theory]
    [InlineData("fill", "fill.set", "set", "Stopping. What was already made stays.")]
    [InlineData("copy", "copy.cut", "cut", "Stopping. Everything goes back as it was.")]
    [InlineData("copy", "copy.move", "move", "Stopping. Everything goes back as it was.")]
    public void Esc_stops_the_running_change_first_and_says_what_becomes_of_it(string card, string tile, string op, string said) => Run(r =>
    {
        r.Panel.SetGrid(.5, default);
        Mark(r);
        Assert.True(r.Panel.Choose(card, tile));
        Assert.True(r.Panel.Stage(new(op)));
        r.Ready(r.Transport.Sent[^1]);
        Assert.True(r.Panel.Apply());
        uint running = r.Transport.Sent[^1].Id;
        if (r.Panel.IsOpen) r.Panel.Toggle();
        r.Said.Clear();
        Press(r, ShaperInput.Escape);
        Assert.Equal([running], r.Transport.Canceled);
        Assert.Equal([said], r.Said);
        // It is stopping: the next Esc is for what comes next.
        Press(r, ShaperInput.Escape);
        Assert.Equal([running], r.Transport.Canceled);
        Assert.NotEqual(said, r.Said[^1]);
    });

    [Fact]
    public void Then_Esc_drops_the_preview_then_puts_the_tool_away_then_unmarks_the_area() => Run(r =>
    {
        Mark(r);
        Assert.True(r.Panel.Choose("shapes", "shapes.sphere"));
        AimAt(r, new(20, 6, 20));
        r.Click();
        r.Transport.Sent.Clear();
        r.Said.Clear();
        Press(r, ShaperInput.Escape);
        Assert.False(r.Panel.HasPreview);
        Assert.NotNull(r.Panel.ArmedTool);
        Press(r, ShaperInput.Escape);
        Assert.Null(r.Panel.ArmedTool);
        Assert.Empty(r.Transport.Sent);
        Press(r, ShaperInput.Escape);
        Assert.Equal("sel", Assert.Single(r.Transport.Sent).Op);
        Assert.Equal(["Preview dropped", "Tool put away", "Selection cleared"], r.Said);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Dropping_the_preview_keeps_its_size_its_turn_its_lift_and_its_material(bool esc) => Run(r =>
    {
        Assert.True(r.Panel.Choose("shapes", "shapes.arch"));
        AimAt(r, new(20, 6, 20));
        var tool = r.Panel.ArmedTool!;
        for (int notch = 0; notch < 3; notch++) Wheel(r, 1, KeyMods.Shift);
        Assert.True(tool.TryWheel(2, KeyMods.None, vertical: true));
        Press(r, ShaperInput.R);
        HandSampleTests.Sample(r, 15, "Clay");
        r.Click();
        r.Tick();
        var was = r.Client.Hand!;
        Assert.Equal(HandPhase.Building, was.Phase);
        string? facing = r.Transport.Sent[^1].Args.Get("facing");
        if (esc) Press(r, ShaperInput.Escape);
        else
        {
            r.Input.Press(ShaperInput.Right);
            r.Input.Release(ShaperInput.Right);
        }
        r.Tick();
        var now = r.Client.Hand!;
        Assert.Equal(HandPhase.Following, now.Phase);
        Assert.Same(tool, now.Armed);
        Assert.Equal(was.Tool, now.Tool);
        Assert.Equal((7, 2), (now.Tool.Size!.Value, now.Tool.Lift));
        // The next click sets the same thing down.
        AimAt(r, new(30, 6, 20));
        r.Click();
        Assert.Equal((facing, "15"), (r.Transport.Sent[^1].Args.Get("facing"), r.Transport.Sent[^1].Args.Get("material")));
        Assert.Equal((15, 8), (Math.Max(r.Transport.Sent[^1].Selection!.Bounds.SizeX, r.Transport.Sent[^1].Selection!.Bounds.SizeZ), r.Transport.Sent[^1].Selection!.Bounds.Y));
    });

    [Theory]
    [InlineData("shapes", "shapes.sphere", ShaperInput.R, " can't be turned.")]
    [InlineData("shapes", "shapes.sphere", ShaperInput.M, " can't be mirrored.")]
    [InlineData("shapes", "shapes.wedge", ShaperInput.M, " can't be mirrored.")]
    [InlineData("fill", "fill.clearcube", ShaperInput.R, " can't be turned.")]
    [InlineData("ground", "ground.add", ShaperInput.R, " can't be turned.")]
    public void What_cannot_be_turned_says_so_and_the_copy_stays_as_it_is(string card, string tile, uint key, string said) => Run(r =>
    {
        Assert.True(r.Panel.Choose(card, tile));
        r.Transport.Sent.Clear();
        r.Said.Clear();
        r.Warned = [];
        Press(r, key);
        Assert.Empty(r.Transport.Sent);
        Assert.Equal(r.Panel.ArmedTool!.Name + said, Assert.Single(r.Warned)); // why the key did nothing: red
        Assert.Empty(r.Said);
    });

    [Theory]
    [InlineData(ShaperInput.R, "rotate")]
    [InlineData(ShaperInput.M, "flip")]
    public void The_copy_turns_with_nothing_in_the_hand_with_an_area_tool_and_with_Paste(uint key, string op) => Run(r =>
    {
        Press(r, key);
        Assert.Equal(op, Assert.Single(r.Transport.Sent).Op);
        Mark(r);
        Assert.True(r.Panel.Choose("fill", "fill.walls"));
        r.Transport.Sent.Clear();
        Press(r, key);
        Assert.Equal(op, r.Transport.Sent[^1].Op);
        Assert.True(r.Panel.Choose("copy", "copy.paste"));
        r.Transport.Sent.Clear();
        Press(r, key);
        Assert.Equal(op, Assert.Single(r.Transport.Sent).Op);
    });

    [Theory]
    [InlineData("shapes", "shapes.sphere")]
    [InlineData("copy", "copy.paste")]
    [InlineData("ground", "ground.add")]
    public void With_a_tool_in_the_hand_the_wheel_never_touches_the_marked_area(string card, string tile) => Run(r =>
    {
        Mark(r);
        Assert.True(r.Panel.Choose(card, tile));
        AimAt(r, new(20, 6, 20));
        r.Transport.Sent.Clear();
        Wheel(r, 1);
        Wheel(r, 1, KeyMods.Shift);
        AimAt(r, new(20, 6, 20), air: true);
        Wheel(r, 1);
        Assert.DoesNotContain(r.Transport.Sent, s => s.Op is "expand" or "shift");
    });

    [Fact]
    public void In_the_air_the_wheel_moves_the_preview_aimed_at_nearer_and_farther() => Run(r =>
    {
        Assert.True(r.Panel.Choose("shapes", "shapes.sphere"));
        AimAt(r, new(20, 0, 0), air: true);
        r.Click();
        r.Ready(r.Transport.Sent[^1]);
        double was = r.Client.Hand!.AirMetres!.Value;
        r.Now += 1000;
        Wheel(r, 1);
        var moved = r.Transport.Sent[^1];
        r.Tick();
        double by = r.Client.Hand!.AirMetres!.Value - was;
        Assert.Equal(1, by);
        Assert.Equal((2, "22,0,0"), (r.Transport.Sent.Count, moved.Args.Get("at"))); // a metre is two cells
        // Aimed elsewhere it stays where it is; only the distance for the next click changes.
        AimAt(r, new(0, 0, 60), air: true);
        r.Now += 1000;
        Wheel(r, 1);
        Assert.Equal(2, r.Transport.Sent.Count);
    });
}
