using System.Globalization;
using Kiln;
using KilnShaper.Site;

namespace KilnShaper.Panel;

/// <summary>card-footer (owner 12-21): the card's footer fits its words. Its layout (<see cref="CardFooterLayout"/>) is made
/// before the body is drawn, from the buttons' labels, the message, the last hover hint, the card's width, the UI scale, the
/// text size and the language, and only when one of them changes: a steady footer measures and allocates nothing. The
/// region never scrolls.</summary>
public sealed partial class ShaperPanel
{
    private CardFooterLayout? footerLayout;
    private readonly KitFooterMeasure footerMeasure = new();
    private FooterLabels footerLabelsFor;
    private bool footerLabelsRead;
    private string footerApply = "", footerApplyShort = "", footerEsc = "", footerEscShort = "", footerUndo = "";
    private string? footerWordsProbe;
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

    /// <summary>The progress meter's height in UI units: Kiln's meter is measured the first time it is drawn (its label's line
    /// and padding); until then a button's height, or its line plus a frame's padding when that is taller (140 %).</summary>
    private float meterUnits = 49;
    private bool meterMeasured;

    /// <summary>footer-review: the guess for the meter before it is first drawn: its words' line plus a frame's padding, at
    /// least a button's height (Kiln's meter is a frame around one line of the current font).</summary>
    internal const float MeterPadUnits = 24;

    /// <summary>What the footer's labels depend on (they are read again only when this changes).</summary>
    private readonly record struct FooterLabels(bool Active, bool ToWorld, bool Compact, PanelBack Esc, SitePreviewState? Site, int Words);

    /// <summary>The footer's layout this frame, for a card <paramref name="width"/> pixels wide: the last one while nothing it
    /// depends on changed.</summary>
    internal CardFooterLayout FooterLayout(float width, float scale, float fontSize, float textScale, bool compact, IFooterMeasure measure,
        float kilnTextScale = 1)
    {
        lock (gate)
        {
            ReadFooterWords(Clock());
            bool active = Job.Active, toWorld = !HasPreview && armedTool is not null;
            var labels = new FooterLabels(active, toWorld, compact, active ? PanelBack.ClosePanel : BackStep(), active ? null : SitePreview, footerWords);
            if (!footerLabelsRead || labels != footerLabelsFor)
            {
                footerLabelsFor = labels;
                footerLabelsRead = true;
                ReadFooterLabels(labels);
            }
            var input = new FooterInput(width, scale, compact, active, footerApply, footerApplyShort,
                active ? null : footerEsc, active ? null : footerEscShort, active ? null : footerUndo, Message, active ? null : hoverHint,
                CardFooterLayout.TextSizeFor(compact, scale, textScale), fontSize, active ? MeterPixels(scale, fontSize) : 0, footerWords,
                kilnTextScale, measure.ButtonHeight(false));
            if (footerLayout is null || footerLayout.Input != input) footerLayout = CardFooterLayout.Build(input, measure);
            return footerLayout;
        }
    }

    /// <summary>The meter's height in pixels: as measured, or until then the guess (never shorter than the meter).</summary>
    private float MeterPixels(float scale, float fontSize) =>
        meterMeasured ? meterUnits * scale : Math.Max(meterUnits * scale, fontSize + MeterPadUnits * scale);

    /// <summary>A language or key change: the labels are read again (one text read a second, never per frame).</summary>
    private void ReadFooterWords(long now)
    {
        if (footerWordsEver && now - footerWordsAt < 1000 && now >= footerWordsAt) return;
        footerWordsEver = true;
        footerWordsAt = now;
        string probe = ShaperLocale.Get("panel.footer.undo") + "|" + ShaperLocale.Key("confirm") + "|" + ShaperLocale.Key("back") + "|" + ShaperLocale.Key("settings");
        if (probe == footerWordsProbe) return;
        footerWordsProbe = probe;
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
            footerApply = (l.Compact ? ShaperLocale.Get("panel.footer.world_short", ShaperLocale.Key("settings")) : ShaperLocale.Get("panel.footer.world", ShaperLocale.Key("settings"))) + "##footer.world";
            footerApplyShort = ShaperLocale.Get("panel.footer.world_short", ShaperLocale.Key("settings")) + "##footer.world";
        }
        else
        {
            footerApply = SiteFooterApplyLabel(l.Compact) + "##footer.apply";
            footerApplyShort = SiteFooterApplyLabel(true) + "##footer.apply";
        }
        footerEsc = (l.Compact ? ShaperLocale.Get("panel.footer.back_short", ShaperLocale.Key("back")) : PanelEscape.Label(l.Esc)) + "##footer.esc";
        footerEscShort = ShaperLocale.Get("panel.footer.back_short", ShaperLocale.Key("back")) + "##footer.esc";
        footerUndo = ShaperLocale.Get("panel.footer.undo") + "##footer.undo";
    }

    /// <summary>Draws the footer region at the cursor: <paramref name="height"/> pixels tall (what the body left it), with the
    /// layout's padding and spacing, no scrollbar and no wheel scrolling.</summary>
    private void DrawFooterRegion(UiDraw ui, UiKit k, CardFooterLayout foot, float width, float height, long now)
    {
        using (ui.PushVar(UiStyleVar.WindowPadding, k.U(CardFooterLayout.PadXUnits), k.U(CardFooterLayout.PadYUnits)))
        using (ui.PushVar(UiStyleVar.ItemSpacing, k.U(CardFooterLayout.SpacingXUnits), k.U(CardFooterLayout.SpacingYUnits)))
        {
            // footer-review: the body keeps its floor, so a footer that can't get all it asks (a tiny or player-shrunk card, a very
            // long refusal) scrolls as a last resort instead of cutting its words
            bool squeezed = !foot.FitsIn(height);
            bool begun = PanelLayout.BeginFixed(ui, "##shaper.card.footer", width, height, scroll: squeezed);
            if (begun)
            {
                DrawFooter(ui, k, foot, now, squeezed);
                Veil(ui, kit, cardOpening.Progress(now, Client.ShaperUiMotion.OpenMs), fromLeft: true);
            }
            PanelLayout.EndFixed(ui, begun);
        }
    }

    /// <summary>Make change, the Esc button (it says what Esc does next and does it) and Undo, in rows laid out before
    /// (<see cref="CardFooterLayout"/>), then the message or the hover hint; a job's Cancel, progress and message while one
    /// runs.</summary>
    private void DrawFooter(UiDraw ui, UiKit k, CardFooterLayout foot, long now, bool squeezed = false)
    {
        var buttons = foot.Buttons;
        if (Job.Active)
        {
            if (buttons.Length > 0) buttons[0] = buttons[0] with { Disabled = !Job.CanCancel };
            if (PanelButtonRow.Draw(ui, k, buttons, foot.Fitted, foot.Breaks) == 0) CancelJob();
            ui.NextItemWidth(-1);                                            // the meter and its words stay inside the footer
            ui.Meter("##shaper.progress", Job.Fraction, ShaperLocale.Get("panel.footer.progress", Job.Text, Job.Fraction.ToString("P0", CultureInfo.CurrentCulture)));
            var meter = ui.LastItem;
            float units = (meter.MaxY - meter.MinY) / Math.Max(.01f, k.Scale);
            if (float.IsFinite(units) && units > 1 && (!meterMeasured || Math.Abs(units - meterUnits) > .25f)) { meterUnits = units; meterMeasured = true; }
            DrawFooterLine(ui, k, foot, now, null, squeezed);
            return;
        }
        bool toWorld = !HasPreview && armedTool is not null;
        bool applyDisabled = !toWorld && (State.Phase != PreviewPhase.Ready || SiteApplyBlocked);
        if (buttons.Length > 0) buttons[0] = buttons[0] with { Disabled = applyDisabled };
        Array.Clear(footerButtons);
        int clicked = PanelButtonRow.Draw(ui, k, buttons, foot.Fitted, foot.Breaks, footerButtons);
        FeelPrimary(ui, k, toWorld, applyDisabled);
        switch (clicked)
        {
            case 0: if (toWorld) Close(); else Apply(); break;
            case 1: Back(); break;
            case 2: Stage(new("undo", session.Temporary)); break;
        }
        DrawFooterLine(ui, k, foot, now, CurrentHint(now), squeezed);
    }

    /// <summary>The footer's line: the hover hint while a control is hovered, else the message, crossfading between them.
    /// Drawn at the layout's wrap width and text size (as it was measured); its block is the layout's line height. Squeezed
    /// (the region scrolls, so its scrollbar may take some width): wrapped inside what is left and measured as drawn.</summary>
    private void DrawFooterLine(UiDraw ui, UiKit k, CardFooterLayout foot, long now, string? hint, bool squeezed = false)
    {
        string shown = hint ?? Message ?? "";
        var c = ui.Cursor;
        float x = c.ScreenX, y = c.ScreenY, wrap = foot.Wrap, size = foot.Input.TextSize, block = foot.LineHeight;
        if (squeezed)
        {
            wrap = Math.Max(1, Math.Min(wrap, c.AvailWidth - k.U(2)));
            if (shown.Length > 0) block = Math.Max(block, ui.MeasureText(shown, size, wrap).Height);
        }
        var ink = foot.Input.Compact && hint is null ? k.TokenColor(UiToken.Sub) : k.TokenColor(UiToken.Ink);
        foreach (var layer in footerText.Sample(shown, now))
        {
            if (layer.Text.Length == 0) continue;
            var color = layer.Text == hoverHint ? Cream : ink;
            ui.DrawText(UiLayer.Window, x, y, layer.Text, FeelLook.Fade(color, layer.Alpha), size, wrap);
        }
        PanelLayout.ClaimAt(ui, k, x, y, wrap, block);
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

        public float ButtonUnits(string label, bool compact) => PanelLayout.ButtonUnits(k!, label, compact);
        public float ButtonHeight(bool compact) => k!.ButtonHeight(compact);
        public float TextHeight(string text, float size, float wrap) => ui!.MeasureText(text, size, wrap).Height;
    }
}
