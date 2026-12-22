using Kiln;
using KilnShaper.Tuning;
using KilnShaper.Protocol;
using Xunit;

namespace KilnShaper.Tests;

public sealed class TuningPanelTests
{
    [Fact]
    public void Delayed_replies_for_an_old_tier_or_revoked_grant_cannot_replace_the_current_settings()
    {
        var session = new PanelSessionTests.Session();
        using var model = new TuningPanelModel(session, action => action());
        model.Refresh("server"); model.Refresh("trusted");
        session.Answer(1, data: new ShaperArgs().Set("tier", "server").Set("digRadius", 4));
        Assert.Null(model.Values);
        session.Answer(2, data: new ShaperArgs().Set("tier", "trusted").Set("digRadius", 2));
        Assert.Equal(2, model.Values!.GetDouble("digRadius"));
        model.Refresh("builder"); session.Grant = ShaperGrant.None; session.GrantChange();
        session.Answer(3, data: new ShaperArgs().Set("tier", "builder"));
        Assert.Null(model.Values);
        Assert.False(model.Allowed);
    }

    [Fact]
    public void A_live_permission_refresh_reloads_settings_instead_of_leaving_the_tab_empty()
    {
        var session = new PanelSessionTests.Session();
        using var model = new TuningPanelModel(session, action => action());
        model.Refresh("trusted");
        session.Answer(1, data: new ShaperArgs().Set("tier", "trusted"));
        session.GrantChange();
        Assert.Equal(2, session.Sent.Count);
        Assert.Equal("trusted", session.Sent[1].Args.GetString("tier"));
    }

    [Fact]
    public void The_active_value_is_said_in_words_not_as_True_or_False()
    {
        var values = new ShaperArgs().Set("mineAnyMaterial.effective", "True").Set("buildInShroud.effective", "False").Set("digRadius.effective", "1.5");
        Assert.Equal("On", TuningPanelTab.Active(values, "mineAnyMaterial"));
        Assert.Equal("Off", TuningPanelTab.Active(values, "buildInShroud"));
        Assert.Equal("×1.5", TuningPanelTab.Active(values, "digRadius"));
    }

    [Fact]
    public void One_wish_is_one_save_and_an_older_server_gets_the_switch_from_the_same_button()
    {
        var follows = new ShaperArgs().Set("digRadius", "1").Set("digRadius.override", false).Set("buildInShroud", "False");
        var own = new ShaperArgs().Set("digRadius", "2").Set("digRadius.override", true);
        Assert.Equal(("value", "2.5"), TuningPanelTab.Wish(follows, "digRadius", group: false, own: false, "2.5"));
        Assert.Equal(("value", "2.5"), TuningPanelTab.Wish(follows, "digRadius", group: true, own: true, "2.5"));
        Assert.Equal(("value", "3"), TuningPanelTab.Wish(own, "digRadius", group: true, own: true, "3"));
        Assert.Equal(("override", "0"), TuningPanelTab.Wish(own, "digRadius", group: true, own: false, "3"));
        // the value is stored already (an older server took only that): the switch is what is left of the wish
        Assert.Equal(("override", "1"), TuningPanelTab.Wish(follows.Set("digRadius", "2.5"), "digRadius", group: true, own: true, "2.5"));
        Assert.Equal(("override", "1"), TuningPanelTab.Wish(follows, "buildInShroud", group: true, own: true, "0"));

        using var model = new TuningPanelModel(new PanelSessionTests.Session(), action => action());
        model.Refresh("trusted");
        Assert.Equal("1", model.Draft("digRadius", "value", "3", own: true).Parameters!["own"]);
        Assert.False(model.Draft("digRadius", "override", "1", own: true).Parameters!.ContainsKey("own"));
        Assert.False(model.Draft("digRadius", "value", "3").Parameters!.ContainsKey("own"));
    }

    [Fact]
    public void A_staged_setting_has_frozen_arguments_and_explicit_confirmation()
    {
        var session = new PanelSessionTests.Session();
        using var model = new TuningPanelModel(session, action => action());
        model.Refresh("trusted");
        var draft = model.Draft("digRadius", "value", "3");
        model.Refresh("server");
        Assert.Equal("trusted", draft.Parameters!["tier"]);
        Assert.Equal("1", draft.Parameters["confirm"]);
        Assert.Equal("3", draft.Parameters["value"]);
        Assert.Equal("tuning", draft.Operation);
    }
}
