using KilnShaper.Client;
using KilnShaper.Preview;
using KilnShaper.Protocol;
using KilnShaper.Site;

namespace KilnShaper.Panel;

/// <summary>A preview stays good for as long as it is on screen. The server forgets the plan behind a paste, a move or a prop after 30
/// seconds, so it is asked for again in time, without a word and without a flicker: what is on screen stays until the answer is
/// there. Enter in between waits for that answer, and makes it only when it is still the picture the player saw; a world that
/// changed meanwhile shows its new preview first.</summary>
public sealed partial class ShaperPanel
{
    /// <summary>How old a preview gets before it is asked for again, and when the server's plan may be gone (it keeps them 30 s).</summary>
    internal const long RenewAfterMs = 20_000, PlanGoneMs = 28_000;
    /// <summary>A pour or a drain is kept ten minutes, and working one out reads a whole lake.</summary>
    internal const long RenewWaterAfterMs = 9 * 60_000, WaterPlanGoneMs = 10 * 60_000 - 2_000;
    /// <summary>One that got no plan (the server was busy, the area is out of reach, the ground isn't loaded yet) is asked for again
    /// after this.</summary>
    internal const long RenewRetryMs = 3_000;
    /// <summary>How often it is asked for again on its own. After that (two minutes; for water once) the picture stays, the server has
    /// rest from a player who went away, and Enter or a click asks first.</summary>
    internal const int Renewals = 6, WaterRenewals = 1;
    /// <summary>Enter waits this long for the answer. One that comes later makes nothing: the player no longer expects it.</summary>
    internal const long EnterWaitsMs = 5_000;

    private sealed record Renewal(uint Id, uint Of, long SentAt)
    {
        public List<ShaperPreview> Colours { get; } = [];
    }
    private Renewal? renewal;
    private string? plan;          // the server's token for the preview on screen
    private long planAt, renewAt;
    private int renewed;           // how often this preview was asked for again since the player last asked for it
    private uint renewedOf;
    private uint enterFor;         // Enter came while this preview was being asked for again
    private long enterAt;
    private long changedAt = long.MinValue / 2; // when an answer nobody asked for last put another picture on screen

    /// <summary>The row Plan View takes for the ground (tests).</summary>
    internal int? GroundRow => renderer.GroundRow;

    /// <summary>Each tick, panel lock held.</summary>
    private void TickRenewal()
    {
        renderer.GroundRow = armedTool is PanelTool { OwnPreviewShown: true, SetDownAt: { } down } ? down.Y : frozenSelection is null ? null : session.MarkedRow;
        string? token = null;
        if (State.Phase == PreviewPhase.Ready && !previewBindings.TryGetValue(ShaperPreviewKeys.Token, out token) && WaitsForGround) token = NoPlan;
        if (token is null)
        {
            StopRenewal(); plan = null;
            return;
        }
        long now = Clock();
        if (renewedOf != State.PreviewId) { renewedOf = State.PreviewId; renewed = 0; }
        if (enterFor != 0 && now - enterAt > EnterWaitsMs)
        {
            enterFor = 0;
            SayUnseen(Message = ShaperLocale.Get("toasts.preview_not_ready"));
        }
        if (!ReferenceEquals(token, plan))
        {
            StopRenewal();
            plan = token; planAt = now;
            renewAt = now + (WaitsForGround ? RenewRetryMs : OfWater ? RenewWaterAfterMs : RenewAfterMs);
        }
        if (renewal is { } sent && now - sent.SentAt > stagedPatience) renewal = null; // its answer is lost
        if (renewal is null && now >= renewAt && renewed < (OfWater ? WaterRenewals : Renewals) && !PreviewStale())
        {
            renewed++;
            Renew(now);
        }
    }
    /// <summary>The preview goes, or another takes its place: an answer still under way is worth nothing now, and one that comes after
    /// the new preview's would take the server's plan for that away. Panel lock held.</summary>
    private void StopRenewal()
    {
        if (renewal is { } running) session.Cancel(running.Id);
        renewal = null; enterFor = 0;
    }
    /// <summary>The copy can't be fitted because the server couldn't look at all of the ground there, or at what stands on it. Round a
    /// player who has just arrived that takes a few seconds, and nothing on their side changes when it is over: so it is asked for
    /// again, also with Enter.</summary>
    private bool WaitsForGround => SitePreview is { Blocked: true, RefusalCode: "Coverage" or "Unloaded" };
    private const string NoPlan = "";

    private bool OfWater => State.Draft?.Operation.StartsWith("water", StringComparison.Ordinal) == true;

    /// <summary>Sent as an automatic preview: the server keeps those apart from the ones a player asks for, so it never takes the
    /// place of one.</summary>
    private void Renew(long now)
    {
        renewAt = now + RenewRetryMs;
        uint id = SendDraft(State.Draft!, RequestFlags.Preview, auto: true);
        renewal = id == 0 ? null : new(id, State.PreviewId, now);
    }

    /// <summary>Enter while the preview is being asked for again, or when its plan may be gone: it is made as soon as the answer shows
    /// the same picture. Panel lock held.</summary>
    private bool EnterAfterRenewal()
    {
        TickRenewal(); // this preview's plan, also when Enter comes in the tick it arrived
        if (plan is null) return false;
        long now = Clock();
        if (renewal is null)
        {
            if (now - planAt < (OfWater ? WaterPlanGoneMs : PlanGoneMs)) return false;
            Renew(now);
            if (renewal is null) return false; // no server: Apply says so
        }
        enterFor = State.PreviewId; enterAt = now; renewed = 0;
        return true;
    }
    /// <summary>Whether the picture changed so short a time ago that Enter was meant for the one before it, and says so.</summary>
    private bool ChangedUnseen()
    {
        if (State.Phase != PreviewPhase.Ready || Clock() - changedAt >= SeenMs) return false;
        SayChanged();
        return true;
    }
    private void SayChanged() => SayUnseen(Message = ShaperLocale.Get("toasts.preview_changed", ShaperLocale.Key("confirm")));

    private bool Renewing(uint id) => renewal is { } it && it.Id == id && it.Of == State.PreviewId && State.Phase == PreviewPhase.Ready;

    private bool ReadRenewed(ShaperPreview colour)
    {
        if (!Renewing(colour.Id)) return false;
        renewal!.Colours.Add(colour);
        return true;
    }

    private bool ReadRenewed(ShaperResult r)
    {
        if (!Renewing(r.Id)) return false;
        if (!r.Ok) return NotRenewed(RefusalCode.Failed, r.Text);
        var colours = renewal!.Colours;
        bool enter = enterFor == State.PreviewId && Clock() - enterAt <= EnterWaitsMs;
        renewal = null; enterFor = 0;
        var marker = PreviewMarker.Read(r.Data);
        var site = SitePreviewState.Parse(r.Data, cellSize, origin);
        bool same = marker == Marker && Same(site, SitePreview) && renderer.Shows(colours), waited = WaitsForGround;
        if (!same)
        {
            renderer.Begin(r.Id);
            if (previewBox is { } b) ShowPreviewBox(b);
            foreach (var colour in colours)
                if (!renderer.Add(colour)) { Drop(); TurnedDown(ShaperLocale.Get("panel.messages.preview_too_big")); return true; }
            Marker = marker;
            pictureAt = changedAt = Clock();
        }
        ReceiveSitePreview(r);
        BindPreview(r.Data);
        NoteReady(r);
        if (!same && SitePreview is null && !historyPreview) Message = ReadyLine(); // the count is another one now
        if (waited && SitePreview is { Ok: true })
        {
            renewed = 0; // kept on screen as long as any other from here on
            Message = ShaperLocale.Get("panel.footer.ready", SiteConfirmationLabel());
            Signals.Raise(UiSignal.PreviewReady, Clock());
        }
        if (!enter) return true;
        if (same) Apply();
        else SayChanged();
        return true;
    }

    private static bool Same(SitePreviewState? a, SitePreviewState? b) => a is null || b is null ? a is null && b is null
        : a with { PlanId = "", Markers = [], CellSize = 0, Origin = default } == b with { PlanId = "", Markers = [], CellSize = 0, Origin = default } &&
            a.Markers.SequenceEqual(b.Markers);

    /// <summary>A server that is busy, or an area out of reach for now, is asked again; the picture stays. Any other no is the answer
    /// Enter would get, so the preview goes and the player hears why.</summary>
    private bool ReadRenewed(ShaperRefusal r)
    {
        if (!Renewing(r.Id)) return false;
        var (preview, asked, area) = (State.PreviewId, State.Draft, frozenSelection);
        r = WithItsPlace(r, asked);
        string why = ChestWords(r.Text, r.Data);
        NotRenewed(r.Code, why);
        if (State.Phase == PreviewPhase.Empty) { turnedDown = preview; NoteAnyway(r, preview, asked, area, why); } // it went: a zone may stand there now
        return true;
    }
    private bool NotRenewed(RefusalCode code, string text)
    {
        bool enter = enterFor == State.PreviewId;
        renewal = null; enterFor = 0;
        if (code is RefusalCode.Busy or RefusalCode.RateLimited or RefusalCode.Unavailable or RefusalCode.NotReady)
        {
            if (enter) TurnedDown(text);
        }
        else { Drop(); TurnedDown(text); }
        return true;
    }

    /// <summary>What Enter sends back with the preview: the server's plan, and the chest it found.</summary>
    private void BindPreview(ShaperArgs data)
    {
        if (Marker is not null && data.GetLong(ShaperPreviewKeys.Chest) > 0) previewBindings[ShaperPreviewKeys.Expected] = data.GetString(ShaperPreviewKeys.Chest);
        // The token binds Enter to the previewed plan, marker or not (clipboard/schem previews only send surfaces).
        if (data.Has(ShaperPreviewKeys.Token)) previewBindings[ShaperPreviewKeys.Token] = data.GetString(ShaperPreviewKeys.Token);
        else previewBindings.Remove(ShaperPreviewKeys.Token);
    }
}
