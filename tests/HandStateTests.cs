using System.Reflection;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using Xunit;
using Rig = KilnShaper.Tests.ModeToolPickingTests.Rig;

namespace KilnShaper.Tests;

/// <summary>ux-contract: the badge, the tool strip and the hint row read one record of what the player holds (HandState.cs), made
/// again only when something in it changed. With the real client and panel.</summary>
public sealed class HandStateTests
{
    private static readonly SelectionWire Marked = new(SelectionShape.Cuboid, new(4, 4, 0, 8, 4, 8), 1, []);

    private static void Run(Action<Rig> test) => ModeToolPickingTests.Run(test);

    private static HandState Now(Rig r)
    {
        r.Tick();
        return r.Client.Hand!;
    }

    private static void Mark(Rig r)
    {
        r.Client.OnSelection(new(r.Client.Selection.Revision + 1, Marked, new(4, 4, 0), new(11, 7, 7), 256));
        r.Panel.Tick(); // another area drops a preview: not the ones made after this
    }

    private static void AimAt(Rig r, CellPos cell, bool air = false) => r.Client.SetTarget(new(cell, air, null, air ? ShaperTargetKind.Air : ShaperTargetKind.Terrain));

    private sealed class Feature(IShaperTool tool) : IShaperClientFeature
    {
        public IShaperTool? ArmedTool => tool;
        public void Dispose() { }
    }

    /// <summary>A tool of another feature that says only what every tool must.</summary>
    private sealed class PlainTool : IShaperTool
    {
        public string Name => "Sprinkler";
        public string ClickHint => "sprinkle here";
        public void Primary(ShaperToolClick click) { }
    }

    /// <summary>Puts a tool of <paramref name="kind"/> in the hand; returns its name.</summary>
    private static string Take(Rig r, string kind)
    {
        string Pick(string job, string variant, string name) { Assert.True(r.Panel.Choose(job, variant)); return name; }
        string Lend(IShaperTool tool) { r.Features.Add(new Feature(tool)); return tool.Name; }
        switch (kind)
        {
            case "nothing": return "Mark area";
            case "walls": return Pick("fill", "fill.walls", "Walls");
            case "bits":
                Assert.True(r.Panel.Choose("ground", "ground.area.smooth"));
                PanelFragmentRepairTests.SetRepair(r.Panel, true);
                return "Clear floating bits";
            case "ball": return Pick("shapes", "shapes.sphere", "Ball");
            case "wedge": return Pick("shapes", "shapes.wedge", "Wedge");
            case "clearcube": return Pick("fill", "fill.clearcube", "Clear cube");
            case "paste": return Pick("copy", "copy.paste", "Paste");
            case "blueprint":
                typeof(ShaperPanel).GetMethod("ArmPlace", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(r.Panel, ["Cottage"]);
                return "Place Cottage";
            case "brush": return Pick("ground", "ground.add", "Raise");
            case "outline": return Lend(new OutlineTool(r.Client, () => AreaView.Default));
            case "curve": return Lend(new CurveTool(r.Client));
            case "other": return Lend(new PlainTool());
            case "prop":
                ModeToolPickingTests.PropsWithImmediateSends(r).Model.Tool = new(FreeHammer: true);
                return ShaperLocale.Get("props.tool.free_hammer");
            case "held":
                var props = ModeToolPickingTests.PropsWithImmediateSends(r);
                ModeToolPickingTests.AimAtChair(r, props);
                Assert.Null(props.Model.PickUp(copy: true));
                return "Copying Wooden chair";
            default: throw new ArgumentOutOfRangeException(nameof(kind), kind, null);
        }
    }

    /// <summary>The badge, the strip, the hint row and the strip's light say what the record says.</summary>
    private static void Agree(Rig r, HandKind kind, HandPhase phase, string name)
    {
        var hand = Now(r);
        Assert.Equal((kind, phase, name), (hand.Kind, hand.Phase, hand.Name));
        Assert.StartsWith(name, hand.Tool.Summary);
        // The badge says the mode and the tool, never its settings; the strip has those, and the hint row only what a press does.
        Assert.Equal("Shaper mode · " + (kind == HandKind.Nothing ? "Mark area" : name), r.Badge);
        var strip = r.Panel.StripNow();
        Assert.Equal(kind == HandKind.Nothing ? "Area" : name, strip.Name);
        Assert.DoesNotContain(name, strip.Line);
        Assert.NotEqual("", strip.State);
        Assert.Equal(phase == HandPhase.Ready, strip.Waits);
        Assert.Null(r.Hints.Top!.Status);
        if (hand.Armed is null) Assert.DoesNotContain(r.Hints.Top.Hints, h => h.Label is "Place" or "Shape" or "Preview here");
        var light = StripLight.Status(r.Panel.State.Phase, r.Panel.Job.Active);
        Assert.Equal(light, phase switch
        {
            HandPhase.Building => StripStatus.Building, HandPhase.Ready => StripStatus.Ready, HandPhase.Running => StripStatus.Applying, _ => StripStatus.Idle,
        });
    }

    [Theory]
    [InlineData("nothing", HandKind.Nothing), InlineData("walls", HandKind.AreaTool), InlineData("bits", HandKind.AreaTool)]
    [InlineData("ball", HandKind.Shape), InlineData("wedge", HandKind.Shape), InlineData("clearcube", HandKind.ClearCube)]
    [InlineData("paste", HandKind.Paste), InlineData("blueprint", HandKind.Blueprint), InlineData("brush", HandKind.Brush)]
    [InlineData("outline", HandKind.Outline), InlineData("curve", HandKind.Curve), InlineData("other", HandKind.Shape)]
    [InlineData("prop", HandKind.Prop), InlineData("held", HandKind.HeldObject)]
    public void Badge_strip_and_hint_row_agree_for_every_kind_in_every_state(string what, HandKind kind) => Run(r =>
    {
        r.Panel.SetGrid(.5, default);
        Mark(r);
        string name = Take(r, what);
        r.Panel.Close();
        r.Panel.Drop();
        Agree(r, kind, HandPhase.Following, name);

        // The tool's own preview, or (a brush, Select) one that Ctrl+X put up: the hand still holds the same thing.
        bool own = kind is HandKind.Shape or HandKind.ClearCube or HandKind.Paste or HandKind.Blueprint && what != "other";
        void Preview()
        {
            if (own) r.Click();
            else if (kind == HandKind.AreaTool) Assert.True(r.Panel.Stage(r.Panel.DraftFor(r.Panel.CurrentVariant!)));
            else Assert.True(r.Panel.Stage(new("cut")));
        }
        Preview();
        Agree(r, kind, HandPhase.Building, name);
        Assert.Equal(own, r.Client.Hand!.Can(HandKeys.PickUpAgain));
        r.Ready(r.Transport.Sent[^1]);
        Agree(r, kind, HandPhase.Ready, name);

        Assert.True(r.Panel.Apply());
        uint job = r.Transport.Sent[^1].Id;
        Agree(r, kind, HandPhase.Running, name);
        r.Client.OnProgress(new(job, ShaperJobState.Running, 5, 10, "Working"));
        r.Panel.Tick();
        Agree(r, kind, HandPhase.Running, name);
        Assert.Equal(50, r.Client.Hand!.Preview.Percent);

        r.Client.OnRefusal(new(job, "set", RefusalCode.Base, "You cannot build here."));
        r.Panel.Tick();
        r.Now += 100;
        Agree(r, kind, HandPhase.Refused, name);
        r.Now += 5000;
        Agree(r, kind, HandPhase.Following, name);
    });

    [Theory]
    [InlineData("nothing"), InlineData("walls"), InlineData("ball"), InlineData("wedge"), InlineData("clearcube"), InlineData("paste")]
    [InlineData("brush"), InlineData("outline"), InlineData("curve"), InlineData("prop"), InlineData("held")]
    public void The_same_record_stays_while_nothing_changes(string what) => Run(r =>
    {
        Mark(r);
        Take(r, what);
        r.Panel.Close();
        var first = Now(r);
        var line = r.Panel.StripText().Settings;
        for (int i = 0; i < 5; i++) Assert.Same(first, Now(r));
        if (first.Armed is not null) Assert.Same(line, r.Panel.StripText().Settings);
        AimAt(r, new(80, 6, 4), air: true);
        var moved = Now(r);
        Assert.NotSame(first, moved);
        Assert.Same(moved, Now(r));
    });

    [Fact]
    public void Each_wheel_turn_makes_one_new_record_with_the_values() => Run(r =>
    {
        Take(r, "ball");
        r.Panel.Close();
        var hand = Now(r);
        Assert.Equal((4d, null, 0), (hand.Tool.Size, hand.Tool.Height, hand.Tool.Lift));
        Assert.Equal(new HandMaterial(HandMaterialKind.One, 9), hand.Tool.Material);
        var tool = r.Panel.ArmedTool!;
        tool.TryWheel(2, KeyMods.Shift, false);
        Assert.Equal(6d, Now(r).Tool.Size);
        tool.TryWheel(-3, KeyMods.None, true);
        Assert.Equal(-3, Now(r).Tool.Lift);

        Take(r, "clearcube");
        double size = Now(r).Tool.Size!.Value;
        r.Panel.ArmedTool!.TryWheel(1, KeyMods.Shift, false);
        Assert.Equal(size + 2, Now(r).Tool.Size);

        Assert.True(r.Panel.Choose("shapes", "shapes.cyl"));
        Assert.Equal(8, Now(r).Tool.Height);

        Take(r, "brush");
        r.Panel.ArmedTool!.TryWheel(-4, KeyMods.Alt, false);
        Assert.Equal(.8, Now(r).Tool.Strength!.Value, 6);
        Assert.Equal("brush.add", r.Client.Hand!.Tool.Id);
    });

    [Fact]
    public void An_area_tool_says_its_material_as_a_value() => Run(r =>
    {
        HandMaterial Material() => Now(r).Tool.Material;
        Assert.True(r.Panel.Choose("fill", "fill.set"));
        Assert.Equal(new(HandMaterialKind.One, 9), Material());
        r.Panel.PickAir();
        Assert.Equal(new(HandMaterialKind.Air), Material());
        r.Panel.SetMaterial(9);
        var mix = (Dictionary<byte, int>)typeof(ShaperPanel).GetField("mix", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(r.Panel)!;
        (mix[12], mix[9]) = (1, 2);
        Assert.Equal(new(HandMaterialKind.Mix, Mix: "9:2,12:1"), Material());
        Assert.Same(r.Client.Hand, Now(r));
        Assert.Equal(r.Panel.DraftFor(r.Panel.CurrentVariant!).Parameters!["pattern"], Material().Mix); // what is sent
        mix.Clear();
        Assert.True(r.Panel.Choose("fill", "fill.excavate"));
        Assert.Equal(HandMaterialKind.None, Material().Kind);
        Assert.True(r.Panel.Choose("ground", "ground.area.flatten"));
        Assert.Equal(HandMaterialKind.Own, Material().Kind);
    });

    [Fact]
    public void The_aim_is_on_the_preview_elsewhere_in_the_air_or_nowhere() => Run(r =>
    {
        Take(r, "ball");
        AimAt(r, new(20, 6, 20));
        Assert.Equal((HandAim.Elsewhere, false), (Now(r).Aim, r.Client.Hand!.Can(HandKeys.Distance)));
        r.Click();
        Assert.Equal(HandAim.OnPreview, Now(r).Aim);
        AimAt(r, new(24, 6, 20)); // the ball's edge
        Assert.Equal(HandAim.OnPreview, Now(r).Aim);
        AimAt(r, new(25, 6, 20)); // one cell beside it
        Assert.Equal(HandAim.OnPreview, Now(r).Aim);
        AimAt(r, new(26, 6, 20));
        Assert.Equal(HandAim.Elsewhere, Now(r).Aim);
        AimAt(r, new(60, 6, 20), air: true);
        Assert.Equal((HandAim.InAir, true), (Now(r).Aim, r.Client.Hand!.Can(HandKeys.Distance)));
        Assert.Equal(8, r.Client.Hand!.AirMetres!.Value, 3);
        Assert.Contains(r.Hints.Top!.Hints, h => h is { Input: ShaperHintInput.Wheel, Key: "", Label: "Nearer / farther" });
        r.Client.SetTarget(null);
        Assert.Equal((HandAim.None, null), (Now(r).Aim, r.Client.Hand!.AirMetres));

        // A paste is as big as the copy, which only the server knows: its one cell.
        Take(r, "paste");
        AimAt(r, new(20, 6, 20));
        r.Click();
        Assert.Equal(HandAim.OnPreview, Now(r).Aim);
        AimAt(r, new(22, 6, 20));
        Assert.Equal(HandAim.Elsewhere, Now(r).Aim);
    });

    [Fact]
    public void The_side_said_is_the_side_the_wheel_moves() => Run(r =>
    {
        Assert.Null(Now(r).WheelSide); // nothing marked
        Mark(r);
        var side = Now(r).WheelSide;
        Assert.NotNull(side);
        Assert.True(r.Client.Hand!.Can(HandKeys.Size) && r.Client.Hand.Can(HandKeys.Lift));
        r.Input.Options.OnWheel!(new(1, false, KeyMods.None));
        var sent = r.Transport.Sent[^1];
        Assert.Equal(("expand", Operations.ShaperText.Face(side.Value)), (sent.Op, sent.Args.Get("face")));
        AimAt(r, new(60, 6, 20), air: true); // the wheel is still the area's
        Assert.Equal(side, Now(r).WheelSide);
        AimAt(r, new(8, 6, 4));
        Take(r, "ball");
        Assert.Null(Now(r).WheelSide);
    });

    [Fact]
    public void A_preview_that_must_be_built_again_is_not_ready() => Run(r =>
    {
        Take(r, "ball");
        r.Click();
        r.Ready(r.Transport.Sent[^1]);
        var tool = r.Panel.ArmedTool!;
        tool.TryWheel(1, KeyMods.None, true); // asked for at once
        r.Ready(r.Transport.Sent[^1]);
        Assert.Equal(HandPhase.Ready, Now(r).Phase);
        tool.TryWheel(1, KeyMods.None, true); // too soon: waits
        Assert.Equal(PreviewPhase.Ready, r.Panel.State.Phase);
        Assert.Equal(HandPhase.Building, Now(r).Phase);
    });

    // ---- the word for making it ----

    [Theory]
    [InlineData("walls", "Build the walls"), InlineData("bits", "Clear the bits"), InlineData("ball", "Place it"), InlineData("clearcube", "Clear it")]
    [InlineData("paste", "Place it"), InlineData("blueprint", "Place it"), InlineData("held", "Place it"), InlineData("nothing", null), InlineData("brush", null)]
    [InlineData("outline", null), InlineData("curve", null), InlineData("prop", null)]
    public void The_word_says_what_happens(string what, string? word) => Run(r =>
    {
        Mark(r);
        Take(r, what);
        r.Panel.Drop();
        Assert.Equal(word, Now(r).Make);
        // Enter makes the preview on screen, whatever the hand holds.
        Assert.True(r.Panel.Stage(new("cut")));
        Assert.Equal("Cut it", Now(r).Make);
        Assert.True(r.Panel.Stage(new("set", Parameters: ShaperHotkeys.Map(ShaperInput.Delete, KeyMods.None).Parameters)));
        Assert.Equal("Clear it", Now(r).Make);
    });

    [Fact]
    public void Every_tool_that_makes_something_has_a_word_of_its_own_in_both_languages()
    {
        var tools = ShaperJobs.Ring.SelectMany(j => j.Variants).Where(v => v.Kind is JobKind.Area or JobKind.Aimed).ToArray();
        Assert.True(tools.Length > 20);
        foreach (string language in new[] { "en", "ko" })
        {
            using var texts = ShaperLocale.Scope(new OneLanguage(language));
            string other = HandWords.Make("something new")!;
            foreach (var v in tools)
            {
                string? word = HandWords.Make(v.Op);
                Assert.False(string.IsNullOrWhiteSpace(word), v.Id);
                Assert.True(word != other, v.Id);
                Assert.InRange(word!.Length, 1, 18);
            }
        }
    }

    private sealed class OneLanguage(string language) : ITextSource
    {
        private readonly JsonLocale files = JsonLocale.Beside(typeof(ShaperLocale).Assembly);
        public string Text(string key, object?[] args) => files.TextIn(language, key, args);
        public string TextIn(string other, string key, object?[] args) => files.TextIn(other, key, args);
    }

    // ---- the player's own keys ----

    [Fact]
    public void Keys_are_named_as_the_player_bound_them_with_the_controller_button() => Run(r =>
    {
        r.Client.Shortcuts.Register();
        Take(r, "wedge");
        Assert.Equal(("R", "Shift + wheel"), (Now(r).KeyFor(HandKeys.Turn), r.Client.Hand!.KeyFor(HandKeys.Size)));
        Assert.True(r.Client.Hand.Can(HandKeys.Turn));
        Assert.False(r.Client.Hand.Can(HandKeys.Mirror));

        Assert.True(KeyBindings.Rebind("kiln-shaper.tool.mirror", "Numpad5"));
        Assert.True(KeyBindings.Rebind("kiln-shaper.tool.rotate", "Pad:Y")); // beside R, as on Kiln's Keys page
        Assert.True(KeyBindings.Rebind("kiln-shaper.tool.tools", "Pad:X"));
        Assert.True(KeyBindings.Rebind("kiln-shaper.tool.sample", "None"));
        Take(r, "paste");
        var hand = Now(r);
        Assert.Equal(("R / Pad:Y", "Numpad5"), (hand.KeyFor(HandKeys.Turn), hand.KeyFor(HandKeys.Mirror)));
        Assert.Contains(r.Hints.Top!.Hints, h => h is { Key: "Tab / Pad:X", Label: "Tools" });

        Take(r, "brush");
        Assert.True(Now(r).Can(HandKeys.TakeMaterial));
        Assert.Null(r.Client.Hand!.KeyFor(HandKeys.TakeMaterial));
        Assert.DoesNotContain(r.Hints.Top!.Hints, h => h.Label == TerrainSampleText.HintLabel());
    });

    // ---- the two plain errors ----

    [Fact]
    public void The_badge_names_the_area_tool_and_Paste_says_what_a_click_does() => Run(r =>
    {
        Take(r, "walls");
        r.Tick();
        Assert.Equal("Shaper mode · Walls", r.Badge); // was Select
        Take(r, "paste");
        r.Tick();
        Assert.Equal(("Paste", ""), r.Panel.StripText()); // was Paste, Paste
        Assert.Contains(r.Hints.Top!.Hints, h => h is { Input: ShaperHintInput.LeftClick, Label: "Preview here", Main: true });
        r.Features.Add(new Feature(new PlainTool()));
        r.Panel.Disarm();
        r.Tick();
        Assert.Equal(("Sprinkler", "sprinkle here"), (r.Panel.StripNow().Name, r.Panel.StripNow().State)); // a feature's tool: its own words
    });

    [Theory]
    [InlineData("zone", "set", "Save it", "저장하기"), InlineData("zone", "edit", "Save it", "저장하기"), InlineData("zone", "remove", "Remove", "제거하기")]
    [InlineData("altar", "set", "Save it", "저장하기"), InlineData("tuning", null, "Save it", "저장하기")]
    [InlineData("chest", "place", "Place it", "놓기"), InlineData("chest", "edit", "Save it", "저장하기"), InlineData("chest", "clear", "Remove", "제거하기")]
    [InlineData("release", null, "Release it", "해제하기"), InlineData("prop-rotate", null, "Place it", "놓기")]
    public void A_page_of_the_world_tools_says_what_its_preview_does(string op, string? action, string english, string korean) => Run(r =>
    {
        Assert.True(r.Panel.Stage(new(op, Parameters: action is null ? null : new Dictionary<string, string> { ["action"] = action })));
        Assert.Equal(english, Now(r).Make);
        using var texts = ShaperLocale.Scope(new OneLanguage("ko"));
        Assert.Equal(korean, HandWords.Make(HandWords.IdOf(op, null, null, action)));
    });

    [Theory]
    [InlineData("sphere", true), InlineData("walls", true), InlineData("paste", true), InlineData("prop-place", true), InlineData("path", true)]
    [InlineData("replace", false), InlineData("tapestry", false), InlineData("prop-move", false), InlineData(ShaperJobs.RemoveObjects, false), InlineData("smooth", false)]
    [InlineData("undo", false), InlineData("zone", false), InlineData("release", false), InlineData(null, false)]
    public void Only_what_puts_something_new_there_is_made(string? op, bool builds) => Assert.Equal(builds, HandWords.Builds(op));
}
