using KilnShaper.Panel;
using KilnShaper.Preview;
using KilnShaper.Protocol;
using Xunit;
namespace KilnShaper.Tests;
public sealed class PanelMarkerTests
{
    private static ShaperArgs Point(string kind) => new ShaperArgs().Set(ShaperPreviewKeys.Marker, kind).Set("x", 1).Set("y", 2).Set("z", 3);
    [Theory] [InlineData("point", PreviewMarkerKind.Point)] [InlineData("box", PreviewMarkerKind.Box)]
    [InlineData("sphere", PreviewMarkerKind.Sphere)] [InlineData("prop", PreviewMarkerKind.Prop)]
    public void Marker_payloads_use_world_metres_and_validate_dimensions(string kind, PreviewMarkerKind expected)
    {
        var data = Point(kind).Set("sizeX", 2).Set("sizeY", 3).Set("sizeZ", 4).Set("radius", 5).Set("yaw", 90);
        var marker = Assert.IsType<PreviewMarker>(PreviewMarker.Read(data)); Assert.Equal(expected, marker.Kind);
        Assert.Equal(1, marker.At.X); Assert.Equal(90, marker.Angles.X);
    }
    [Fact] public void Missing_nonfinite_or_negative_geometry_is_not_a_preview()
    {
        Assert.Null(PreviewMarker.Read(new ShaperArgs().Set("preview", "point")));
        Assert.Null(PreviewMarker.Read(Point("sphere").Set("radius", -1)));
        Assert.Null(PreviewMarker.Read(Point("box").Set("sizeX", 1).Set("sizeY", 2).Set("sizeZ", double.NaN)));
        Assert.Null(PreviewMarker.Read(Point("unknown")));
    }
    [Fact] public void Refund_switch_is_frozen_and_sent_on_preview_and_apply()
    {
        var session = new PanelSessionTests.Session(); using var p = new ShaperPanel(session); p.SetGrid(.5, default);
        p.Stage(new("set", Refund: true)); Assert.True(session.Sent[0].Flags.HasFlag(RequestFlags.Refund));
        session.Answer(1); p.Tick(); Assert.True(p.Apply()); Assert.True(session.Sent[1].Flags.HasFlag(RequestFlags.Refund));
    }
    [Fact] public void Preview_token_is_echoed_on_apply_even_without_a_marker()
    {
        var session = new PanelSessionTests.Session(); using var p = new ShaperPanel(session); p.SetGrid(.5, default);
        p.Stage(new("paste"));
        session.Surface(1, 1);
        session.Answer(1, data: new ShaperArgs().Set(ShaperPreviewKeys.Token, "plan-1").Set("cells", 20)); p.Tick();
        Assert.Null(p.Marker);
        Assert.True(p.Apply());
        Assert.Equal("plan-1", session.Sent[1].Args.GetString(ShaperPreviewKeys.Token));
    }
}
