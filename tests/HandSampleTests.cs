using System.Numerics;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Ops;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Tools;
using Xunit;
using Rig = KilnShaper.Tests.ModeToolPickingTests.Rig;

namespace KilnShaper.Tests;

/// <summary>ux-hand: a middle click takes the material you look at for the tool in hand. Only a tool without a material becomes Paint.</summary>
public sealed class HandSampleTests
{
    private static void Run(Action<Rig> test) => ModeToolPickingTests.Run(r =>
    {
        r.Client.SetTarget(new(new(4, 0, 0), false, new AimRay(new(.25, .25, .25), Vector3.UnitX, Solid: new(4, 0, 0), Outside: new(3, 0, 0)), ShaperTargetKind.Terrain));
        test(r);
    });

    private static void Sample(Rig r, byte material, string name)
    {
        r.Input.Press(ShaperInput.Middle);
        r.Input.Release(ShaperInput.Middle);
        var asked = r.Transport.Sent[^1];
        Assert.Equal(BrushSampleKeys.OperationId, asked.Op);
        r.Client.OnResult(new(asked.Id, asked.Op, true, 0, 0, "Sampled", new ShaperArgs().Set(BrushSampleKeys.Material, material)
            .Set(BrushSampleKeys.Name, name).Set(BrushSampleKeys.Category, "Ground").Set(BrushSampleKeys.Cell, new CellPos(4, 0, 0))));
    }

    private static HandTool Hand(Rig r) { r.Tick(); return r.Client.Hand!.Tool; }
    private static string Banner(Rig r) => r.Client.TerrainSample.Slot.At(Environment.TickCount64)!.Value.Notice.BannerText;

    [Theory]
    [InlineData("ground", "ground.add", "Raise")]
    [InlineData("shapes", "shapes.sphere", "Ball")]
    [InlineData("fill", "fill.walls", "Walls")]
    public void The_tool_in_hand_takes_the_material_and_stays(string job, string tool, string name) => Run(r =>
    {
        Assert.True(r.Panel.Choose(job, tool));
        var before = r.Panel.ArmedTool;
        Assert.Equal((byte)(tool == "ground.add" ? 0 : 9), Hand(r).Material.Id); // Raise starts with the ground's own
        Sample(r, 15, "Clay");
        Assert.Equal(tool, r.Panel.CurrentVariant?.Id);
        Assert.Same(before, r.Panel.ArmedTool);
        Assert.Equal((byte)15, Hand(r).Material.Id);
        Assert.Equal($"Sampled Clay for {name}.", r.Said[^1]);
        Assert.Equal($"{name} · Clay", Banner(r));
        Assert.False(r.Panel.CanGoBackFromSample); // it was no switch: Esc does what it always does
    });

    [Fact]
    public void A_shape_keeps_its_size_and_its_place_and_its_preview_is_shown_again_with_the_material() => Run(r =>
    {
        Assert.True(r.Panel.Choose("shapes", "shapes.sphere"));
        r.Input.Options.OnWheel!(new(2, false, KeyMods.Shift));
        r.Click();
        var first = r.Transport.Sent[^1];
        r.Ready(first);
        r.Now += 1_000;
        Sample(r, 15, "Clay");
        var again = r.Transport.Sent[^1];
        Assert.Equal(("sphere", "15"), (again.Op, again.Args.Get("material")));
        Assert.True(again.Flags.HasFlag(RequestFlags.Preview));
        Assert.Equal((first.Args.Get("at"), first.Args.Get("radius")), (again.Args.Get("at"), again.Args.Get("radius")));
        Assert.NotEqual("4", again.Args.Get("radius"));
        r.Ready(again);
        r.Click();
        Assert.Equal((again.Seed, false), (r.Transport.Sent[^1].Seed, r.Transport.Sent[^1].Flags.HasFlag(RequestFlags.Preview)));
    });

    [Theory]
    [InlineData("ground", "ground.replace")]
    [InlineData("fill", "fill.replace")]
    public void Replace_takes_what_it_changes_first_and_then_what_it_becomes(string job, string tool) => Run(r =>
    {
        Assert.True(r.Panel.Choose(job, tool));
        (string? From, string? Into) Slots() => (r.Panel.DraftFor(r.Panel.CurrentVariant!).Parameters!.GetValueOrDefault("from"),
            r.Panel.DraftFor(r.Panel.CurrentVariant!).Parameters!.GetValueOrDefault("material"));
        r.Tick();
        Sample(r, 12, "Limestone");
        Assert.Equal(("12", "9"), Slots());
        Assert.Equal("Change: Limestone. Middle button again for Into.", r.Said[^1]);
        Assert.Equal("Change · Limestone", Banner(r));
        Sample(r, 15, "Clay");
        Assert.Equal(("12", "15"), Slots());
        Assert.Equal("Changes Limestone into Clay.", r.Said[^1]);
        Assert.Equal("Into · Clay", Banner(r));
        Assert.Equal(tool, r.Panel.CurrentVariant?.Id);
        if (r.Panel.ArmedTool is BrushDabTool brush) Assert.Equal(("12", "15"), (brush.Settings["from"], brush.Settings["material"]));
        // A third begins a new pair, and so does the first after the tool was picked again.
        Sample(r, 20, "Slate");
        Assert.Equal(("20", "15"), Slots());
        r.Now += 100;
        Assert.True(r.Panel.Choose(job, tool));
        Sample(r, 21, "Sand");
        Assert.Equal(("21", "15"), Slots());
    });

    [Fact]
    public void The_Shaper_Brush_in_the_hand_takes_it_the_same_way()
    {
        var session = new PanelSessionTests.Session();
        BrushController Holding(BrushPreset preset) => new(() => true, () => true, session, () => null, preset,
            _ => { }, _ => { }, _ => { }, new BrushControllerTests.FakeInputs(), new ShaperHintBoard(), a => a(), () => 1_000);
        TerrainSampleMatch Of(byte id, string name) => new(id, name, "Ground", new(88), default);

        using var raise = Holding(new("add", 6, .5, "smooth", Pattern: "9"));
        Assert.Equal("Sampled Clay for Raise.", raise.ApplySampledMaterial(Of(15, "Clay")).Notice!.FeedbackText);
        Assert.Equal(new BrushPreset("add", 6, .5, "smooth", Pattern: "15"), raise.Preset);

        using var replace = Holding(new("replace", 6, 1, "none", Pattern: "9"));
        Assert.StartsWith("Change: Limestone.", replace.ApplySampledMaterial(Of(12, "Limestone")).Notice!.FeedbackText);
        Assert.Equal(new BrushPreset("replace", 6, 1, "none", Pattern: "9", From: "12"), replace.Preset);
        Assert.Equal("Changes Limestone into Clay.", replace.ApplySampledMaterial(Of(15, "Clay")).Notice!.FeedbackText);
        Assert.Equal(new BrushPreset("replace", 6, 1, "none", Pattern: "15", From: "12"), replace.Preset);

        // Dig has no material: Paint, as before.
        using var dig = Holding(new("dig", 6, 1, "none"));
        dig.ApplySampledMaterial(Of(15, "Clay"));
        Assert.Equal(("paint", "15"), (dig.Preset.Kind, dig.Preset.Pattern));
    }

    [Fact]
    public void A_mix_holds_back_Into_but_not_what_is_changed() => Run(r =>
    {
        Assert.True(r.Panel.Choose("fill", "fill.replace"));
        typeof(ShaperPanel).GetMethod("PickMaterial", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(r.Panel, [(byte)12, true]);
        Assert.True(r.Panel.HasActiveMix);
        r.Tick();
        Sample(r, 20, "Slate");
        Assert.Equal("20", r.Panel.DraftFor(r.Panel.CurrentVariant!).Parameters!.GetValueOrDefault("from"));
        Sample(r, 15, "Clay");
        Assert.True(r.Panel.HasActiveMix);
        Assert.Contains("mix kept", r.Said[^1]);
    });

    [Fact]
    public void The_aim_dot_is_not_drawn_over_the_open_ring() => Run(r =>
    {
        Assert.True(r.Client.AimDotShown);
        r.Panel.TabDown();
        r.Panel.Tick();
        Assert.True(r.Panel.PickerOpen);
        Assert.False(r.Client.AimDotShown);
    });
}
