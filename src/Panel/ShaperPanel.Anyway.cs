using System.Globalization;
using Kiln;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Site;

namespace KilnShaper.Panel;

/// <summary>The switch an object tool's card has after something protected stopped it.</summary>
internal interface IAnywaySwitch
{
    /// <summary>The card has it: to an admin, after such a refusal, until another change is previewed.</summary>
    bool Offered { get; }
    /// <summary>On: the change it was offered with is asked for once more, with what is protected. Off: that preview goes.</summary>
    bool On { get; set; }
    /// <summary>It can't be used now: the answer is on its way, or a change is being made.</summary>
    bool Waits { get; }
}

/// <summary>The way past something protected where a card has no "Include protected objects and zones" of its own. An object tool (Props,
/// Remove objects) gets that switch when it was refused, for that very change in that very place: whatever else is previewed is without
/// it. An undo or a redo gets a button on the History card for that one step; the other steps stop at what is protected as before.
/// The server decides both times: it turns the flag down from anyone but an admin, and says which refusal it helps with
/// (<see cref="ShaperProtocol.AnywayKey"/>).</summary>
public sealed partial class ShaperPanel : IAnywaySwitch
{
    // ---- the object tools' switch ----

    /// <summary>The change that was refused: how it was asked for, for which area, and how its tool in the world asks again (null: the
    /// card asked). <paramref name="OfRowCard"/>: Remove objects among the tools, not a page of Props. <paramref name="Said"/>: the refusal,
    /// and <paramref name="Why"/> its reason alone.</summary>
    private sealed record AnywayOf(PanelDraft Asked, SelectionWire? Area, Func<bool>? Again, bool OfRowCard, string Said, string Why);
    private AnywayOf? anywayOf;
    private bool anywayOn;      // the preview on screen includes what is protected
    private bool askingAnyway;  // the preview that is being asked for, or goes, is the switch's own
    private (uint Preview, Func<bool> Again)? askedByTool;

    void IPreviewHost.AskedBy(uint preview, Func<bool> again) { lock (gate) askedByTool = (preview, again); }

    /// <summary>What Props' pages draw; Remove objects has its own place (<see cref="DrawAnywaySwitch"/>).</summary>
    bool IAnywaySwitch.Offered { get { lock (gate) return OffersAnyway && !anywayOf!.OfRowCard; } }
    bool IAnywaySwitch.On { get => AnywayOn; set => AnywayOn = value; }
    bool IAnywaySwitch.Waits { get { lock (gate) return AnywayWaits; } }

    internal bool OffersAnyway { get { lock (gate) return anywayOf is not null && session.Grant.Admin; } }
    private bool AnywayWaits => State.Phase is PreviewPhase.Loading or PreviewPhase.Applying || Job.Active || debounce.Pending || PreviewStale();

    internal bool AnywayOn
    {
        get { lock (gate) return anywayOn; }
        set
        {
            lock (gate)
            {
                if (anywayOn == value || !OffersAnyway || AnywayWaits) return;
                var of = anywayOf!;
                // the preview on screen goes at once, so that Enter never makes the other one of the two
                askingAnyway = true;
                try { Drop(); } finally { askingAnyway = false; }
                ForgetChests(); // the number of the preview that went
                anywayOn = value;
                if (value) incoming.Enqueue(() => AskAnyway(of));
            }
        }
    }

    /// <summary>The change <paramref name="of"/> again, with what is protected. Client thread, panel lock held.</summary>
    private void AskAnyway(AnywayOf of)
    {
        if (!ReferenceEquals(anywayOf, of) || !anywayOn || State.Phase != PreviewPhase.Empty) return;
        askingAnyway = true;
        // what is no longer in the hand is asked for as the card does
        try { anywayOn = of.Again?.Invoke() == true || StageAt(of.Asked, of.Area); }
        finally { askingAnyway = false; }
    }

    /// <summary>A preview or a change was refused: whether its card gets the switch. Called after the preview went.</summary>
    private void NoteAnyway(ShaperRefusal r, uint preview, PanelDraft? asked, SelectionWire? area, string said)
    {
        ForgetAnyway();
        if (!session.Grant.Admin || asked is not { IncludeProtected: false } || !asked.Operation.StartsWith("prop-", StringComparison.Ordinal)) return;
        // a protected object is the server's own check, which every version lets the switch pass; a zone's no only where it says so
        if (r.Code != RefusalCode.Protected && r.Data?.Has(ShaperProtocol.AnywayKey) != true) return;
        anywayOf = new(asked, area, askedByTool is { } tool && tool.Preview == preview ? tool.Again : null,
            RowCard(job?.Id ?? "") && VariantOf(job)?.Op == asked.Operation, said, AnywayWords.Why(r) ?? said);
    }

    /// <summary>The change Props' card has to show the page of: the one whose preview has the foot, else the refused one its switch is
    /// for.</summary>
    internal PanelDraft? ShownChange
    {
        get { lock (gate) return HasPreview ? State.Draft : anywayOf is { OfRowCard: false } of && OffersAnyway ? of.Asked : null; }
    }

    /// <summary>What Props' foot says while the switch stands right over it, or null: only the reason, as the pictures need the room.</summary>
    private string? StoppedHere => anywayOf is { OfRowCard: false } of && OffersAnyway && job?.Tab == ShaperTabs.Props ? of.Why : null;
    private string PageMessage => StoppedHere is { } why && anywayOf!.Said == message ? why : message;

    /// <summary>The switch goes, and with it the words in the footer that name it.</summary>
    private void ForgetAnyway()
    {
        if (anywayOf is { } of && of.Said == message) message = of.Why;
        anywayOf = null; anywayOn = false;
    }

    private void DrawAnywaySwitch(UiDraw ui, UiKit k)
    {
        if (!OffersAnyway || !anywayOf!.OfRowCard) return;
        bool on = anywayOn;
        if (ui.Toggle(ChipLabel(ShaperLocale.Get("panel.options.include_protected"), "anyway"), ref on, new() { Compact = true, Disabled = AnywayWaits })) AnywayOn = on;
    }

    // ---- where the switch is, for a change the open card's "More options" doesn't belong to ----

    private uint turnedDown;         // the last preview the server turned down, or whose change it did
    private uint blueprintPreview;   // the last preview of a blueprint: its change can be refused after the blueprint was put away
    private bool blueprintStopped;   // something protected stopped a blueprint, and no change was made since
    private bool blueprintProtected; // the card's switch. Not More options' own: on for a blueprint, it never goes with a brush or another tool

    /// <summary>Whether the Blueprints card has "Include protected objects and zones": to an admin, from the first blueprint that was
    /// stopped until a change is made. It stays when the blueprint in the hand is put away, as opening the card from the ring does: the
    /// next one placed goes with it. A blueprint fitted to the ground has its own way out, which its refusal says.</summary>
    internal bool BlueprintOffersProtected { get { lock (gate) return session.Grant.Admin && !siteFit && blueprintStopped; } }
    internal bool BlueprintIncludesProtected { get { lock (gate) return blueprintProtected; } }

    internal void SetBlueprintProtected(bool on)
    {
        lock (gate)
        {
            if (blueprintProtected == on || on && !BlueprintOffersProtected) return;
            blueprintProtected = on;
            BlueprintInHand?.IncludeProtected(on);
        }
    }

    private PanelTool? BlueprintInHand => armedTool is PanelTool { IsBlueprint: true } held ? held : null;

    /// <summary>The refusal of a preview or its change, with the place where an admin finds the switch: the server names "More options",
    /// and the open card's is another tool's, or it has none. A blueprint has it on its own card; a change made with a key (Delete, Ctrl+X)
    /// on the card of the tool that does the same.</summary>
    private ShaperRefusal WithItsPlace(ShaperRefusal r, PanelDraft? asked)
    {
        if (r.Code != RefusalCode.Protected || asked is null || !session.Grant.Admin ||
            AnywayWords.Between(r.Text, ShaperLocale.Get("errors.protected.in_the_way_admin", AnywayWords.Gap)) is not { } what) return r;
        // fitted to the ground it has no switch, on neither card (a zone made since its preview: the server says that in its general words)
        if (asked.Parameters?.GetValueOrDefault(SiteArgs.Site) == "1") return r with { Text = ShaperLocale.Get("site.errors.protected_admin", what) };
        if (asked.Operation == "paste" && blueprintPreview != 0 && State.PreviewId == blueprintPreview)
        {
            blueprintStopped = true;
            return r with { Text = ShaperLocale.Get("errors.protected.in_the_way_admin_blueprint", what) };
        }
        string does = IdOf(asked);
        if (VariantOf(job)?.Op == does || PlaceOf(does) is not { } place) return r;
        return r with { Text = ShaperLocale.Get("errors.protected.in_the_way_admin_tool", what, place) };
    }

    /// <summary>"Fill &amp; replace &gt; Clear": the one tool with "More options" that does <paramref name="operation"/>, or null.</summary>
    private static string? PlaceOf(string operation)
    {
        (ShaperJob Job, JobVariant Tool)? found = null;
        foreach (var j in ShaperJobs.Ring)
        {
            if (!DrawsMoreOptions(j)) continue;
            foreach (var v in j.Variants)
            {
                if (v.Op != operation || !HasMoreOptions(v)) continue;
                if (found is not null) return null;
                found = (j, v);
            }
        }
        return found is { } it ? it.Job.Title + " > " + it.Tool.Label : null;
    }

    // ---- one undo or redo ----

    /// <summary>The step that was stopped. <paramref name="Said"/>: the refusal as the footer says it, or null when it is part of an
    /// answer that says more. <paramref name="At"/>: when the button for it came.</summary>
    internal sealed record StoppedStep(string Op, long Journal, string Why, string? Said, long At);
    private StoppedStep? stoppedStep;
    internal StoppedStep? OffersStep { get { lock (gate) return session.Grant.Admin ? stoppedStep : null; } }

    /// <summary>Every answer to an undo or a redo, wherever it was asked for (the keys, the card, Plan View): the History card offers the
    /// step that was stopped last. A change made after that is the next one to undo, so the button goes.</summary>
    private void NoteStep(string op, ShaperArgs? data, long journal, string? said)
    {
        bool step = op is "undo" or "redo";
        if (journal != 0 || step && said is not null) ForgetStep(); // a preview's answer changes nothing
        if (step && session.Grant.Admin && data?.GetLong(ShaperProtocol.AnywayKey) is { } id and not 0)
            stoppedStep = new(op, id, data.GetString(ShaperProtocol.AnywayWhyKey), said, Clock());
    }

    /// <summary>The button goes, and with it the words in the footer that name it.</summary>
    private void ForgetStep()
    {
        if (stoppedStep is { Said: { } said } it && said == message) message = it.Why;
        stoppedStep = null;
    }

    /// <summary>What stopped the step and the button that makes it all the same.</summary>
    private void DrawStoppedStep(UiDraw ui, UiKit k)
    {
        if (OffersStep is not { } it) return;
        Sentence(ui, k, it.Why, UiToken.Ink);
        if (SmallLine(ui, k, "history.anyway", AnywayWords.ButtonOf(it.Op))) StepAnyway();
    }

    /// <summary>Makes the stopped step with what is protected: that change and no other. The server turns it down when it isn't the next
    /// one any more.</summary>
    internal bool StepAnyway()
    {
        lock (gate)
        {
            // it came under the pointer: the second half of a double click on the row that stood there
            if (OffersStep is not { } it || Clock() - it.At < SeenMs) return false;
            return StepAnyway(it);
        }
    }

    private bool StepAnyway(StoppedStep it)
    {
        if (started && Environment.CurrentManagedThreadId != clientThread) { incoming.Enqueue(() => StepAnyway(it)); return true; }
        if (!ReferenceEquals(stoppedStep, it)) return false; // clicked twice
        return StepHistory(new PanelDraft(it.Op, session.Temporary, IncludeProtected: true, Parameters: new Dictionary<string, string>
        {
            ["to"] = it.Journal.ToString(CultureInfo.InvariantCulture), [HistoryStepOperation.ShownSteps] = "1",
        }));
    }
}
