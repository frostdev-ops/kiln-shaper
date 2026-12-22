using System.Globalization;
using Kiln;
using KilnShaper.Client;

namespace KilnShaper.Panel;

/// <summary>ui-feel: what makes the card and the picker clear and alive. The state of the tool (needs something, building,
/// ready, placing, done, turned down), the hover hint under the title (what clicking the hovered control will do),
/// the footer's message crossfading as it changes, the primary button's ready breath and its "why not yet", the card's and the picker's
/// opening and a job or variant change (a veil that fades and wipes away, the title sliding in), and the way into Plan
/// View. Visual only: every click is handled the frame it happens, never after an animation.</summary>
public sealed partial class ShaperPanel
{
    private readonly FeelOpening cardOpening = new(), flyoutOpening = new();
    private readonly UiTextMotion footerText = new(), aboutWords = new();
    private readonly UiItem[] footerButtons = new UiItem[8];
    private ShaperJob? feelJob;
    private JobVariant? feelVariant;
    private long bodyChangedAt;
    private string? hoverHint;
    private long hoverHintAt;

    // ---- the hover hint ----

    /// <summary>The hovered control says what clicking it will do (the line under the card's title shows it).</summary>
    /// <param name="tipped">A tip beside the control says it too, so it needs no room where the line has none.</param>
    private void Hint(string? text, bool tipped = false)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        hoverHint = text; hoverHintAt = Clock(); hoverHintTipped = tipped;
    }
    private bool hoverHintTipped;

    /// <summary>The hover hint, while a control is hovered (and a moment after, so moving between neighbours never
    /// flickers back to what the tool does); null otherwise.</summary>
    internal string? CurrentHint(long now) => hoverHint is not null && now - hoverHintAt <= FeelLook.HintHoldMs ? hoverHint : null;

    // ---- the state ----

    /// <summary>What the tool is doing now (host tests).</summary>
    internal PanelStatusKind Status() { lock (gate) return StatusFor(VariantOf(job) is { } v ? EnterLineFor(v).Ready : false, Clock()); }

    private PanelStatusKind StatusFor(bool lineReady, long now) => PanelStatus.Choose(Job.Active,
        // a pending automatic preview builds only once the tool has what it needs
        State.Phase == PreviewPhase.Loading || debounce.Pending && lineReady, State.Phase == PreviewPhase.Ready && !PreviewStale(),
        State.Phase == PreviewPhase.Ready && SiteApplyBlocked, lineReady, now,
        Signals.At(UiSignal.Applied), Signals.At(UiSignal.Refused), Signals.At(UiSignal.PreviewBuilding));

    // ---- the footer ----

    /// <summary>Why the button that makes the change can't be clicked yet (its hover and its hint).</summary>
    internal string ApplyWhy()
    {
        if (SiteApplyBlocked) return SitePreview?.Refusal is { Length: > 0 } refusal ? refusal : ShaperLocale.Get("site.panel.confirm_blocked");
        if (State.Phase == PreviewPhase.Loading) return ShaperLocale.Get("panel.feel.why.building");
        if (State.Phase == PreviewPhase.Ready && PreviewStale()) return ShaperLocale.Get("toasts.preview_not_ready");
        if (VariantOf(job) is { } v && EnterLineFor(v) is { Ready: false } line && line.Reason.Length > 0) return line.Reason;
        return ShaperLocale.Get("panel.feel.why.no_preview");
    }

    /// <summary>The primary button after it is drawn: a slow gold breath while the preview is ready to place (hovering it says
    /// what Enter will do); while it can't be clicked, hovering it says why (a tip and the line under the title).</summary>
    private void FeelPrimary(UiDraw ui, UiKit k, CardFooterLayout foot, bool toWorld, bool disabled)
    {
        int undo = Array.IndexOf(foot.Parts, FooterPart.Undo);
        if (undo >= 0 && session.Grant.HistoryEntries > 0 && Pointed(k, footerButtons[undo])) Hint(ShaperLocale.Get("panel.feel.hint.undo"));
        var it = footerButtons[0];
        if (foot.Parts[0] != FooterPart.First || it.Width <= 0) return;
        long now = Clock();
        if (!toWorld && !disabled)
        {
            FeelDraw.Glow(ui, it.MinX, it.MinY, it.MaxX, it.MaxY, .3f + .7f * ShaperUiMotion.Breathe(now, FeelLook.BreatheMs), Gold);
            if (Pointed(k, it) && VariantOf(job) is { } current && EnterLineFor(current) is { Ready: true } ready) Hint(ready.Text);
        }
        else if (disabled && FeelDraw.PointerIn(ui, it.MinX, it.MinY, it.MaxX, it.MaxY))
        {
            string why = ApplyWhy();
            Hint(why, tipped: true);
            var c = ui.Cursor;
            k.Tip(it.MinX, it.MinY - k.U(34), why, c.ScreenX + c.AvailWidth);
        }
    }

    private readonly Dictionary<string, long> slotShown = [];

    /// <summary>Whether the material slot <paramref name="id"/> now shows something else than it showed before (its pop);
    /// false the first time.</summary>
    private bool MaterialShown(string id, long shown)
    {
        bool changed = slotShown.TryGetValue(id, out var was) && was != shown;
        slotShown[id] = shown;
        return changed;
    }

    // ---- openings and changes ----

    /// <summary>At the start of the card's draw: notes an opening and a job or variant change (for the veil and the title's
    /// slide).</summary>
    private void FeelCardBegin(long now)
    {
        if (cardOpening.Drawn(now)) bodyChangedAt = Math.Max(1, now);
        var v = VariantOf(job);
        if (!ReferenceEquals(job, feelJob) || !ReferenceEquals(v, feelVariant))
        {
            feelJob = job; feelVariant = v;
            bodyChangedAt = Math.Max(1, now);
        }
    }

    /// <summary>How far the card body's change (or the card's opening) has come, 0 → 1.</summary>
    private float BodyEntered(long now) => PanelStatus.Entered(now, bodyChangedAt, cardOpening.OpenedAt == bodyChangedAt ? ShaperUiMotion.OpenMs : FeelLook.SlideMs);

    /// <summary>A panel-coloured veil over the current region that fades and wipes away from <paramref name="fromLeft"/>'s
    /// side as <paramref name="entered"/> goes 0 → 1: the region's content seems to fade and slide in.</summary>
    private static void Veil(UiDraw ui, UiKit k, float entered, bool fromLeft)
    {
        if (entered >= .999f) return;
        var c = ui.Cursor;
        float x0 = c.WindowX, y0 = c.WindowY, x1 = x0 + c.WindowWidth, y1 = y0 + c.WindowHeight;
        float a = FeelLook.VeilAlpha * (1 - entered), edge = (x1 - x0) * entered;
        var panel = k.TokenColor(UiToken.Panel);
        if (fromLeft)
        {
            ui.DrawRect(UiLayer.Window, x0, y0, x0 + edge, y1, FeelLook.Fade(panel, a * .55f));
            ui.DrawRect(UiLayer.Window, x0 + edge, y0, x1, y1, FeelLook.Fade(panel, a));
        }
        else
        {
            ui.DrawRect(UiLayer.Window, x1 - edge, y0, x1, y1, FeelLook.Fade(panel, a * .55f));
            ui.DrawRect(UiLayer.Window, x0, y0, x1 - edge, y1, FeelLook.Fade(panel, a));
        }
        float slide = k.U(FeelLook.BodySlideUnits) * (1 - entered);
        float lx = fromLeft ? x0 + edge + slide : x1 - edge - slide;
        if (lx > x0 && lx < x1) ui.DrawRect(UiLayer.Window, lx - k.U(1), y0, lx + k.U(1), y1, FeelLook.Fade(Gold, .35f * (1 - entered)));
    }

    /// <summary>A tile in the picker pops in after the picker opens, one after another (input is live at once).</summary>
    private float PickerTileEnter(int index, long now)
    {
        long start = flyoutOpening.OpenedAt + Math.Min(index, FeelLook.PickerStaggerTiles) * FeelLook.PickerStaggerMs;
        if (now - start >= FeelLook.PopMs) return 1;
        if (now <= start) return 0;
        return ShaperUiMotion.EaseOutBack((float)(now - start) / FeelLook.PopMs);
    }

    /// <summary>Whether the picker sits right of the card (it slides in from the card's side).</summary>
    private bool PickerRightOfCard(UiDraw ui) => cardDrawn is not { } c || ui.Cursor.WindowX >= c.X;

    // ---- Plan View's way in (Settings → Display) ----

    private void DrawPlanViewEntry(UiDraw ui, UiKit k, string label, float column)
    {
        if (PlanView.PlanViewClientFeature.For(session) is not { } plan) return;
        CardRows.Label(ui, k, label, over: false, column);
        string key = plan.Bindings.Current.Label(PlanView.PlanViewAction.Toggle);
        if (key.Length == 0) key = "—";
        bool on = plan.Enabled;
        if (CardRows.Button(ui, k, ChipLabel(on ? ShaperLocale.Get("panel.settings.plan_leave", key) : ShaperLocale.Get("panel.settings.plan_open", key), "settings.plan"), selected: on))
            incoming.Enqueue(() =>
            {
                // Plan View waits while the card is open: entering it hands the world back.
                if (plan.Toggle() && plan.Enabled) Close();
            });
        if (Pointed(k, ui.LastItem)) settingPointed = SettingNote.Plan;
    }
}
