using Kiln;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>A page's main buttons are in its card's fixed foot, in view however much the page scrolls, with one line that is about
/// that page: "Pick a tool to see it before making a change." stood there on cards without any tool.</summary>
public sealed class PageFootTests
{
    private static readonly CardFooterTests.Font font = new();

    private static ShaperPanel Panel(PanelSessionTests.Session session, Func<long> clock)
    {
        var p = new ShaperPanel(session) { Clock = clock, EscapeToast = _ => { } };
        p.SetGrid(.5, default);
        return p;
    }

    private static CardFooterLayout Foot(ShaperPanel p, float width = 672, float text = 1) => p.FooterLayout(width, 1, text, font);
    private static string[] Words(CardFooterLayout l) => [.. l.Buttons.Select(b => b.Label.Split("##")[0])];

    /// <summary>One frame of a page with "Preview" and "Remove".</summary>
    private static (bool Preview, bool Remove) Page(PageFoot foot, string? why = null, string? line = null, bool remove = true)
    {
        foot.Begin();
        bool preview = foot.Press("Preview##p", why), removed = remove && foot.Press("Remove##r", kind: UiButtonKind.Destructive);
        foot.Say(line);
        foot.End();
        return (preview, removed);
    }

    [Fact]
    public void A_click_in_the_foot_is_answered_to_the_page_once_and_only_to_the_button_that_was_clicked()
    {
        var foot = new PageFoot();
        Assert.Equal((false, false), Page(foot));
        var row = foot.Shown;
        Page(foot); Assert.Same(row, foot.Shown); // a steady page lays nothing out again
        foot.Clicked(row, 1);
        Assert.Equal((false, true), Page(foot)); Assert.Equal((false, false), Page(foot));

        foot.Clicked(row, 0);
        Page(foot, why: "Mark an area first."); // grey by now
        Assert.Equal((false, false), Page(foot));
        foot.Clicked(row, 1); Page(foot, remove: false); // gone by now
        Assert.NotSame(row, foot.Shown);
        foot.Clicked(row, 0); Assert.Equal((false, false), Page(foot)); // a row that isn't shown any more
    }

    [Theory]
    [InlineData("chests")]
    [InlineData("zones")]
    [InlineData("tuning")]
    [InlineData("props")]
    [InlineData("settings")]
    [InlineData("blueprints")]
    public void No_card_without_a_tool_says_to_pick_one(string job)
    {
        using var p = Panel(new(), () => 1000);
        Assert.True(p.OpenJob(job));
        p.OpenPageFoot.Begin(); p.OpenPageFoot.End();
        var l = Foot(p);
        Assert.True(string.IsNullOrEmpty(l.Input.Message), l.Input.Message);
        Assert.Equal(FooterPart.First, l.Parts[0]); // nothing to do here but go back
    }

    [Fact]
    public void The_page_s_button_is_the_first_one_and_the_line_says_why_it_is_grey_or_what_came_of_it()
    {
        long now = 100_000;
        var session = new PanelSessionTests.Session();
        using var p = Panel(session, () => now);
        Assert.True(p.OpenJob("zones"));
        Foot(p); // the card is new
        Page(p.OpenPageFoot, why: "Mark an area first.", line: "Zones can't be undone.");
        var l = Foot(p);
        Assert.Equal(["Preview", "Remove"], Words(l)[..2]);
        Assert.Equal("Mark an area first.", l.Input.Message);
        Page(p.OpenPageFoot, line: "Zones can't be undone.");
        l = Foot(p);
        Assert.Equal("Zones can't be undone.", l.Input.Message);

        // a click previews; the preview has the foot, and what the server answers is told
        p.FooterClicked(l, 0);
        Assert.True(Page(p.OpenPageFoot, line: "Zones can't be undone.").Preview);
        Assert.True(p.Stage(new("set", false, 1)));
        l = Foot(p);
        Assert.Equal(FooterPart.First, l.Parts[0]); Assert.DoesNotContain(FooterPart.Page, l.Parts);
        session.Refuse(session.Sent[^1].Id, RefusalCode.BadArguments, "That zone is too big.");
        p.Tick();
        l = Foot(p);
        Assert.Equal(FooterPart.Page, l.Parts[0]);
        Assert.Equal("That zone is too big.", l.Input.Message);
        // a reason the button is grey for takes over once the answer was read
        Page(p.OpenPageFoot, why: "Mark an area first.");
        Assert.Equal("That zone is too big.", Foot(p).Input.Message);
        now += ShaperPanel.AnswerMs;
        Assert.Equal("Mark an area first.", Foot(p).Input.Message);
        // and so does a step that is still missing, though the button can be pressed for it
        p.OpenPageFoot.Begin(); p.OpenPageFoot.Press("Preview##p"); p.OpenPageFoot.Say("No undo."); p.OpenPageFoot.Next("Save once more."); p.OpenPageFoot.End();
        Assert.Equal("Save once more.", Foot(p).Input.Message);
    }

    [Fact]
    public void A_double_click_on_the_page_s_button_never_makes_what_the_first_click_previews()
    {
        long now = 100_000;
        var session = new PanelSessionTests.Session();
        using var p = Panel(session, () => now);
        Assert.True(p.OpenJob("chests"));
        Foot(p); Page(p.OpenPageFoot);
        p.FooterClicked(Foot(p), 0);
        Assert.True(Page(p.OpenPageFoot).Preview);
        Assert.True(p.Stage(new("set", false, 1)));
        session.Answer(session.Sent[^1].Id); p.Tick();
        now += 2000; // a slow server
        p.FooterClicked(Foot(p), 0); Assert.True(p.Job.Active); // seen and meant

        using var q = Panel(session, () => now);
        Assert.True(q.OpenJob("chests"));
        Foot(q); Page(q.OpenPageFoot);
        q.FooterClicked(Foot(q), 0);
        Assert.True(Page(q.OpenPageFoot).Preview);
        Assert.True(q.Stage(new("set", false, 1)));
        session.Answer(session.Sent[^1].Id); q.Tick();
        now += 200;
        q.FooterClicked(Foot(q), 0);
        Assert.False(q.Job.Active); // the make button stood where "Preview" was a moment ago
    }

    [Fact]
    public void A_page_whose_tool_is_used_in_the_world_keeps_the_way_back_first_and_one_without_undo_offers_none()
    {
        using var p = Panel(new(), () => 1000);
        Assert.True(p.OpenJob("props")); Foot(p);
        var foot = p.OpenPageFoot;
        foot.Begin(); foot.ToWorld(); foot.Press("Preview prop##p", kind: UiButtonKind.Secondary); foot.End();
        var l = Foot(p);
        Assert.Equal([FooterPart.First, FooterPart.Page, FooterPart.Undo], l.Parts); // Esc would only do what the first one does
        Assert.Equal([UiButtonKind.Primary, UiButtonKind.Secondary, UiButtonKind.Secondary], l.Buttons.Select(b => b.Kind));
        Assert.Null(p.HeaderToWorld(false));
        foot.Begin(); foot.NoUndo(); foot.Press("Preview value##p"); foot.End();
        Assert.Equal([FooterPart.Page, FooterPart.Esc], Foot(p).Parts);
        Assert.NotNull(p.HeaderToWorld(false)); // the page's button has its place: the way back stands in the header, and Esc stays
    }

    /// <summary>The rows with the most and the longest words, in the card's real width.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("ko")]
    public void Every_page_s_buttons_stand_whole_in_one_row_at_140_percent(string lang)
    {
        string S(string key, params object[] args) => ShaperLocale.In(lang, key, args);
        PageFoot.Button B(string key, string? shorter = null) => new(S(key) + "##" + key, shorter is null ? null : S(shorter) + "##" + key, UiButtonKind.Primary);
        PageFoot.Button[][] rows =
        [
            [B("chests.panel.preview_selected", "chests.panel.short.selected"), B("chests.panel.preview_new", "chests.panel.short.new"), B("chests.panel.use_aimed", "chests.panel.short.aimed")],
            [B("zones.panel.preview_changes"), B("zones.panel.preview_removal")],
            [B("zones.panel.preview_altar"), B("zones.panel.preview_normal_altar")],
            [B("tuning.preview_value")], [B("props.panel.preview_removal")], [B("props.panel.preview_spot")],
            [new(S("panel.save.replace", new string('m', 64)) + "##save", S("panel.save.replace_short") + "##save", UiButtonKind.Destructive)],
        ];
        foreach (var buttons in rows)
        {
            bool world = buttons is [{ Label: var only }] && only.EndsWith("props.panel.preview_spot", StringComparison.Ordinal);
            var l = CardFooterLayout.Build(new(720 - 48, 1, false, S("panel.footer.world", "Tab") + "##a", S("panel.footer.world_short", "Tab") + "##a",
                S("panel.footer.esc.put_tool_away", "Esc") + "##b", S("panel.footer.esc_short.put_away", "Esc") + "##b", S("panel.footer.undo") + "##c",
                "Ready", 1, 1.4f, Page: new(buttons, world, true)), font);
            string what = lang + ": " + string.Join(" | ", l.Buttons.Select(b => b.Label));
            Assert.False(l.LabelCut, what);
            Assert.True(l.ButtonText >= 13, $"{what}: {l.ButtonText}-unit words");
            Assert.True(l.Fitted.Sum() + CardFooterLayout.ButtonGapUnits * (l.Fitted.Length - 1) <= 720 - 48 - 2 * CardFooterLayout.PadUnits, what);
        }
    }
}
