using System.Numerics;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Panel;
using KilnShaper.Props;
using Xunit;

namespace KilnShaper.Tests;

public sealed class PropsToolTests
{
    [Fact]
    public void A_prop_click_stages_a_preview_at_the_exact_air_point_never_a_world_write()
    {
        var session = new PropsClientTests.Session();
        using var model = new PropsClientModel(session, action => action());
        model.Tool = new(Template: PropsCatalogueTests.Chair, Distance: 12, Yaw: 16, Refund: true);
        model.Target(new(1.25, 42.75, 3.125), Vector3.UnitY);
        var drafts = new List<PanelDraft>();
        var tool = new PropsPlacementTool(model, session, draft => { drafts.Add(draft); return true; });
        tool.Primary(new(new(2, 4, 6), true, 0, false));
        var draft = Assert.Single(drafts);
        Assert.Equal("prop-place", draft.Operation);
        Assert.Equal("1.25", draft.Parameters!["x"]);
        Assert.Equal("42.75", draft.Parameters["y"]);
        Assert.True(draft.Refund);
        Assert.False(model.Tool.Refund);
        Assert.Empty(session.Sent);
    }

    [Fact]
    public void Wheel_changes_distance_or_height_without_borrowing_the_terrain_selection()
    {
        var session = new PropsClientTests.Session();
        using var model = new PropsClientModel(session, action => action());
        model.Tool = new(Template: PropsCatalogueTests.Chair, Distance: 63.5, Snap: PropSnap.Free);
        var tool = new PropsPlacementTool(model, session, _ => true);
        Assert.True(tool.TryWheel(99, 0, false));
        Assert.Equal(64, model.Tool.Distance);
        model.Tool = model.Tool with { Snap = PropSnap.Surface }; // stands where the player aims: no distance to set
        Assert.True(tool.TryWheel(-4, 0, false));
        Assert.Equal(64, model.Tool.Distance);
        Assert.True(tool.TryWheel(2, 0, true));
        Assert.Equal(1, model.Tool.Height);
    }

    [Fact]
    public void Secondary_selects_by_world_aim_not_a_client_entity_id()
    {
        var session = new PropsClientTests.Session();
        using var model = new PropsClientModel(session, action => action());
        var tool = new PropsPlacementTool(model, session, _ => true);
        Assert.True(tool.Secondary(new(new(2, 4, 6), false, 0, false)));
        var sent = Assert.Single(session.Sent);
        Assert.Equal("props-select", sent.Op);
        Assert.True(sent.Args.GetBool("aim"));
        Assert.False(sent.Args.Has("entity"));
        Assert.Equal(1.25, sent.Args.GetDouble("x"));
    }
}
