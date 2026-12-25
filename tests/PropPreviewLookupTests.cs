using System.Numerics;
using Kiln;
using KilnShaper.Preview;
using KilnShaper.Props;
using KilnShaper.Protocol;
using Xunit;

namespace KilnShaper.Tests;

public class PropPreviewLookupTests
{
    private static readonly PropModelBox Chair = new(new(0, 0, -1), new(2, 3, 1), .5f);

    [Fact]
    public void Outline_uses_the_model_origin_and_scales_before_turning()
    {
        WorldPosition pivot = new(300000.25, 5, -70000);
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
        Assert.True(Chair.TryPlace(pivot, turn, new(3), out var at, out var extent));
        Assert.Equal(pivot.X, at.X, 4);
        Assert.Equal(9.5, at.Y, 4);
        Assert.Equal(-70003, at.Z, 4);
        Assert.Equal(new Vector3(6, 9, 6), extent);
        Assert.True(Chair.TryPlace(pivot, Quaternion.Identity, Vector3.One, out at, out extent));
        Assert.Equal(new WorldPosition(300000.75, 5.75, -70000), at);
        Assert.Equal(new Vector3(1, 1.5f, 1), extent);
    }

    [Fact]
    public void No_box_is_guessed_for_unknown_stock_scales_or_bad_geometry()
    {
        var noScale = Chair with { TemplateScale = null };
        Assert.False(noScale.TryPlace(default, Quaternion.Identity, Vector3.One, out _, out _));
        Assert.True(noScale.TryPlace(default, Quaternion.Identity, new(2), out _, out _));
        Assert.False(Chair.TryPlace(default, default, Vector3.One, out _, out _));
        Assert.False(Chair.TryPlace(default, Quaternion.Identity, new(float.NaN), out _, out _));
        Assert.False((Chair with { Max = new(-4) }).TryPlace(default, Quaternion.Identity, new(3), out _, out _));
        Assert.False(new PropModelBox(new(1, 2, 3), new(1, 2, 3), 1f).TryPlace(default, Quaternion.Identity, Vector3.One, out _, out _));
    }

    [Fact]
    public void Flat_authored_model_box_places_around_exact_pivot_while_point_box_is_rejected()
    {
        // Real Hotfix 9 flat RenderModel bounds: Props_DesertTemple_Doorframe_02a has dy == 0.
        var flat = new PropModelBox(new(-0.25f, 6f, 0.121f), new(0.25f, 6f, 0.36f), 1f);
        var pivot = new WorldPosition(10, 2, -4);
        Assert.True(flat.TryPlace(pivot, Quaternion.Identity, new(2), out var center, out var size));
        Assert.Equal(10.0, center.X, 4);
        Assert.Equal(14.0, center.Y, 4);
        Assert.Equal(-4.0 + (0.121f + 0.36f), center.Z, 3);
        Assert.Equal(1.0f, size.X, 4);
        Assert.Equal(0.0f, size.Y, 4);
        Assert.Equal(0.478f, size.Z, 3);
    }

    [Fact]
    public void Delayed_ticks_cannot_deliver_an_old_template_or_an_old_world()
    {
        List<Action> posts = [];
        var session = new PanelSessionTests.Session { Tick = posts.Add };
        var lookup = new PropPreviewLookup(_ => Chair);
        // one of Shaper's pieces is known without asking: another size never loses its outline for a tick
        Assert.Equal(new PropModelBox(new(-4, -1.5f, -.25f), new(4, 1.5f, .25f), 1), lookup.Read("KilnShaper_Invisible_8x3"));
        lookup.Update(session, "KilnShaper_Invisible_8x3", 0);
        Assert.Empty(posts);
        lookup.Update(session, "Prop_Chair", 0);
        lookup.Update(session, "Prop_Chair", 1);
        Assert.Single(posts);
        lookup.Update(session, "Prop_Bench", 2);
        posts[1]();
        posts[0]();
        Assert.Null(lookup.Read("Prop_Chair"));
        Assert.Equal(Chair, lookup.Read("Prop_Bench"));
        lookup.Update(session, "Prop_Chair", 3);
        lookup.Clear();
        lookup.Update(session, "Prop_Chair", 4);
        posts[2]();
        Assert.Null(lookup.Read("Prop_Chair"));
        posts[3]();
        Assert.Equal(Chair, lookup.Read("Prop_Chair"));
        lookup.Update(session, null, 5);
        Assert.Null(lookup.Read("Prop_Chair"));
    }

    [Fact]
    public void Renderer_not_ready_retries_off_frame_and_never_once_per_tick()
    {
        var session = new PanelSessionTests.Session();
        int calls = 0;
        var lookup = new PropPreviewLookup(_ => ++calls == 1 ? null : Chair);
        for (int i = 0; i < 1000; i++) lookup.Update(session, "Prop_Chair", i);
        Assert.Equal(1, calls);
        Assert.Null(lookup.Read("Prop_Chair"));
        lookup.Update(session, "Prop_Chair", 1000);
        Assert.Equal(2, calls);
        Assert.Equal(Chair, lookup.Read("Prop_Chair"));
    }

    [Fact]
    public void Preview_retains_exact_quaternion_including_at_a_pole_and_rejects_partial_data()
    {
        var data = new ShaperArgs().Set("preview", "prop").Set("x", 0).Set("y", 1).Set("z", 2)
            .Set("sizeX", 2).Set("sizeY", 2).Set("sizeZ", 2);
        Assert.Null(PreviewMarker.Read(data)!.Template);
        var turn = Quaternion.CreateFromYawPitchRoll(.38f, MathF.PI / 2, -.3f);
        data.Set("prop.template", "Prop_Chair").Set("prop.qx", turn.X);
        Assert.Null(PreviewMarker.Read(data));
        data.Set("prop.qy", turn.Y).Set("prop.qz", turn.Z).Set("prop.qw", turn.W);
        var marker = PreviewMarker.Read(data)!;
        Assert.Equal("Prop_Chair", marker.Template);
        Assert.Equal(1, Quaternion.Dot(turn, marker.Rotation), 5);
        Assert.Null(PreviewMarker.Read(data.Set("prop.qw", double.PositiveInfinity)));
    }

    [Fact]
    public void Stock_scale_defaults_to_one_only_when_ScaleComponent_is_explicitly_absent()
    {
        Assert.Equal(0.3f, PropPreviewLookup.ReadStockScale(() => 0.3, () => throw new InvalidOperationException()));
        Assert.Null(PropPreviewLookup.ReadStockScale(() => 0.0, () => { }));
        Assert.Null(PropPreviewLookup.ReadStockScale(() => -1.5, () => { }));
        Assert.Null(PropPreviewLookup.ReadStockScale(() => double.NaN, () => { }));
        Assert.Null(PropPreviewLookup.ReadStockScale(() => double.PositiveInfinity, () => { }));

        // Explicit absent component -> stock scale is 1.
        Assert.Equal(1f, PropPreviewLookup.ReadStockScale(
            () => throw new KeyNotFoundException("Prop_Chair.ScaleComponent.uniformScale"),
            () => throw new KeyNotFoundException("Prop_Chair.ScaleComponent: no component ScaleComponent")));

        // ScaleComponent exists (e.g. uniformScale renamed) or components unreadable -> unknown (null), never guessed as 1.
        Assert.Null(PropPreviewLookup.ReadStockScale(
            () => throw new KeyNotFoundException("Prop_Chair.ScaleComponent.uniformScale"),
            () => { }));
        Assert.Null(PropPreviewLookup.ReadStockScale(
            () => throw new KeyNotFoundException("Prop_Chair.ScaleComponent.uniformScale"),
            () => throw new KeyNotFoundException("Prop_Chair.ScaleComponent: the template's components are not readable")));
    }

    [Fact]
    public void PropsClientModel_ReadPreviewState_returns_consistent_tool_and_held_across_pickup_and_putback()
    {
        var session = new TabUsabilityTests.Session();
        using var model = new PropsClientModel(session, action => action());
        var chair = PropsCatalogueTests.Chair;
        var look = new PropLook(42, "Chair", chair, new(1, 2, 3), Quaternion.Identity, 1.5f, 0);
        model.SendWalls(new WorldPosition(1, 2, 3), 99);
        uint wallsId = session.Sent[^1].Id;
        var wire = new ShaperArgs().Set(PropLook.Key, look.Encode());
        session.Reply(wallsId, "props-walls", true, "", wire);

        model.Tool = model.Tool with { Template = null, Yaw = 90, Scale = 1f, FreeHammer = true };
        Assert.Null(model.PickUp(copy: false));
        var (_, heldTool, held) = model.ReadPreviewState();
        Assert.NotNull(held);
        Assert.Equal(chair, heldTool.Template);
        Assert.False(heldTool.FreeHammer);
        Assert.Equal(0, heldTool.Yaw);
        Assert.Equal(1.5f, heldTool.Scale);

        Assert.True(model.PutBack());
        var (_, restoredTool, after) = model.ReadPreviewState();
        Assert.Null(after);
        Assert.True(restoredTool.FreeHammer);
        Assert.Equal(90, restoredTool.Yaw);
    }
}
