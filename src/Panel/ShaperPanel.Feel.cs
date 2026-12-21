using System.Globalization;
using Kiln;
using KilnShaper.Client;

namespace KilnShaper.Panel;

/// <summary>ui-feel: what makes the card and the picker clear and alive. The context strip's status chip (needs something,
/// building, ready, placing, done, turned down), the footer's hover hint (what clicking the hovered control will do) and
/// its crossfade with the message, the primary button's ready breath and its "why not yet", the card's and the picker's
/// opening and a job or variant change (a veil that fades and wipes away, the title sliding in), and the way into Plan
/// View. Visual only: every click is handled the frame it happens, never after an animation.</summary>
public sealed partial class ShaperPanel
{
    private readonly FeelOpening cardOpening = new(), flyoutOpening = new();
    private readonly UiTextMotion footerText = new();
    private readonly UiItem[] footerButtons = new UiItem[3];
    private ShaperJob? feelJob;
    private JobVariant? feelVariant;
    private long bodyChangedAt;
    private string? hoverHint;
    private long hoverHintAt;

    // ---- the hover hint ----

    /// <summary>The hovered control says what clicking it will do (the footer shows it in place of the message).</summary>
    private void Hint(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        hoverHint = text; hoverHintAt = Clock();
    }

    /// <summary>The hover hint, while a control is hovered (and a moment after, so moving between neighbours never
    /// flickers back to the message); null otherwise.</summary>
    internal string? CurrentHint(long now) => hoverHint is not null && now - hoverHintAt <= FeelLook.HintHoldMs ? hoverHint : null;

    /// <summary>What clicking a variant tile does: its name and what it changes (the Fill tiles say it in words), or why it
    /// can't be used.</summary>
    internal static string VariantHint(JobVariant v, string? why)
    {
        if (why is not null) return ShaperLocale.Get("panel.feel.hint.variant", v.Label, why);
        if (AreaTileShape(v) is { } shape) return ShaperLocale.Get("panel.feel.hint.variant", v.Label, Selections.AreaGuide.Short(shape));
        return AboutOps.Contains(v.Op) && v.Group != "area"
            ? ShaperLocale.Get("panel.feel.hint.variant", v.Label, ShaperLocale.Get("panel.feel.about." + v.Op)) // text-keys: panel.feel.about.*
            : ShaperLocale.Get("panel.feel.hint.use", v.Label);
    }

    private static readonly HashSet<string> AboutOps =
        ["set", "replace", "walls", "floor", "ceiling", "outline", "hollow", "overlay", "tapestry", "excavate", "clearcube", "drain", "path"];

    // ---- the status chip ----

    /// <summary>The status chip's state now (host tests).</summary>
    internal PanelStatusKind Status() { lock (gate) return StatusFor(VariantOf(job) is { } v ? EnterLineFor(v).Ready : false, Clock()); }

    private PanelStatusKind StatusFor(bool lineReady, long now) => PanelStatus.Choose(Job.Active,
        // a pending automatic preview builds only once the tool has what it needs
        State.Phase == PreviewPhase.Loading || debounce.Pending && lineReady, State.Phase == PreviewPhase.Ready && !PreviewStale(),
        State.Phase == PreviewPhase.Ready && SiteApplyBlocked, lineReady, now,
        Signals.At(UiSignal.Applied), Signals.At(UiSignal.Refused), Signals.At(UiSignal.PreviewBuilding));

    // The chip's last words: formatted again only when the state or the share done changes (and twice a second, for a
    // rebound key or a new language), not every frame.
    private (PanelStatusKind Kind, int Percent, long At, string? Text) statusWords;

    /// <summary>The chip's words for <paramref name="kind"/>.</summary>
    private string StatusText(PanelStatusKind kind, long now)
    {
        int percent = kind == PanelStatusKind.Applying ? (int)MathF.Round(Math.Clamp(Job.Fraction, 0, 1) * 100) : -1;
        if (statusWords is { Text: { } shown } w && w.Kind == kind && w.Percent == percent && now - w.At is >= 0 and < 500) return shown;
        string text = StatusWords(kind);
        statusWords = (kind, percent, now, text);
        return text;
    }

    private string StatusWords(PanelStatusKind kind) => kind switch
    {
        PanelStatusKind.Needs => ShaperLocale.Get("panel.feel.status.needs"),
        PanelStatusKind.Building => ShaperLocale.Get("panel.feel.status.building"),
        PanelStatusKind.Ready => ShaperLocale.Get("panel.feel.status.ready", ShaperLocale.Key("confirm")),
        PanelStatusKind.Applying => ShaperLocale.Get("panel.feel.status.applying", Job.Fraction.ToString("P0", CultureInfo.CurrentCulture)),
        PanelStatusKind.Done => ShaperLocale.Get("panel.feel.status.done"),
        PanelStatusKind.Refused => ShaperLocale.Get("panel.feel.status.refused"),
        _ => "",
    };

    /// <summary>The chip in the context strip: a dot, spinner, check or cross and the state's words in its colour; ready
    /// breathes gold, done flashes green, a refusal flashes warm and shakes.</summary>
    private void DrawStatusChip(UiDraw ui, UiKit k, bool lineReady)
    {
        long now = Clock();
        var kind = StatusFor(lineReady, now);
        if (kind == PanelStatusKind.None) return;
        var (tone, ink) = kind switch
        {
            PanelStatusKind.Needs => (Muted, UiToken.Muted),
            PanelStatusKind.Building => (Cream, UiToken.Sub),
            PanelStatusKind.Ready => (Gold, UiToken.Gold),
            PanelStatusKind.Applying => (Gold, UiToken.Ink),
            PanelStatusKind.Done => (Good, UiToken.Ok),
            _ => (Warm, UiToken.Bad),
        };
        long flashAt = kind == PanelStatusKind.Done ? Signals.At(UiSignal.Applied) : kind == PanelStatusKind.Refused ? Signals.At(UiSignal.Refused) : 0;
        float flash = ShaperUiMotion.Pulse(now, flashAt, ShaperUiMotion.PulseMs * 2);
        float breathe = kind == PanelStatusKind.Ready ? ShaperUiMotion.Breathe(now, FeelLook.BreatheMs) : 0;
        var c = ui.Cursor;
        float size = Sz(k, 14), left = c.ScreenX, y = c.ScreenY, h = k.U(26) * Client.ShaperTextScale.Grow(k), icon = k.U(16), pad = k.U(10);
        float x = left + k.U(1) + (kind == PanelStatusKind.Refused ? k.U(PanelStatus.Shake(now, flashAt)) : 0);
        string text = k.Fit(StatusText(kind, now), GameTextStyle.UiSecondary, size, Math.Max(1, c.AvailWidth - icon - pad * 3));
        float x1 = x + pad + icon + k.U(8) + k.Measure(text, GameTextStyle.UiSecondary, size).Width + pad;
        if (kind == PanelStatusKind.Ready) FeelDraw.Glow(ui, x, y, x1, y + h, .35f + .65f * breathe, Gold);
        ui.DrawRect(UiLayer.Window, x, y, x1, y + h, FeelLook.Fade(tone, .14f + .3f * flash + .1f * breathe), h / 2);
        if (kind == PanelStatusKind.Applying)
            ui.DrawRect(UiLayer.Window, x, y, x + (x1 - x) * Math.Clamp(Job.Fraction, 0, 1), y + h, FeelLook.Fade(tone, .28f), h / 2);
        ui.DrawRect(UiLayer.Window, x, y, x1, y + h, FeelLook.Fade(tone, .55f + .45f * Math.Max(flash, breathe)), h / 2, Math.Max(1, k.U(1.5f)));
        float ix = x + pad + icon / 2, iy = y + h / 2;
        switch (kind)
        {
            case PanelStatusKind.Needs:
                ui.DrawRect(UiLayer.Window, ix - icon * .3f, iy - icon * .3f, ix + icon * .3f, iy + icon * .3f, tone, icon * .3f, Math.Max(1, k.U(1.5f)));
                break;
            case PanelStatusKind.Building or PanelStatusKind.Applying:
                FeelDraw.Spinner(ui, ix, iy, icon * .42f, now, tone);
                break;
            case PanelStatusKind.Ready:
                FeelDraw.Disc(ui, ix, iy, icon * (.26f + .08f * breathe), Gold);
                break;
            case PanelStatusKind.Done:
                FeelDraw.Disc(ui, ix, iy, icon / 2, Good);
                FeelDraw.Check(ui, ix, iy, icon * .64f, Math.Max(1, k.U(2)), DarkInk);
                break;
            default:
                FeelDraw.Disc(ui, ix, iy, icon / 2, Warm);
                FeelDraw.Cross(ui, ix, iy, icon * .7f, Math.Max(1, k.U(2)), DarkInk);
                break;
        }
        k.Text(ix + icon / 2 + k.U(8), y + (h - k.LineHeight(GameTextStyle.UiSecondary, size)) / 2 + k.U(1), text, GameTextStyle.UiSecondary, size, ink);
        PanelLayout.Block(ui, k, left, y, Math.Max(left + 1, x1), y + h + k.U(4));
    }

    // ---- the footer ----

    /// <summary>Why Make change can't be clicked yet (its hover and its hint).</summary>
    internal string ApplyWhy()
    {
        if (SiteApplyBlocked) return SitePreview?.Refusal is { Length: > 0 } refusal ? refusal : ShaperLocale.Get("site.panel.confirm_blocked");
        if (State.Phase == PreviewPhase.Loading) return ShaperLocale.Get("panel.feel.why.building");
        if (State.Phase == PreviewPhase.Ready && PreviewStale()) return ShaperLocale.Get("toasts.preview_not_ready");
        if (VariantOf(job) is { } v && EnterLineFor(v) is { Ready: false } line && line.Reason.Length > 0) return line.Reason;
        return ShaperLocale.Get("panel.feel.why.no_preview");
    }

    /// <summary>The primary button after it is drawn: a slow gold breath while the preview is ready to place (hovering it says
    /// what Enter will do); while it can't be clicked, hovering it says why (a tip and the footer's hint).</summary>
    private void FeelPrimary(UiDraw ui, UiKit k, bool toWorld, bool disabled)
    {
        var it = footerButtons[0];
        if (it.Width <= 0) return;
        long now = Clock();
        if (!toWorld && !disabled)
        {
            FeelDraw.Glow(ui, it.MinX, it.MinY, it.MaxX, it.MaxY, .3f + .7f * ShaperUiMotion.Breathe(now, FeelLook.BreatheMs), Gold);
            if (it.Hovered && VariantOf(job) is { } current && EnterLineFor(current) is { Ready: true } ready) Hint(ready.Text);
        }
        else if (disabled && FeelDraw.PointerIn(ui, it.MinX, it.MinY, it.MaxX, it.MaxY))
        {
            string why = ApplyWhy();
            Hint(why);
            var c = ui.Cursor;
            k.Tip(it.MinX, it.MinY - k.U(34), why, c.ScreenX + c.AvailWidth);
        }
        if (footerButtons[2].Hovered) Hint(ShaperLocale.Get("panel.feel.hint.undo"));
    }

    /// <summary>The footer's line: the hover hint while a control is hovered, else the message, crossfading between them.
    /// Drawn wrapped in the region's width; its block holds the tallest line showing.</summary>
    private void DrawFooterLine(UiDraw ui, UiKit k)
    {
        long now = Clock();
        string? hint = CurrentHint(now);
        string shown = hint ?? Message ?? "";
        var c = ui.Cursor;
        float x = c.ScreenX, y = c.ScreenY, wrap = Math.Max(1, c.AvailWidth - k.U(2)), tallest = 0;
        foreach (var layer in footerText.Sample(shown, now))
        {
            if (layer.Text.Length == 0) continue;
            var color = layer.Text == hoverHint ? Cream : k.TokenColor(UiToken.Ink);
            ui.DrawText(UiLayer.Window, x, y, layer.Text, FeelLook.Fade(color, layer.Alpha), 0, wrap);
            tallest = Math.Max(tallest, ui.MeasureText(layer.Text, 0, wrap).Height);
        }
        if (tallest > 0) PanelLayout.Block(ui, k, x, y, x + wrap, y + tallest);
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

    private void DrawPlanViewEntry(UiDraw ui, UiKit k)
    {
        if (PlanView.PlanViewClientFeature.For(session) is not { } plan) return;
        ui.SectionDivider(ShaperLocale.Get("panel.settings.plan_heading"));
        string key = plan.Bindings.Current.Label(PlanView.PlanViewAction.Toggle);
        if (key.Length == 0) key = "—";
        bool on = plan.Enabled;
        if (PanelLayout.Button(ui, k, (on ? ShaperLocale.Get("panel.settings.plan_leave", key) : ShaperLocale.Get("panel.settings.plan_open", key)) + "##settings.plan",
            on ? UiButtonKind.Secondary : UiButtonKind.Primary, selected: on))
            incoming.Enqueue(() =>
            {
                // Plan View waits while the card is open: entering it hands the world back.
                if (plan.Toggle() && plan.Enabled) Close();
            });
        if (ui.LastItem.Hovered) Hint(ShaperLocale.Get("panel.settings.plan_note"));
        if (!CompactCard) PanelLayout.Note(ui, ShaperLocale.Get("panel.settings.plan_note"));
    }
}
