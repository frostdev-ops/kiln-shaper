using System.Globalization;
using Kiln;
using KilnShaper.Protocol;
using KilnShaper.Site;

namespace KilnShaper.Panel;

/// <summary>card-footer (owner 12-21): the card's footer fits its words. Its layout (<see cref="CardFooterLayout"/>) is made
/// before the body is drawn, from the buttons' labels, the message, the card's width, the UI scale, the text size and the
/// language, and only when one of them changes: a steady footer measures and allocates nothing. The region never scrolls.</summary>
public sealed partial class ShaperPanel
{
    private CardFooterLayout? footerLayout;
    private readonly KitFooterMeasure footerMeasure = new();
    private FooterLabels footerLabelsFor;
    private bool footerLabelsRead;
    private string footerApply = "", footerApplyShort = "", footerEsc = "", footerEscShort = "";
    private string? footerUndo, footerRedo;
    private string? footerWordsProbe;
    private Client.ShortcutMap? footerKeys;
    private int footerWords;
    private long footerWordsAt;
    private bool footerWordsEver;

    /// <summary>The material picker's hovered tile last frame: its name line is measured before the grid is drawn.</summary>
    private MaterialChoice? flyoutHovered;
    private bool flyoutHoveredWater, flyoutHoveredAir;

    /// <summary>footer-review (Echo D. Void, 12-21): the Water and Air tiles' names for their tips, read again only when the
    /// panel's words change (<see cref="footerWords"/>), so a hovered tile allocates nothing.</summary>
    private (string Water, string Air) pickerNames = ("", "");
    private int pickerNamesWords = -1;

    internal (string Water, string Air) PickerTileNames()
    {
        lock (gate)
        {
            if (pickerNamesWords != footerWords)
            {
                pickerNames = (WaterName, AirName);
                pickerNamesWords = footerWords;
            }
            return pickerNames;
        }
    }

    /// <summary>A picker tile's tip: the material's name, the same string the line under the grid shows for it (Water and
    /// Air: their cached names).</summary>
    internal static string PickerTileTip(MaterialChoice? choice, bool water, bool air, (string Water, string Air) names) =>
        air ? names.Air : water ? names.Water : choice?.Name ?? "";

    /// <summary>What the footer's labels depend on (they are read again only when this changes).</summary>
    private readonly record struct FooterLabels(bool Active, bool ToWorld, bool Copy, bool History, PanelBack Esc, SitePreviewState? Site, string? Make, int Words);

    /// <summary>The footer's layout this frame, for a card <paramref name="width"/> pixels wide: the last one while nothing it
    /// depends on changed.</summary>
    /// <param name="room">The most the footer can get in pixels (0: any height).</param>
    /// <param name="tokens">Kiln's look revision (its theme and Text size).</param>
    internal CardFooterLayout FooterLayout(float width, float scale, float textScale, IFooterMeasure measure, float room = 0, uint tokens = 0)
    {
        lock (gate)
        {
            ReadFooterWords(Clock());
            bool active = Job.Active;
            string? line = FootLine();
            var page = PageRow();
            var labels = new FooterLabels(active, FooterToWorld(), CopiesNow(), job?.Id == "history", active ? PanelBack.ClosePanel : BackStep(), active ? null : SitePreview, active ? null : hand?.Make, footerWords);
            if (!footerLabelsRead || labels != footerLabelsFor)
            {
                footerLabelsFor = labels;
                footerLabelsRead = true;
                ReadFooterLabels(labels);
            }
            // where the first button goes back to the world and Esc would do just that, one of them is enough
            bool esc = !active && !(labels.ToWorld && labels.Esc == PanelBack.ClosePanel && page is not { Leads: true });
            var input = new FooterInput(width, scale, active, footerApply, footerApplyShort, esc ? footerEsc : null, esc ? footerEscShort : null,
                active ? null : footerUndo, line, footerWords, textScale, room, tokens, page, active ? null : footerRedo);
            if (footerLayout is null || footerLayout.Input != input) footerLayout = CardFooterLayout.Build(input, measure);
            return footerLayout;
        }
    }

    /// <summary>A language or key change: the labels are read again (one text read a second, never per frame).</summary>
    private void ReadFooterWords(long now)
    {
        if (footerWordsEver && now - footerWordsAt < 1000 && now >= footerWordsAt) return;
        footerWordsEver = true;
        footerWordsAt = now;
        string probe = ShaperLocale.Get("panel.footer.undo") + "|" + ShaperLocale.Key("confirm") + "|" + ShaperLocale.Key("back") + "|" + ShaperLocale.Key("settings");
        if (probe == footerWordsProbe && ReferenceEquals(Shortcuts, footerKeys)) return;
        footerWordsProbe = probe;
        footerKeys = Shortcuts; // a new map when any key changed
        footerWords++;
    }

    private void ReadFooterLabels(FooterLabels l)
    {
        if (l.Active)
        {
            footerApply = footerApplyShort = ShaperLocale.Get("panel.footer.cancel") + "##shaper.cancel";
            return;
        }
        if (l.ToWorld)
        {
            footerApply = ShaperLocale.Get("panel.footer.world", ShaperLocale.Key("settings")) + "##footer.world";
            footerApplyShort = ShaperLocale.Get("panel.footer.world_short", ShaperLocale.Key("settings")) + "##footer.world";
        }
        else if (l.Copy) footerApply = footerApplyShort = ShaperLocale.Get("panel.footer.make", ShaperLocale.Get("hand.make.copy"), ShaperLocale.Key("confirm")) + "##footer.apply";
        else
        {
            footerApply = SiteFooterApplyLabel(false) + "##footer.apply";
            footerApplyShort = SiteFooterApplyLabel(true) + "##footer.apply";
        }
        footerEsc = PanelEscape.Label(l.Esc) + "##footer.esc";
        footerEscShort = PanelEscape.ShortLabel(l.Esc) + "##footer.esc";
        // the History card has them both; while it shows what "Undo back to here" would do, its first button does that
        footerUndo = l.History && !l.ToWorld ? null : ShaperLocale.Get("panel.footer.undo") + "##footer.undo";
        footerRedo = l.History && l.ToWorld ? ShaperLocale.Get("panel.history.redo") + "##footer.redo" : null;
    }

    /// <summary>Draws the footer region at the cursor: <paramref name="height"/> pixels tall (what the body left it), no scrollbar
    /// and no wheel scrolling. <paramref name="grows"/>: the card takes the height the footer asks on its next frame, so this
    /// one doesn't scroll for it.</summary>
    private void DrawFooterRegion(UiDraw ui, UiKit k, CardFooterLayout foot, float width, float height, long now, bool grows = false)
    {
        // footer-review: a footer that can't get all it asks (a tiny or player-shrunk card, a very long refusal) scrolls as a
        // last resort instead of cutting its words
        bool squeezed = !grows && !foot.FitsIn(height);
        bool begun = PanelLayout.BeginCardRegion(ui, k, "##shaper.card.footer", width, height, CardFooterLayout.PadUnits, 0, PanelLayout.FixedWindow(squeezed));
        if (begun)
        {
            DrawFooter(ui, k, foot, now, squeezed);
            Veil(ui, kit, cardOpening.Progress(now, Client.ShaperUiMotion.OpenMs), fromLeft: true);
        }
        ui.EndChild();
    }

    /// <summary>The footer's Cancel. It stands where the button that made the change was: the second half of a double click on that one
    /// cancels nothing.</summary>
    internal void CancelClicked() { if (Clock() - madeAt >= SeenMs) CancelJob(); }

    /// <summary>The rule and the status line, then one row: the button that makes the change or the page's own, the Esc button (it says what Esc
    /// does next and does it), Undo and, on the History card, Redo; a job's Cancel and progress while one runs. Everything sits where
    /// <see cref="CardFooterLayout"/> put it.</summary>
    private void DrawFooter(UiDraw ui, UiKit k, CardFooterLayout foot, long now, bool squeezed = false)
    {
        var c = ui.Cursor;
        float x = c.ScreenX, top = c.ScreenY;
        k.Rect(x, top, x + c.AvailWidth, top + Math.Max(1, k.U(1)), k.TokenColor(UiToken.Edge));
        PanelLayout.MoveTo(k, x, top + foot.LineTop);
        DrawFooterLine(ui, k, foot, now, squeezed);
        // a squeezed line may be taller than laid out: the buttons go under it
        float buttonsTop = squeezed ? Math.Max(top + foot.ButtonsTop, ui.LastItem.MaxY + k.U(CardFooterLayout.GapUnits)) : top + foot.ButtonsTop;
        PanelLayout.MoveTo(k, x, buttonsTop);
        var buttons = foot.Buttons;
        if (Job.Active)
        {
            if (buttons.Length > 0) buttons[0] = buttons[0] with { Disabled = !Job.CanCancel };
            int hit;
            using (ui.TokenOverride(FooterButtons(k, foot))) hit = PanelButtonRow.Draw(ui, k, buttons, foot.Fitted, foot.Breaks);
            DrawFooterMeter(ui, k, foot, x + k.U(foot.Meter.X), buttonsTop);
            if (hit == 0) CancelClicked();
            return;
        }
        bool toWorld = FooterToWorld(), copy = CopiesNow();
        bool applyDisabled = !toWorld && !copy && (State.Phase != PreviewPhase.Ready || SiteApplyBlocked);
        int own = Array.IndexOf(foot.Parts, FooterPart.Page);
        for (int i = 0; i < buttons.Length; i++)
            buttons[i] = buttons[i] with { Disabled = foot.Parts[i] switch
            {
                FooterPart.First => applyDisabled, FooterPart.Page => PageWhy(foot, i - own) is not null, FooterPart.Redo => !AnyUndone(History.Entries), _ => false,
            } };
        Array.Clear(footerButtons);
        int clicked;
        using (ui.TokenOverride(FooterButtons(k, foot))) clicked = PanelButtonRow.Draw(ui, k, buttons, foot.Fitted, foot.Breaks, footerButtons);
        FeelPrimary(ui, k, foot, toWorld, applyDisabled);
        if (own >= 0) TipPageButtons(ui, k, foot, own);
        if (clicked >= 0) FooterClicked(foot, clicked);
    }

    /// <summary>What a click on a button of the footer does.</summary>
    internal void FooterClicked(CardFooterLayout foot, int button)
    {
        switch (foot.Parts[button])
        {
            case FooterPart.First: if (FooterToWorld()) Close(); else if (Clock() - pagePressedAt >= SeenMs) Confirm(); break;
            case FooterPart.Page: PressPage(foot, button - Array.IndexOf(foot.Parts, FooterPart.Page)); break;
            case FooterPart.Esc: Back(); break;
            case FooterPart.Undo: StepHistory("undo"); break;
            case FooterPart.Redo: StepHistory("redo"); break;
        }
    }

    /// <summary>Nothing on this card can be made now, so its first button goes back to the world: a tool that is used out there, the
    /// Area and History cards, which make nothing, and a card without a tool. An area tool keeps its own verb, greyed until its
    /// preview is ready.</summary>
    internal bool FooterToWorld()
    {
        lock (gate)
        {
            if (Job.Active || HasPreview || CopiesNow()) return false;
            return armedTool is not null || job is null || job.Id is "area" or "history" || VariantOf(job) is not { } v || KindOf(v) != JobKind.Area;
        }
    }

    /// <summary>Copy is the one tool that needs no preview: with an area marked its button (and Enter) copies it.</summary>
    private bool CopiesNow() => !Job.Active && !HasPreview && armedTool is null && VariantOf(job) is { Op: "copy" } && session.Selection.Selection is not null;

    /// <summary>Enter on the card, and its first button: makes what is previewed, or copies.</summary>
    internal void Confirm()
    {
        lock (gate)
        {
            if (disposed) return;
            if (CopiesNow()) RunAction(VariantOf(job)!, keepArea: true);
            else Apply();
        }
    }

    // ---- the line while a preview shows ----

    /// <summary>What a preview's answer said it would change.</summary>
    /// <param name="Said">The server's own words, whose sentences after the first are what the player should know before Enter.</param>
    private readonly record struct ReadyFacts(long Cells, long Objects, string Said);
    private ReadyFacts readyFacts;

    private void NoteReady(ShaperResult r) => readyFacts = new(r.Data.GetLong("cells"), r.Data.GetLong("props"), ChestWords(r.Text, r.Data));

    /// <summary>"784 cells. Nothing is made yet." and, after it, what stays or stands outside a base.</summary>
    private string ReadyLine()
    {
        string counted = ReadyLine(readyFacts.Cells, readyFacts.Objects) ?? ShaperLocale.Get("panel.messages.preview_ready", ShaperLocale.Key("confirm"), ShaperLocale.Key("back"));
        return counted + AfterFirstSentence(readyFacts.Said);
    }

    /// <summary>The counts and that nothing is made yet; null without a count.</summary>
    internal static string? ReadyLine(long cells, long objects)
    {
        string? counted = cells <= 0 ? null : cells == 1 ? ShaperLocale.Get("ops.kernel.counts.cells_one", cells) : ShaperLocale.Get("ops.kernel.counts.cells_other", cells);
        string? things = objects <= 0 ? null : objects == 1 ? ShaperLocale.Get("ops.objects.count_one", objects) : ShaperLocale.Get("ops.objects.count_other", objects);
        string? all = counted is null ? things : things is null ? counted : ShaperLocale.Get("panel.footer.ready_both", counted, things);
        return all is null ? null : ShaperLocale.Get("panel.footer.ready", all);
    }

    /// <summary>Everything after a text's first sentence, starting with a space; empty when there is only one.</summary>
    internal static string AfterFirstSentence(string text)
    {
        int end = text.IndexOf(". ", StringComparison.Ordinal);
        return end < 0 ? "" : text[(end + 1)..].TrimEnd();
    }

    // The footer's buttons are Kiln's own stone buttons at a height and text size of this card's: made again only when those
    // or Kiln's look change.
    private (UiTokenOverride Tokens, uint Revision, float Text, float Height, float Kiln)? footerTokens;
    private UiTokenOverride FooterButtons(UiKit k, CardFooterLayout foot)
    {
        var tokens = k.Tokens;
        float kiln = Client.ShaperTextScale.KilnOf(k);
        if (footerTokens is { } kept && kept.Revision == tokens.Revision && kept.Text == foot.ButtonText && kept.Height == foot.ButtonHeight && kept.Kiln == kiln)
            return kept.Tokens;
        var made = new UiTokenOverride()
            .SetMetric(UiMetric.ButtonHeight, foot.ButtonHeight)
            // Kiln multiplies a type's own size by its Text size
            .SetType(GameTextStyle.UiButton, tokens.TypeOf(GameTextStyle.UiButton) with { Size = foot.ButtonText / kiln });
        footerTokens = (made, tokens.Revision, foot.ButtonText, foot.ButtonHeight, kiln);
        return made;
    }

    private (string Text, int Percent, float Width, float Size, string Shown)? meterWords;

    /// <summary>A running job's meter beside Cancel, as tall as it: what it does and how far it is, or only how far where the words
    /// don't fit.</summary>
    private void DrawFooterMeter(UiDraw ui, UiKit k, CardFooterLayout foot, float x, float y)
    {
        float w = k.U(foot.Meter.Width), h = k.U(foot.ButtonHeight), size = foot.ButtonText, done = Math.Clamp(Job.Fraction, 0, 1);
        k.Rect(x, y, x + w, y + h, k.TokenColor(UiToken.Hover));
        k.Rect(x, y, x + w * done, y + h, FeelLook.Fade(Gold, .38f));
        k.Rect(x, y, x + w, y + h, k.TokenColor(UiToken.Edge), Math.Max(1, k.U(1)));
        int percent = (int)MathF.Round(done * 100);
        if (meterWords is not { } kept || kept.Text != Job.Text || kept.Percent != percent || kept.Width != w || kept.Size != size)
        {
            string share = done.ToString("P0", CultureInfo.CurrentCulture), whole = ShaperLocale.Get("panel.footer.progress", Job.Text, share);
            bool fits = k.Measure(whole, GameTextStyle.UiControl, size).Width <= w - k.U(16);
            meterWords = kept = (Job.Text, percent, w, size, fits ? whole : share);
        }
        k.Text(x + w / 2, y + (h - k.LineHeight(GameTextStyle.UiControl, size)) / 2, kept.Shown, GameTextStyle.UiControl, size, null, TextAlign.Center);
        PanelLayout.ClaimAt(ui, k, x, y, w, h);
    }

    /// <summary>The footer's line: the panel's message, crossfading as it changes. Drawn at the layout's wrap width and text size (as
    /// it was measured); its block is the layout's line height. Squeezed (the region scrolls, so its scrollbar may take some
    /// width): wrapped inside what is left and measured as drawn.</summary>
    private void DrawFooterLine(UiDraw ui, UiKit k, CardFooterLayout foot, long now, bool squeezed)
    {
        string shown = foot.Input.Message ?? "";
        var c = ui.Cursor;
        var (wrap, block) = squeezed ? foot.SqueezedLine(shown, c.AvailWidth, footerMeasure.For(ui, k)) : (foot.Wrap, foot.LineHeight);
        DrawFading(ui, footerText, shown, now, c.ScreenX, c.ScreenY, k.TokenColor(UiToken.Ink), foot.TextSize, wrap);
        PanelLayout.ClaimAt(ui, k, c.ScreenX, c.ScreenY, wrap, block);
    }

    /// <summary>A line whose words crossfade when they change.</summary>
    private static void DrawFading(UiDraw ui, Client.UiTextMotion motion, string shown, long now, float x, float y, Color ink, float size, float wrap)
    {
        foreach (var layer in motion.Sample(shown, now))
            if (layer.Text.Length > 0) ui.DrawText(UiLayer.Window, x, y, layer.Text, FeelLook.Fade(ink, layer.Alpha), size, wrap);
    }

    /// <summary>The footer layout's measure: Kiln's kit and window this frame (set before each use; nothing is kept).</summary>
    private sealed class KitFooterMeasure : IFooterMeasure
    {
        private UiDraw? ui;
        private UiKit? k;

        public KitFooterMeasure For(UiDraw draw, UiKit kit)
        {
            ui = draw; k = kit;
            return this;
        }

        public float ButtonText(string label, float size)
        {
            int id = label.IndexOf("##", StringComparison.Ordinal);
            return k!.Measure(id >= 0 ? label[..id] : label, GameTextStyle.UiButton, size).Width / Math.Max(.01f, k.Scale);
        }
        public float TextHeight(string text, float size, float wrap) => ui!.MeasureText(text, size, wrap).Height;
    }
}
