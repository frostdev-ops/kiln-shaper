using Kiln;

namespace KilnShaper.Panel;

/// <summary>The foot of the cards that have no tool of their own (Props, Blueprints, Loot chests, Zones, Tool tuning): the open
/// page's main buttons (<see cref="PageFoot"/>) and one line that is about that page.</summary>
public sealed partial class ShaperPanel
{
    private readonly PageFoot pageFoot = new();
    internal PageFoot OpenPageFoot => pageFoot;
    private ShaperJob? pageFootOf;
    // how many messages there were, and how many of them have had their time in this card's foot
    private long messagesSaid, messagesOld, messageAt, pagePressedAt = long.MinValue / 2;

    /// <summary>How long an answer keeps the line before the reason why the page's button is grey takes it.</summary>
    internal const long AnswerMs = 6000;

    /// <summary>The page's own buttons have the foot: nothing is previewed or being made. A tool in hand keeps its foot on a page
    /// without any.</summary>
    private PageFoot.Row? PageRow() => Job.Active || HasPreview || job is null || RowCard(job.Id) || armedTool is not null && !PageHasButtons ? null : pageFoot.Shown;
    private bool PageHasButtons => pageFoot.Shown is { Buttons.Length: > 0 };

    /// <summary>The foot's line: a tool's card says the panel's message. A page says why its button is grey, or what came of what
    /// the player did on it, or what to know before the first try; a page with nothing to say has no line.</summary>
    private string? FootLine()
    {
        if (job is null || RowCard(job.Id))
        {
            pageFootOf = null;
            // the History card says it over its button; the line keeps its room, so nothing moves when it is used
            if (job?.Id == "history" && OffersStep?.Said is { } said && said == message) return "";
            return message.Length > 0 ? Message : AreaToolMisses() ?? "";
        }
        if (!ReferenceEquals(pageFootOf, job))
        {
            pageFootOf = job;
            pageFoot.Forget();
            if (!HasPreview && !Job.Active) messagesOld = messagesSaid; // said on another card
        }
        if (Job.Active || armedTool is not null && !PageHasButtons) return Message;
        // what is said about a preview goes with it
        if (HasPreview) { messagesOld = messagesSaid; return Message; }
        bool answer = messagesSaid > messagesOld && message.Length > 0;
        if (pageFoot.Reason is { } why) return answer && Clock() - messageAt < AnswerMs ? PageMessage : why;
        // the pictures of Blueprints fill the card: they keep their size when a line comes
        return answer ? PageMessage : StoppedHere ?? pageFoot.Line ?? (FitsContent(job) || SavePageShown ? null : "");
    }

    private string? PageWhy(CardFooterLayout foot, int i) => ReferenceEquals(foot.Input.Page, pageFoot.Shown) ? pageFoot.Why(i) : "";

    /// <summary>A click on the page's button. The one that made the last change stood there: the second half of a double click on
    /// that one asks for nothing.</summary>
    private void PressPage(CardFooterLayout foot, int i)
    {
        long now = Clock();
        if (now - madeAt < SeenMs) return;
        pagePressedAt = now;
        pageFoot.Clicked(foot.Input.Page, i);
    }

    /// <summary>A grey button says what is missing when it is pointed at (the line has it for the first one).</summary>
    private void TipPageButtons(UiDraw ui, UiKit k, CardFooterLayout foot, int first)
    {
        for (int i = first; i < foot.Parts.Length && foot.Parts[i] == FooterPart.Page; i++)
        {
            var it = footerButtons[i];
            if (PageWhy(foot, i - first) is not { Length: > 0 } why || !FeelDraw.PointerIn(ui, it.MinX, it.MinY, it.MaxX, it.MaxY)) continue;
            var c = ui.Cursor;
            k.Tip(it.MinX, it.MinY - k.U(34), why, c.ScreenX + c.AvailWidth);
        }
    }
}
