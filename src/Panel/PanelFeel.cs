using Kiln;
using KilnShaper.Client;

namespace KilnShaper.Panel;

/// <summary>How the card's and the picker's controls feel: every duration, distance and strength in one place, so the
/// owner's in-game notes are a one-line change. Times are milliseconds (always from a clock, never frame counts);
/// distances are UI units (scaled by <see cref="UiKit.U"/>); strengths are 0–1.</summary>
internal static class FeelLook
{
    // ---- timings (ms) ----
    /// <summary>Hover fill, edge and lift easing in and out.</summary>
    public const long HoverMs = ShaperUiMotion.HoverMs;
    /// <summary>A press going down.</summary>
    public const long PressMs = ShaperUiMotion.PressMs;
    /// <summary>A click's ripple from the click point, and a native button's flash.</summary>
    public const long RippleMs = ShaperUiMotion.PulseMs;
    /// <summary>The selected look (gold outline, bar) growing in.</summary>
    public const long SelectMs = 220;
    /// <summary>A just-picked slot's pop (ease-out-back from <see cref="PopFrom"/>).</summary>
    public const long PopMs = 340;
    /// <summary>A number's value pulse after a change.</summary>
    public const long ValuePulseMs = 380;
    /// <summary>A choice group's gold underline sliding to the new choice.</summary>
    public const long UnderlineMs = 200;
    /// <summary>The underline of a group not drawn for this long snaps to its choice instead of sliding from an old place.</summary>
    public const long UnderlineForgetMs = 300;
    /// <summary>A control not drawn for this long is forgotten (its tweens and click).</summary>
    public const long ForgetMs = 5000;
    /// <summary>How often the forgotten controls are swept.</summary>
    public const long SweepEveryMs = 1000;
    /// <summary>A hover hint stays this long after the pointer left (no flicker between neighbours).</summary>
    public const long HintHoldMs = 160;
    /// <summary>"Done" and "Turned down" stay on the status chip this long.</summary>
    public const long StatusFlashMs = 2200;
    /// <summary>A refusal's shake (the tool strip's too).</summary>
    public const long ShakeMs = ShaperUiMotion.ShakeMs;
    /// <summary>The card body's veil and slide when the job or variant changes, and when the card opens.</summary>
    public const long SlideMs = 200;
    /// <summary>The picker's slide in from the card's side, and its first tiles popping in one after another.</summary>
    public const long PickerSlideMs = 220, PickerStaggerMs = 18;
    /// <summary>At most this many picker tiles pop in one after another (the rest pop with the last).</summary>
    public const int PickerStaggerTiles = 16;
    /// <summary>A window not drawn for this long has been closed: its next draw is an opening.</summary>
    public const long ReopenGapMs = 250;
    /// <summary>The ready button's slow gold breath.</summary>
    public const long BreatheMs = ShaperUiMotion.BreatheMs;
    /// <summary>The building spinner's turn (the tool strip's too).</summary>
    public const long SpinMs = ShaperUiMotion.SpinMs;

    // ---- distances (UI units) ----
    /// <summary>Hover lifts a tile this far up, over a soft shadow this far down.</summary>
    public const float LiftUnits = 1.5f, ShadowUnits = 3;
    /// <summary>Selected: the gold outline's width, the left bar's width, the check badge's size.</summary>
    public const float SelectedEdgeUnits = 2, BarUnits = 3, BadgeUnits = 15;
    /// <summary>The lock mark on an unavailable tile.</summary>
    public const float LockUnits = 13;
    /// <summary>A choice group's underline height and gap under its button.</summary>
    public const float UnderlineUnits = 3, UnderlineGapUnits = 1;
    /// <summary>A refusal's shake (left and right), the body's slide on a job or variant change, the title's slide.</summary>
    public const float ShakeUnits = 5, BodySlideUnits = 10, TitleSlideUnits = 14;
    /// <summary>The ready glow's rings around the primary button.</summary>
    public const float GlowUnits = 4;

    // ---- strengths (0–1) ----
    /// <summary>A pressed tile shrinks this share of its size (an inset).</summary>
    public const float PressInset = .03f;
    /// <summary>How much darker a pressed tile's fill gets.</summary>
    public const float PressDarken = .22f;
    /// <summary>The hover shadow's strongest alpha.</summary>
    public const float ShadowAlpha = .38f;
    /// <summary>How far the hover edge goes towards gold.</summary>
    public const float HoverEdgeGold = .55f;
    /// <summary>A ripple's starting alpha.</summary>
    public const float RippleAlpha = .34f;
    /// <summary>The veil over an unavailable tile.</summary>
    public const float DisabledVeil = .5f;
    /// <summary>The card's veil at the start of an opening or a job change (fades to 0).</summary>
    public const float VeilAlpha = .9f;
    /// <summary>Where a pop starts (share of the slot's size) before it overshoots and settles at 1.</summary>
    public const float PopFrom = .84f;
    /// <summary>The ready glow's strongest alpha.</summary>
    public const float GlowAlpha = .6f;

    // ---- colours (the shared visual language: gold selected/ready, cream hover, green success, warm refusal, muted
    // unavailable; the same values as the ring's look tokens) ----
    public static readonly Color Gold = new(245, 197, 88), Cream = new(214, 213, 198), Good = new(161, 213, 157),
        Warm = new(232, 140, 120), Muted = new(128, 132, 148), DarkInk = new(44, 47, 65), Shadow = new(10, 10, 16);

    public static Color Fade(Color c, float alpha) => c with { A = (byte)Math.Clamp(MathF.Round(c.A * Math.Clamp(alpha, 0, 1)), 0, 255) };

    public static Color Mix(Color a, Color b, float t)
    {
        t = Math.Clamp(t, 0, 1);
        return new((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t), (byte)(a.A + (b.A - a.A) * t));
    }

    public static Color Darken(Color c, float amount) => Mix(c, new Color(0, 0, 0, c.A), amount);
}

/// <summary>One control's feel: its hover, press, selected and disabled tweens, its last click (where in it, as a share
/// of its size, so a scrolled or moved window keeps the ripple on the control), when it became selected and when it was
/// last picked or changed. Visual only: clicks and hit-tests never wait for any of it.</summary>
internal sealed class FeelState
{
    public readonly UiTween Hover = new(), Press = new(), Selected = new(), Disabled = new();
    public long ClickAt, SelectedAt, PickAt, ChangedAt, SeenAt;
    public float ClickX = .5f, ClickY = .5f;
    internal bool Known, WasSelected;

    /// <summary>The hover lift in units: full while hovered, gone while pressed.</summary>
    public float Lift(long now) => FeelLook.LiftUnits * Hover.At(now) * (1 - Press.At(now));

    /// <summary>The press inset as a share of the control's size.</summary>
    public float Inset(long now) => FeelLook.PressInset * Press.At(now);

    /// <summary>The ripple's growth (0 → 1) and alpha (fading out), or alpha 0 when no click is recent.</summary>
    public (float Grow, float Alpha) Ripple(long now)
    {
        if (ClickAt <= 0 || now < ClickAt || now - ClickAt >= FeelLook.RippleMs) return (0, 0);
        float t = (float)(now - ClickAt) / FeelLook.RippleMs;
        return (ShaperUiMotion.Ease(t), FeelLook.RippleAlpha * (1 - t));
    }

    /// <summary>The selected look's strength (0–1): a fresh selection grows in with a small overshoot; one already selected
    /// when first drawn is simply there.</summary>
    public float Bar(long now)
    {
        if (Selected.Target < .5f) return Selected.At(now);
        if (SelectedAt <= 0 || now - SelectedAt >= FeelLook.SelectMs) return 1;
        return ShaperUiMotion.EaseOutBack(Math.Max(0, (float)(now - SelectedAt) / FeelLook.SelectMs));
    }

    /// <summary>The pop's scale after the control was picked or became selected: <see cref="FeelLook.PopFrom"/> → a little
    /// over 1 → 1. 1 when nothing was picked lately.</summary>
    public float Pop(long now)
    {
        long at = Math.Max(PickAt, SelectedAt);
        if (at <= 0 || now < at || now - at >= FeelLook.PopMs) return 1;
        float t = (float)(now - at) / FeelLook.PopMs;
        return FeelLook.PopFrom + (1 - FeelLook.PopFrom) * ShaperUiMotion.EaseOutBack(t);
    }

    /// <summary>The value pulse after a change (0 → 1 → 0).</summary>
    public float ValuePulse(long now) => ShaperUiMotion.Pulse(now, ChangedAt, FeelLook.ValuePulseMs);
}

/// <summary>The per-id state of every hand-drawn and native control the card, the picker and the hosted tabs draw: hover,
/// press, selected and disabled tweens, clicks and their points, picks, value changes and the choice groups' sliding
/// underlines. Ids not drawn for <see cref="FeelLook.ForgetMs"/> are forgotten. The draw callbacks call it on the render
/// thread under the panel's lock; nothing here touches Kiln, so the host tests drive it with their own clock.</summary>
internal sealed class PanelFeel
{
    /// <summary>The one the card, the material picker and the hosted tabs draw with (render thread, panel's lock).</summary>
    public static PanelFeel Ui { get; } = new();

    /// <summary>The clock the static draw helpers read (the panel's own draws pass the panel's clock).</summary>
    public static long Now => Environment.TickCount64;

    private readonly Dictionary<string, FeelState> states = new(StringComparer.Ordinal);
    private readonly Dictionary<string, GroupLine> underlines = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> groups = new(StringComparer.Ordinal);
    private readonly List<string> stale = [];
    private long sweptAt;

    /// <summary>How many controls are remembered (tests).</summary>
    public int Count => states.Count;

    /// <summary>The state of <paramref name="id"/> (made on first use), marked as drawn at <paramref name="now"/>.</summary>
    public FeelState Get(string id, long now)
    {
        if (!states.TryGetValue(id, out var s)) states[id] = s = new();
        s.SeenAt = now;
        Sweep(now);
        return s;
    }

    /// <summary>Whether <paramref name="id"/> is remembered (tests).</summary>
    public bool Knows(string id) => states.ContainsKey(id);

    /// <summary>This frame's input for a control: eases its hover, press, selected and disabled looks, records a click and
    /// where in the control it landed (<paramref name="clickX"/>, <paramref name="clickY"/> as shares of its size), and
    /// marks the moment it became selected (its pop and gold bar grow from there). A control already selected the first time
    /// it is drawn shows selected at once, with no pop.</summary>
    public FeelState Track(string id, long now, bool hovered, bool pressed, bool selected, bool disabled, bool clicked,
        float clickX = .5f, float clickY = .5f)
    {
        var s = Get(id, now);
        s.Hover.To(hovered ? 1 : 0, now, FeelLook.HoverMs);
        s.Press.To(pressed && !disabled ? 1 : 0, now, FeelLook.PressMs);
        if (!s.Known)
        {
            s.Known = true;
            s.Selected.Snap(selected ? 1 : 0);
            s.Disabled.Snap(disabled ? 1 : 0);
        }
        else
        {
            s.Selected.To(selected ? 1 : 0, now, FeelLook.SelectMs);
            s.Disabled.To(disabled ? 1 : 0, now, FeelLook.HoverMs);
            if (selected && !s.WasSelected) s.SelectedAt = Math.Max(1, now);
        }
        s.WasSelected = selected;
        if (clicked) Click(s, now, clickX, clickY);
        return s;
    }

    /// <summary>Records a click on <paramref name="s"/> at (<paramref name="x"/>, <paramref name="y"/>), shares of its size.</summary>
    public static void Click(FeelState s, long now, float x = .5f, float y = .5f)
    {
        s.ClickAt = Math.Max(1, now);
        s.ClickX = float.IsFinite(x) ? Math.Clamp(x, 0, 1) : .5f;
        s.ClickY = float.IsFinite(y) ? Math.Clamp(y, 0, 1) : .5f;
    }

    /// <summary>Where a choice group's underline is now, given where its chosen button <paramref name="label"/> is (in the
    /// window's content coordinates, so scrolling and moving the window never make it lag). It slides from the last choice
    /// when <paramref name="justSelected"/>; a group not drawn lately, or new, snaps. A second button of the group that is
    /// selected at the same time (a toggle beside a choice, such as a curve's Loop beside Round and Flat) gets a still line of
    /// its own, so the sliding one never jumps between the two every frame.</summary>
    public (float X0, float X1, float Y) Underline(string group, string label, bool justSelected, float x0, float x1, float y, long now)
    {
        if (!underlines.TryGetValue(group, out var u)) underlines[group] = u = new();
        bool snap = !u.Known || now - u.SeenAt > FeelLook.UnderlineForgetMs;
        if (!snap && !justSelected && !string.Equals(u.Label, label, StringComparison.Ordinal)) return (x0, x1, y);
        u.Known = true; u.SeenAt = now; u.Label = label;
        if (snap) { u.X0.Snap(x0); u.X1.Snap(x1); u.Y.Snap(y); return (x0, x1, y); }
        u.X0.To(x0, now, FeelLook.UnderlineMs); u.X1.To(x1, now, FeelLook.UnderlineMs); u.Y.To(y, now, FeelLook.UnderlineMs);
        return (u.X0.At(now), u.X1.At(now), u.Y.At(now));
    }

    /// <summary>Forgets the controls and groups not drawn for <see cref="FeelLook.ForgetMs"/> (at most once a second).</summary>
    public void Sweep(long now)
    {
        if (sweptAt != 0 && now - sweptAt < FeelLook.SweepEveryMs) return;
        sweptAt = Math.Max(1, now);
        stale.Clear();
        foreach (var (id, s) in states) if (now - s.SeenAt > FeelLook.ForgetMs) stale.Add(id);
        foreach (var id in stale) states.Remove(id);
        stale.Clear();
        foreach (var (id, u) in underlines) if (now - u.SeenAt > FeelLook.ForgetMs) stale.Add(id);
        foreach (var id in stale) underlines.Remove(id);
        stale.Clear();
    }

    /// <summary><see cref="GroupOf"/>, worked out once per label (selected buttons ask every frame).</summary>
    public string GroupFor(string label)
    {
        if (groups.TryGetValue(label, out var group)) return group;
        if (groups.Count >= 256) groups.Clear();
        return groups[label] = GroupOf(label);
    }

    /// <summary>The group a button belongs to from its label's id: "##direction.up" → "direction"; no dot: the id itself.</summary>
    public static string GroupOf(string label)
    {
        int hash = label.IndexOf("##", StringComparison.Ordinal);
        string id = hash >= 0 ? label[(hash + 2)..] : label;
        int dot = id.LastIndexOf('.');
        return dot > 0 ? id[..dot] : id;
    }

    private sealed class GroupLine
    {
        public readonly UiTween X0 = new(), X1 = new(), Y = new();
        public string? Label;
        public bool Known;
        public long SeenAt;
    }
}

/// <summary>What the context strip's status chip says.</summary>
internal enum PanelStatusKind
{
    /// <summary>Nothing to say (no chip).</summary>
    None,
    /// <summary>The tool needs something first (an area, a material): muted.</summary>
    Needs,
    /// <summary>A preview is building: a spinner.</summary>
    Building,
    /// <summary>The preview is ready: gold and breathing, "Enter to place".</summary>
    Ready,
    /// <summary>The change is being made, with its share done.</summary>
    Applying,
    /// <summary>The change was made: a green flash.</summary>
    Done,
    /// <summary>The server turned it down: a warm flash and a small shake.</summary>
    Refused,
}

/// <summary>The status chip's choice and motion (pure, for the host tests).</summary>
internal static class PanelStatus
{
    /// <summary>The chip's state: a running change, then a building preview, then a ready one; then "done" or "turned
    /// down" for <see cref="FeelLook.StatusFlashMs"/> after it happened (unless a newer preview started since); then
    /// "needs something" while what Enter would do isn't ready; else nothing.</summary>
    public static PanelStatusKind Choose(bool applying, bool building, bool ready, bool blocked, bool lineReady, long now,
        long appliedAt, long refusedAt, long buildingAt)
    {
        if (applying) return PanelStatusKind.Applying;
        if (building) return PanelStatusKind.Building;
        if (ready && !blocked) return PanelStatusKind.Ready;
        long flash = Math.Max(appliedAt, refusedAt);
        if (flash > 0 && flash >= buildingAt && now >= flash && now - flash < FeelLook.StatusFlashMs)
            return refusedAt >= appliedAt ? PanelStatusKind.Refused : PanelStatusKind.Done;
        if (blocked || !lineReady) return PanelStatusKind.Needs;
        return PanelStatusKind.None;
    }

    /// <summary>A refusal's shake in units at <paramref name="now"/>: three quick swings that die out over
    /// <see cref="FeelLook.ShakeMs"/>; 0 before and after.</summary>
    public static float Shake(long now, long refusedAt) => ShaperUiMotion.Shake(now, refusedAt, FeelLook.ShakeMs) * FeelLook.ShakeUnits;

    /// <summary>How far an opening or a change has come (0 → 1, eased) since <paramref name="at"/>; 1 when long done.</summary>
    public static float Entered(long now, long at, long duration) =>
        at <= 0 || now - at >= duration ? 1 : now < at ? 0 : ShaperUiMotion.Ease((float)(now - at) / Math.Max(1, duration));
}

/// <summary>Detects a window's opening from its draws alone: the first draw after a gap of
/// <see cref="FeelLook.ReopenGapMs"/> is an opening (time-based, never frame counts).</summary>
internal sealed class FeelOpening
{
    private long lastDraw;

    /// <summary>When this opening began.</summary>
    public long OpenedAt { get; private set; }

    /// <summary>Call on every draw; true on the draw that opens.</summary>
    public bool Drawn(long now)
    {
        bool opened = lastDraw == 0 || now - lastDraw > FeelLook.ReopenGapMs;
        if (opened) OpenedAt = Math.Max(1, now);
        lastDraw = now;
        return opened;
    }

    /// <summary>How far the opening has come (0 → 1).</summary>
    public float Progress(long now, long duration) => PanelStatus.Entered(now, OpenedAt, duration);
}
