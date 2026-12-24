using System.Globalization;
using Kiln;
using KilnShaper.Protocol;

namespace KilnShaper.Panel;

/// <summary>The History card: the changes, newest on top, each with how long ago it was; Undo and Redo stand in its footer. They happen
/// at once wherever the player asks for them; only "Undo back to here", which can take many changes back, shows them first.</summary>
public sealed partial class ShaperPanel
{
    /// <summary>A change's row: its name, its size and age under it, and its button. In UI units.</summary>
    private const float HistoryRow = 44;

    private void DrawHistory(UiDraw ui, UiKit k)
    {
        var entries = History.Entries;
        float start = ui.Cursor.ScreenY;
        DrawStoppedStep(ui, k);
        var c = ui.Cursor;
        float size = Sz(k, CardBody.Text), small = Sz(k, CardBody.SmallText);
        float line = k.LineHeight(GameTextStyle.UiControl, size), under = k.LineHeight(GameTextStyle.UiControl, small);
        float row = Math.Max(k.U(HistoryRow), line + under + k.U(4)), spacing = k.U(CardBody.RowGap);
        // a stopped step has its reason and its button over the list; these words go meanwhile, so that eight changes still fit
        string? intro = OffersStep is null ? ShaperLocale.Get("panel.history.intro") : null;
        float foot = intro is null ? 0 : spacing + ui.MeasureText(intro, k.U(size), c.AvailWidth - k.U(2)).Height;
        if (entries.Count == 0) Sentence(ui, k, ShaperLocale.Get("panel.history.empty"));
        else
        {
            // the list scrolls by itself where the card can't be tall enough, so what is under it stays in sight
            // (8: the space its layout adds under the last row, else a list that fits would still scroll)
            float whole = entries.Count * row + k.U(8), room = TabCardControls.BodyRoom is { } most ? most - 2 * k.U(CardFooterLayout.PadUnits) - foot - 2 * spacing - (c.ScreenY - start) : whole;
            bool begun = PanelLayout.BeginFixed(ui, "##history.list", c.AvailWidth, Math.Min(whole, Math.Max(2 * row, room)), border: false, scroll: true, flat: true);
            try { if (begun) DrawHistoryRows(ui, k, entries, row); }
            finally { PanelLayout.EndFixed(ui, begun); }
        }
        Sentence(ui, k, intro);
    }

    /// <summary>Whether Redo has something to do. An empty list may only not have come yet, so there it can be pressed.</summary>
    private static bool AnyUndone(IReadOnlyList<PanelHistoryEntry> entries)
    {
        for (int i = 0; i < entries.Count; i++) if (entries[i].Undone) return true;
        return entries.Count == 0;
    }

    private void DrawHistoryRows(UiDraw ui, UiKit k, IReadOnlyList<PanelHistoryEntry> entries, float row)
    {
        // Every change the server keeps has its row, but only the rows in view are drawn.
        var c = ui.Cursor;
        float text = Client.ShaperTextScale.Of(k), size = Sz(k, CardBody.Text), small = Sz(k, CardBody.SmallText), words = Sz(k, CardBody.ButtonText);
        float line = k.LineHeight(GameTextStyle.UiControl, size), under = k.LineHeight(GameTextStyle.UiControl, small), high = k.U(CardBody.ButtonAt(text));
        string undo = ShaperLocale.Get("panel.history.undo_to_here"), redo = ShaperLocale.Get("panel.history.redo_to_here"), undone = ShaperLocale.Get("panel.history.undone");
        float wide = Math.Max(WordsWidth(k, undo, GameTextStyle.UiButton, words), WordsWidth(k, redo, GameTextStyle.UiButton, words)) + CardBody.ButtonPad;
        float right = c.ScreenX + c.AvailWidth - k.U(2), left = c.ScreenX, room = Math.Max(1, right - left - k.U(wide + 10));
        var (first, end) = PanelLayout.RowsInView(c.ScreenY, row, entries.Count, c.WindowY, c.WindowY + c.WindowHeight);
        PanelHistoryEntry? jump = null;
        for (int i = first; i < end; i++)
        {
            var h = entries[i];
            float y = c.ScreenY + i * row, top = y + (row - line - under) / 2;
            k.Text(left, top, k.Fit(h.Name, GameTextStyle.UiControl, size, room), GameTextStyle.UiControl, size, h.Undone ? UiToken.Muted : UiToken.Ink);
            k.Text(left, top + line, HistoryWords(h, undone), GameTextStyle.UiControl, small, UiToken.Muted);
            if (SmallButton(ui, k, ChipLabel(h.Undone ? redo : undo, HistoryId(h.Id)), right - k.U(wide), y + (row - high) / 2, wide)) jump = h;
            k.Rule(left, right, y + row, UiToken.Divider, .35f);
        }
        PanelLayout.Block(ui, k, left, c.ScreenY, left + 1, c.ScreenY + entries.Count * row);
        if (jump is not null)
            Stage(new(jump.Undone ? "redo" : "undo", session.Temporary, Parameters: new Dictionary<string, string> { ["to"] = jump.Id.ToString(CultureInfo.InvariantCulture) }));
    }

    private readonly Dictionary<long, string> historyIds = [];
    private string HistoryId(long id)
    {
        if (historyIds.TryGetValue(id, out var kept)) return kept;
        if (historyIds.Count >= 1024) historyIds.Clear();
        return historyIds[id] = "jump." + id.ToString(CultureInfo.InvariantCulture);
    }

    // ---- how long ago ----

    private readonly Dictionary<(long Id, bool Undone), (long Minutes, int Words, string Text)> historyWords = [];

    /// <summary>"784 cells · 5 min ago", made again when the minute or the language changes.</summary>
    private string HistoryWords(PanelHistoryEntry h, string undone)
    {
        long minutes = h.At <= 0 ? -1 : Math.Max(0, (UnixNow() - h.At) / 60);
        if (historyWords.TryGetValue((h.Id, h.Undone), out var kept) && kept.Minutes == minutes && kept.Words == footerWords) return kept.Text;
        if (historyWords.Count >= 1024) historyWords.Clear();
        string text = ShaperLocale.Get("units.cells", h.Cells);
        if (Ago(minutes) is { } ago) text = ShaperLocale.Get("panel.history.line", text, ago);
        if (h.Undone) text = ShaperLocale.Get("panel.history.line", text, undone);
        historyWords[(h.Id, h.Undone)] = (minutes, footerWords, text);
        return text;
    }

    /// <summary>How long ago in words; null when it isn't known (an older server).</summary>
    internal static string? Ago(long minutes) => minutes switch
    {
        < 0 => null,
        0 => ShaperLocale.Get("panel.history.just_now"),
        < 60 => ShaperLocale.Get("panel.history.minutes_ago", minutes),
        < 48 * 60 => ShaperLocale.Get("panel.history.hours_ago", minutes / 60),
        _ => ShaperLocale.Get("panel.history.days_ago", minutes / (24 * 60)),
    };

    /// <summary>The time in Unix seconds (tests replace it).</summary>
    internal Func<long> UnixNow { get; init; } = () => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    // ---- Undo and Redo at once ----

    private bool previewAfterStep;

    /// <summary>The marked area looks different after an undo: what the tool showed there is previewed anew.</summary>
    private void PreviewAfterStep()
    {
        if (previewAfterStep) Changed();
        previewAfterStep = false;
    }

    /// <summary>Undoes or redoes the last change at once, without a preview: it only goes back to what was there, and the other one
    /// takes it back. While a change is being made it says so and does nothing.</summary>
    public bool StepHistory(string op) => StepHistory(new PanelDraft(op, session.Temporary));

    private bool StepHistory(PanelDraft step)
    {
        lock (gate)
        {
            if (disposed || !session.Connected || !session.Grant.CanUse) return false;
            if (started && Environment.CurrentManagedThreadId != clientThread) { incoming.Enqueue(() => StepHistory(step)); return true; }
            if (Job.Active || State.Phase == PreviewPhase.Applying)
            {
                SayStillMaking();
                return false;
            }
            previewAfterStep = HasPreview || debounce.Pending;
            Drop(); debounce.Cancel();
            placing = null;
            applyId = SendDraft(step, RequestFlags.None);
            if (applyId == 0) { TurnedDown(ShaperLocale.Get("panel.messages.no_server")); return false; }
            Job.Start(applyId);
            ForgetStep(); // its answer says anew what is stopped
            Message = ShaperLocale.Get("panel.messages.waiting");
            return true;
        }
    }
}
