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

    /// <summary>The card named kept areas by number only; <c>/sh kept</c> also said where each one is.</summary>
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
        Assert.Equal("Kept area 1 · 4 parts (about 120 m north)", p.KeptLines[0]);
        Assert.Equal("Kept area 2 · 1 parts (right next to you)", p.KeptLines[1]);
        Assert.Equal("Kept area 3 · 2 parts", p.KeptLines[2]);
    }

    private static (PanelSessionTests.Session Session, ShaperPanel Panel) WithOneKeptArea(bool admin)
    {
        var session = new PanelSessionTests.Session();
        session.Grant = session.Grant with { Admin = admin };
        var p = new ShaperPanel(session);
        p.SetGrid(.5, default);
        p.RefreshKept();
        session.Answer(1, data: new ShaperArgs().Set("offset", 0).Set("next", -1).Set("count", 1).Set("total", 1).Set("area.0.index", 3).Set("area.0.chunks", 1));
        p.Tick();
        return (session, p);
    }

    /// <summary>A zone in a kept area stopped its release with words about a typed "-p". An admin gets a second step
    /// that includes protected objects for that one release.</summary>
    [Fact] public void An_admin_releases_a_protected_kept_area_in_a_second_step_that_counts_once()
    {
        var (session, p) = WithOneKeptArea(admin: true);
        using var _ = p;
        Assert.True(p.PreviewRelease(3));
        var first = session.Sent[^1];
        Assert.False(first.Flags.HasFlag(RequestFlags.IncludeProtected));
        session.Refuse(first.Id, RefusalCode.Protected, "The zone \"Town\" is protected. To change it, add -p to the command."); p.Tick();
        Assert.Equal(3, p.ReleaseStopped);
        Assert.DoesNotContain("-p", p.SettingsSaid);
        Assert.Equal("The zone \"Town\" is protected. Releasing this area anyway changes the protected part too, for this one release.", p.SettingsSaid);

        Assert.True(p.PreviewRelease(3, anyway: true));
        Assert.Equal(0, p.ReleaseStopped);
        Assert.True(session.Sent[^1].Flags.HasFlag(RequestFlags.IncludeProtected));
        session.Answer(session.Sent[^1].Id, data: new ShaperArgs().Set("preview", "box").Set("box", "0,0,0,2,2,2")); p.Tick();
        if (!p.HasPreview || p.State.Phase != PreviewPhase.Ready) { session.Surface(session.Sent[^1].Id, 1); p.Tick(); }
        Assert.True(p.Apply());
        var release = session.Sent[^1];
        Assert.True(release.Flags.HasFlag(RequestFlags.IncludeProtected));
        session.AnswerAs(release.Id, "release", 0, "Released."); p.Tick(); p.Tick();
        Assert.Equal("Released.", p.SettingsSaid);
        Assert.Equal("kept", session.Sent[^1].Op); // the list is read again

        Assert.True(p.PreviewRelease(3)); // the next one starts plain
        Assert.False(session.Sent[^1].Flags.HasFlag(RequestFlags.IncludeProtected));
    }

    [Fact] public void Everyone_else_reads_why_a_protected_kept_area_stays()
    {
        var (session, p) = WithOneKeptArea(admin: false);
        using var _ = p;
        p.PreviewRelease(3, anyway: true); // only an admin's flag ever goes out
        Assert.False(session.Sent[^1].Flags.HasFlag(RequestFlags.IncludeProtected));
        session.Refuse(session.Sent[^1].Id, RefusalCode.Protected, "The zone \"Town\" is protected and in the way."); p.Tick();
        Assert.Equal("The zone \"Town\" is protected and in the way. An admin can release this area anyway.", p.SettingsSaid);
    }

    /// <summary>The server's sentence speaks of a change ("nothing was changed. Keep away from it"): a release says what it means here.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public void A_stopped_release_names_what_is_in_the_way_and_who_can_go_on(bool admin)
    {
        var (session, p) = WithOneKeptArea(admin);
        using var _ = p;
        const string chest = "Large Chest with items in it (about 12 m north)";
        Assert.True(p.PreviewRelease(3));
        session.Refuse(session.Sent[^1].Id, RefusalCode.Protected, admin ? ShaperLocale.Get("errors.protected.in_the_way_admin_typed", chest) : ShaperLocale.Get("errors.protected.in_the_way", chest)); p.Tick();
        Assert.Equal(chest + (admin ? " is protected. Releasing this area anyway changes the protected part too, for this one release."
            : " is protected, so this area can't be released. An admin can release it anyway."), p.SettingsSaid);
        // far away the server names nothing
        Assert.True(p.PreviewRelease(3));
        session.Refuse(session.Sent[^1].Id, RefusalCode.Protected, ShaperLocale.Get("errors.protected.far")); p.Tick();
        Assert.Equal(admin ? ShaperLocale.Get("panel.settings.release_protected_admin") : "Something protected is in that area. An admin can release this area anyway.", p.SettingsSaid);
    }

    /// <summary>The audit's rule: no words offer Undo where it is off or while materials are paid for.</summary>
    [Fact] public void No_card_offers_undo_where_it_does_not_work()
    {
        var session = new PanelSessionTests.Session();
        using var p = new ShaperPanel(session);
        using var chests = new KilnShaper.Chests.ChestPanelModel(session, a => a());
        Assert.Contains("64", p.UndoNote()); Assert.Equal(ShaperLocale.Get("chests.panel.undo_note"), chests.UndoNote);
        var works = session.Grant;
        foreach (var grant in new[] { works with { HistoryEntries = 0 }, works with { RequireMaterials = true } })
        {
            session.Grant = grant;
            Assert.Equal(ShaperLocale.Get("chests.undo_off"), p.UndoNote()); Assert.Equal(ShaperLocale.Get("chests.undo_off"), chests.UndoNote);
        }
    }
}
