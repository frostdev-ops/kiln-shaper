using System.Numerics;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Ops;
using KilnShaper.Panel;
using KilnShaper.Props;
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

    internal static void Sample(Rig r, byte material, string name)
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
        Assert.Equal($"{name} now uses Clay.", r.Said[^1]);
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
        r.See();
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
        Assert.Equal("Change: Limestone. Middle button again sets Into.", r.Said[^1]);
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

    /// <summary>A feature with its tool in hand, put away as the mod's own are.</summary>
    private sealed class PropFeature(PropsClientModel model, IShaperTool tool) : IShaperClientFeature
    {
        public IShaperTool? ArmedTool => model.Tool.Template is not null || model.Held is not null ? tool : null;
        public void Disarm()
        {
            if (model.PutBack()) return;
            model.Tool = model.Tool with { Template = null, FreeHammer = false, Refund = false, Material = 0, Scale = 1 };
        }
        public void Deselect() { model.PutBack(restore: false); Disarm(); }
        public void Dispose() { }
    }

    [Theory, InlineData(false), InlineData(true)]
    public void From_a_prop_it_goes_to_Paint_and_Esc_takes_the_prop_up_again_as_it_was(bool held) => Run(r =>
    {
        var model = new PropsClientModel(r.Client, action => action());
        var tool = new PropsPlacementTool(model, r.Client, r.Panel.Stage) { Host = () => r.Panel, Clock = () => r.Now };
        var feature = new PropFeature(model, tool);
        r.Features.Add(feature);
        model.ToolChosen += () => r.Client.PutOtherToolsAway(feature);
        if (held)
        {
            model.SendWalls(new(4.8, 2.2, 3), 5);
            r.Client.OnResult(new(r.Transport.Sent[^1].Id, "props-walls", true, 0, 0, "", new ShaperArgs().Set(PropLook.Key,
                new PropLook(10, "Wooden chair", PropsCatalogueTests.Chair, new(5, 2, 3), Quaternion.Identity, 1.5f, 123).Encode())));
            Assert.Null(model.PickUp(copy: true));
        }
        else model.Tool = new(PropsCatalogueTests.Chair, Scale: 2);
        Assert.True(tool.Turn(1));
        Assert.True(tool.TryWheel(3, KeyMods.None, vertical: true));
        var (kept, inHand, name) = (model.Tool, model.Held, tool.Name);
        r.Tick();

        Sample(r, 15, "Clay");
        Assert.Equal("ground.paint", r.Panel.CurrentVariant?.Id);
        Assert.Null(feature.ArmedTool);
        Assert.Equal($"Now on Paint with Clay. Esc: back to {name}.", r.Said[^1]);
        r.Tick();

        r.Input.Press(ShaperInput.Escape);
        Assert.Null(r.Panel.ArmedTool);
        Assert.Same(tool, feature.ArmedTool);
        Assert.Equal(kept, model.Tool);
        Assert.Equal(inHand is null ? null : inHand with { Token = model.Held!.Token }, model.Held);
        if (held) Assert.NotEqual(inHand!.Token, model.Held!.Token); // the server dropped the old one
        r.Tick();
        Assert.False(r.Panel.CanGoBackFromSample);
        Assert.Same(tool, r.Client.Hand!.Armed);
    });

    [Fact]
    public void From_a_curve_it_goes_to_Paint_and_Esc_goes_on_with_the_curve() => Run(r =>
    {
        var curve = new CurveClientFeature(r.Client, () => true, _ => { }, _ => { });
        r.Features.Add(curve);
        curve.Set(true);
        r.Tick();
        Assert.Equal(HandKind.Curve, r.Client.Hand!.Kind);
        Sample(r, 15, "Clay");
        Assert.False(curve.On);
        r.Tick();
        Assert.Equal(HandKind.Brush, r.Client.Hand!.Kind);
        r.Input.Press(ShaperInput.Escape);
        Assert.True(curve.On);
        r.Tick();
        Assert.Equal(HandKind.Curve, r.Client.Hand!.Kind);
        curve.Dispose();
    });

    /// <summary>The Area card's outline: it has the clicks whenever no other tool has them.</summary>
    private sealed class OutlineFeature(IShaperTool tool) : IShaperClientFeature
    {
        public IShaperTool? ArmedTool => tool;
        public void Dispose() { }
    }

    [Fact]
    public void From_an_outline_it_goes_to_Paint_and_Esc_goes_on_with_the_outline() => Run(r =>
    {
        var outline = new OutlineTool(r.Client, () => new(AreaForm.Outline, new CellPos[2], true));
        r.Features.Add(new OutlineFeature(outline));
        Assert.Equal(HandKind.Outline, Hand(r).Kind);
        Sample(r, 15, "Clay");
        Assert.Equal($"Now on Paint with Clay. Esc: back to {outline.Name}.", r.Said[^1]);
        Assert.Equal(HandKind.Brush, Hand(r).Kind);
        r.Input.Press(ShaperInput.Escape);
        Assert.Equal(HandKind.Outline, Hand(r).Kind);
        Assert.False(r.Panel.CanGoBackFromSample);
    });

    [Fact]
    public void The_Shaper_Brush_in_the_hand_takes_it_the_same_way()
    {
        var session = new PanelSessionTests.Session();
        BrushController Holding(BrushPreset preset) => new(() => 1, () => true, session, () => null, preset,
            _ => { }, (_, _) => { }, _ => { }, new BrushControllerTests.FakeInputs(), new ShaperHintBoard(), a => a(), () => 1_000);
        TerrainSampleMatch Of(byte id, string name) => new(id, name, "Ground", new(88), default);

        using var raise = Holding(new("add", 6, .5, "smooth", Pattern: "9"));
        Assert.Equal("Raise now uses Clay.", raise.ApplySampledMaterial(Of(15, "Clay")).Notice!.FeedbackText);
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
        Assert.Contains("your mix stays", r.Said[^1]);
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
