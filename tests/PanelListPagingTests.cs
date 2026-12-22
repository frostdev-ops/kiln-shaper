using KilnShaper.Panel;
using KilnShaper.Protocol;
using Xunit;
namespace KilnShaper.Tests;
public sealed class PanelListPagingTests
{
    [Fact] public void History_follows_next_and_combines_undo_then_redo_pages()
    {
        var session = new PanelSessionTests.Session(); using var p = new ShaperPanel(session);
        p.RefreshHistory();
        session.Answer(1, data: new ShaperArgs().Set("offset", 0).Set("next", 1).Set("more", true).Set("undo", 1).Set("redo", 0)
            .Set("undo.0.id", 5).Set("undo.0.label", "Fill").Set("undo.0.cells", 10));
        p.Tick(); Assert.Equal(2, session.Sent.Count); Assert.Equal(1, session.Sent[1].Args.GetInt("offset"));
        session.Answer(2, data: new ShaperArgs().Set("offset", 1).Set("next", -1).Set("more", false).Set("undo", 0).Set("redo", 1)
            .Set("redo.0.id", 6).Set("redo.0.label", "Wall").Set("redo.0.cells", 20));
        p.Tick(); Assert.Equal(2, p.History.Entries.Count); Assert.True(p.History.Entries[1].Undone);
    }
    [Fact] public void Kept_pages_follow_next_keep_server_area_numbers_and_total()
    {
        var session = new PanelSessionTests.Session(); using var p = new ShaperPanel(session);
        p.RefreshKept(); session.Answer(1, data: new ShaperArgs().Set("offset", 0).Set("next", 1).Set("more", true).Set("count", 1).Set("total", 8)
            .Set("area.0.index", 2).Set("area.0.chunks", 4));
        p.Tick(); Assert.Equal(2, session.Sent.Count); Assert.Equal(1, session.Sent[1].Args.GetInt("offset"));
        session.Answer(2, data: new ShaperArgs().Set("offset", 1).Set("next", -1).Set("more", false).Set("count", 1).Set("total", 8)
            .Set("area.0.index", 5).Set("area.0.chunks", 7));
        p.Tick(); Assert.Equal(8, p.KeptAreas); Assert.Equal(new[] { 2, 5 }, p.KeptAreaNumbers);
    }

    /// <summary>ux-library: the card named kept areas by number only; <c>/sh kept</c> also said where each one is.</summary>
    [Fact] public void Kept_areas_say_how_far_away_they_are_and_which_way_as_the_typed_command_does()
    {
        var session = new PanelSessionTests.Session();
        using var p = new ShaperPanel(session) { LooksFrom = () => new Kiln.WorldPosition(10, 5, 10) };
        p.SetGrid(.5, default);
        p.RefreshKept(); session.Answer(1, data: new ShaperArgs().Set("offset", 0).Set("next", -1).Set("more", false).Set("count", 3).Set("total", 3)
            .Set("area.0.index", 1).Set("area.0.chunks", 4).Set("area.0.box", "0,0,260,64,32,64")  // from 130 m north on
            .Set("area.1.index", 2).Set("area.1.chunks", 1).Set("area.1.box", "0,0,0,64,32,64")    // around the player
            .Set("area.2.index", 3).Set("area.2.chunks", 2));                                      // an older server says no place
        p.Tick();
        Assert.Equal("Saved area 1 · 4 parts (about 120 m north)", p.KeptLines[0]);
        Assert.Equal("Saved area 2 · 1 parts (right next to you)", p.KeptLines[1]);
        Assert.Equal("Saved area 3 · 2 parts", p.KeptLines[2]);
    }
}
