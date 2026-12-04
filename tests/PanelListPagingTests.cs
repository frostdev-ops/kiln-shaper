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
}
