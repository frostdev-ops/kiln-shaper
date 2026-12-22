using Kiln;
using KilnShaper.Adapters;
using KilnShaper.CommandLine;
using KilnShaper.Core.Texts;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Panel;
using KilnShaper.Preview;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>A refusal says what to do next where the player is: a typed command reads what to type, the panel reads what to
/// click.</summary>
public sealed class TypedOrPanelTests
{
    private readonly PropsBackendFake props = new();
    private readonly ClipboardFixture f = new();
    private uint id = 1000;

    public TypedOrPanelTests() => f.Services.Registry.Register(new SetOperation(props));

    private async Task<string> Refused(bool typed, string op, params string[] words)
    {
        var p = ShaperCommandLine.Parse(words, op, false, out var error) ?? throw new InvalidOperationException(error);
        var r = await f.Pipe.Submit(new(ClipboardFixture.Player, "builder", FromCommand: typed), new(++id, p.Op, null, p.Args, p.Flags, 77));
        Assert.False(r.Ok, r.Text);
        return r.Text;
    }

    [Theory]
    [InlineData(true, "Mark an area first: click its two corners with the Shaper Wand, or type //pos1 and //pos2.")]
    [InlineData(false, "Mark an area first: left click one corner, right click the opposite corner.")]
    public async Task Without_an_area(bool typed, string says) => Assert.Equal(says, await Refused(typed, "set", "air"));

    [Theory]
    [InlineData(true, "Your last change is still running. Wait for it, or type /sh cancel.")]
    [InlineData(false, "Your last change is still running. Wait for it, or press Esc to stop it.")]
    public async Task While_another_change_runs(bool typed, string says)
    {
        await f.Select(0, 0, 0, 1, 1, 1);
        var gate = new TaskCompletionSource<OperationOutcome>();
        f.Services.Registry.Register(new TestOp("smooth", OperationTraits.Edits | OperationTraits.NeedsSelection, ShaperTabs.Shape) { Body = _ => gate.Task });
        var running = f.Run("smooth");
        Assert.False(running.IsCompleted);
        Assert.Equal(says, await Refused(typed, "set", "air"));
        gate.SetResult(OperationOutcome.Done("done"));
        await running;
    }

    [Theory]
    [InlineData(true, "First say which material to change: from=<material>.")]
    [InlineData(false, "First pick the material to change, in Change on the card.")]
    public async Task A_replace_brush_without_the_material_to_change(bool typed, string says) =>
        Assert.Equal(says, await Refused(typed, "brush", "replace", "at=0,0,0"));

    [Theory]
    [InlineData(true, "That's 2 objects. You can change up to 1 at once. Mark a smaller area. Add props=no to do it without objects.")]
    [InlineData(false, "That's 2 objects. You can change up to 1 at once. Mark a smaller area.")]
    public async Task Over_the_object_limit(bool typed, string says)
    {
        await TwoChairs();
        f.Settings.Admin.MaxPropsPerEdit = 1;
        Assert.Equal(says, await Refused(typed, "set", "air"));
    }

    [Theory]
    [InlineData(true, " /sh help curve tells you the rest.")]
    [InlineData(false, "Right click moves the nearest point.")]
    public async Task Picking_a_curve(bool typed, string ends)
    {
        CoreSelection.Register();
        var p = ShaperCommandLine.Parse(["curve"], "sel", false, out _)!;
        var r = await f.Pipe.Submit(new(ClipboardFixture.Player, "builder", FromCommand: typed), new(++id, p.Op, null, p.Args, p.Flags, 77));
        Assert.True(r.Ok, r.Text);
        Assert.EndsWith(ends, r.Text);
    }

    /// <summary>The refusal for objects told an admin nothing, while the one for ground and blocks named the switch.</summary>
    [Theory]
    [InlineData(true, "This area doesn't allow changing objects. To change them anyway, add -p to the command.")]
    [InlineData(false, "This area doesn't allow changing objects. To change them anyway, tick \"Include protected objects and zones\" in \"More options\" (it turns off after each change).")]
    public async Task An_admin_in_a_protected_area_reads_about_the_switch(bool typed, string says)
    {
        await TwoChairs();
        props.DenyChanges = true;
        Assert.StartsWith(says, await Refused(typed, "set", "air"));
        Assert.Empty(props.Removed);
    }

    [Fact]
    public void The_refusal_names_the_switch_as_the_card_does()
    {
        string says = ShaperLocale.Get("props.refusals.area_protected_admin");
        Assert.Contains($"\"{ShaperLocale.Get("panel.options.include_protected")}\"", says);
        Assert.Contains($"\"{ShaperLocale.Get("panel.options.more")}\"", says);
        string ko = ShaperLocale.In("ko-kr", "props.refusals.area_protected_admin");
        Assert.Contains(ShaperLocale.In("ko-kr", "panel.options.include_protected"), ko);
        Assert.Contains(ShaperLocale.In("ko-kr", "panel.options.more"), ko);
    }

    [Fact]
    public void Anyone_else_reads_of_no_switch_and_the_props_tool_names_none_it_lacks()
    {
        var said = PropActionResult.Refused(TextRef.Of("props.refusals.area_protected"));
        var player = new PropsFixture().Context("prop-delete", new());
        Assert.Equal("This area doesn't allow changing objects. Try a spot outside it.", said.TextFor(player));
        var admin = new OperationContext(player.Caller, player.Request, player.State, player.World, player.Grant with { Admin = true }, null, null, null, default)
            { Edit = player.Edit };
        Assert.Contains("tick", said.TextFor(admin));
        string tool = said.TextFor(admin, hasSwitch: false);
        Assert.DoesNotContain("tick", tool);
        Assert.Contains("zone's rules", tool);
        Assert.Equal("The world isn't ready.", PropActionResult.Refused("The world isn't ready.").TextFor(admin)); // another reason stays as it is
    }

    /// <summary>The slider shows how many cells a brush is across; the brush itself still keeps the cells from its middle.</summary>
    [Fact]
    public void The_side_panels_brush_size_is_the_cards()
    {
        for (int radius = 0; radius <= 64; radius++)
            Assert.Equal(radius, ShaperPanel.FromMiddle(BrushFootprint.Across(radius)));
    }

    private async Task TwoChairs()
    {
        await f.Select(0, 0, 0, 3, 3, 3);
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(5);
        props.Live[new(31)] = PropsFixture.Chair(new(31), new(.25, .25, .25));
        props.Live[new(32)] = PropsFixture.Chair(new(32), new(.75, .25, .25));
    }
}
