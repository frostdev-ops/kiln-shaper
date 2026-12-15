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
    }

    [Fact]
    public void Delayed_ticks_cannot_deliver_an_old_template_or_an_old_world()
    {
        List<Action> posts = [];
        var session = new PanelSessionTests.Session { Tick = posts.Add };
        var lookup = new PropPreviewLookup(_ => Chair);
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
}
