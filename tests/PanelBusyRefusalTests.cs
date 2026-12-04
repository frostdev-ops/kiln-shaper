using Kiln;
using KilnShaper.Client;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using Xunit;
namespace KilnShaper.Tests;

/// <summary>panel-a (s2 review 9a40cfe): the server's two Busy answers the panel causes itself are never shown. A newer
/// automatic preview replaces an older one ("A newer preview replaced this one."), and a held brush's dab holds the
/// player's one running-change slot for a tick ("Your last change is still running"): the panel's brush skips a dab
/// while the last one is still on its way.</summary>
[Collection("PanelBrushFactory")]
public sealed class PanelBusyRefusalTests
{
    private const string StillRunning = "Your last change is still running. Wait for it, or cancel it.";
    private const string Replaced = "A newer preview replaced this one.";
    private static PanelDraft Brush() => new("brush", Parameters: new Dictionary<string, string> { ["kind"] = "add", ["radius"] = "2" });
    private static ShaperToolClick Click(bool repeat = false) => new(new(1, 2, 3), false, KeyMods.None, repeat);

    [Fact] public void A_held_brush_skips_a_dab_while_the_last_one_is_still_on_its_way()
    {
        var session = new PanelSessionTests.Session(); long now = 0;
        using var p = new ShaperPanel(session) { Clock = () => now };
        Assert.True(p.ArmTool(Brush()));
        var tool = p.ArmedTool!;
        tool.Primary(Click());
        Assert.Single(session.Sent);
        tool.Primary(Click(true)); tool.Primary(Click(true));
        Assert.Single(session.Sent);                             // the first dab has no answer yet: skip, don't queue
        session.Answer(1);
        tool.Primary(Click(true));
        Assert.Equal(2, session.Sent.Count);
        Assert.NotEqual(session.Sent[0].Seed, session.Sent[1].Seed);
        session.Refuse(2, RefusalCode.Busy, StillRunning); p.Tick();
        Assert.DoesNotContain("still running", p.Message);       // a dab that lost the race is not news
        tool.Primary(Click(true));
        Assert.Equal(3, session.Sent.Count);                     // and its refusal frees the next dab
    }

    [Fact] public void A_dab_that_never_hears_back_stops_holding_the_brush_after_a_few_seconds()
    {
        var session = new PanelSessionTests.Session(); long now = 0;
        using var p = new ShaperPanel(session) { Clock = () => now };
        p.ArmTool(Brush());
        var tool = p.ArmedTool!;
        tool.Primary(Click());
        now += 1000; tool.Primary(Click(true));
        Assert.Single(session.Sent);
        now += BrushDabGate.LostAfterMs; tool.Primary(Click(true));
        Assert.Equal(2, session.Sent.Count);
    }

    [Fact] public void Other_dab_refusals_still_tell_the_player_why()
    {
        var session = new PanelSessionTests.Session();
        using var p = new ShaperPanel(session);
        p.ArmTool(Brush());
        p.ArmedTool!.Primary(Click());
        session.Refuse(1); p.Tick();
        Assert.Equal("You cannot build here.", p.Message);
        p.ArmedTool!.Primary(Click(true));
        Assert.Equal(2, session.Sent.Count);
    }

    [Fact] public void A_replaced_automatic_preview_is_dropped_without_a_word()
    {
        var session = new PanelSessionTests.Session(); long now = 1000;
        using var p = new ShaperPanel(session) { Clock = () => now };
        p.SetMaterials([new MaterialChoice(9, "Stone Block", "Blocks", new(77), new(1, 2, 3, 4))]);
        p.SetGrid(.5, default);
        Assert.True(p.Choose("fill", "fill.walls"));
        now += 300; p.Tick();
        Assert.Single(session.Sent);
        Assert.True(p.Choose("fill", "fill.floor"));
        now += 300; p.Tick();
        Assert.Equal(2, session.Sent.Count);
        string before = p.Message;
        session.Refuse(1, RefusalCode.Busy, Replaced); p.Tick();
        Assert.Equal(before, p.Message);
        Assert.Equal(PreviewPhase.Loading, p.State.Phase); Assert.Equal(2u, p.State.PreviewId);
        // Even the current one: no message, and the panel builds it again after the pause.
        session.Refuse(2, RefusalCode.Busy, Replaced); p.Tick();
        Assert.Equal(before, p.Message);
        now += 300; p.Tick();
        Assert.Equal(3, session.Sent.Count);
        Assert.Equal("floor", session.Sent[2].Op); Assert.Equal("1", session.Sent[2].Args.Get("preview.auto"));
    }

    [Fact] public void A_manual_preview_still_shows_a_busy_refusal()
    {
        var session = new PanelSessionTests.Session();
        using var p = new ShaperPanel(session);
        Assert.True(p.Stage(new("set")));
        session.Refuse(1, RefusalCode.Busy, StillRunning); p.Tick();
        Assert.Equal(StillRunning, p.Message);
    }
}
