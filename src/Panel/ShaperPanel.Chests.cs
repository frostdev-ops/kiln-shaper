using System.Text.RegularExpressions;
using Kiln;
using KilnShaper.Ops;
using KilnShaper.Protocol;

namespace KilnShaper.Panel;

/// <summary>Chests that stay for their items. The preview's answer has their number (<see cref="AreaObjects.KeptItemsKey"/>): the card
/// says in one sentence that they stay, and an admin gets a switch that takes them along. The switch belongs to the preview it was
/// offered with: it asks for that very change in that very place once more, with the chests, and whatever else is previewed, picked or
/// changed after that is without them. The server decides: it protects every chest with items, so without an admin's "include protected
/// objects" its <c>confirm</c> does nothing, and the switch sends both. The number also counts what the server can't look into, so no
/// text says that all of them hold items.</summary>
public sealed partial class ShaperPanel
{
    private const string ConfirmKey = "confirm";
    private int keptChests;     // the last preview's number; with the switch on, the number it was offered with
    private bool alsoChests;    // the change being previewed takes them along
    private bool askingChests;  // the preview that is being asked for is the switch's own
    /// <summary>The preview that left them: how it was asked for, and for which area.</summary>
    private sealed record ChestsOf(uint Preview, PanelDraft Asked, SelectionWire? Area);
    private ChestsOf? chestsOf;

    /// <summary>Whether the card has the switch: to an admin, where something stays for its items.</summary>
    internal bool OffersChests { get { lock (gate) return session.Grant.Admin && keptChests > 0; } }

    /// <summary>The number is not (or no longer) that of the preview on screen, or a change is being made: the switch waits.</summary>
    private bool ChestsWait => chestsOf is null || State.Phase is PreviewPhase.Loading or PreviewPhase.Applying || Job.Active || debounce.Pending || PreviewStale();

    /// <summary>The switch, as the card sets it. The preview on screen goes at once, so that Enter never makes the other one of the two.</summary>
    internal bool AlsoChests
    {
        get { lock (gate) return alsoChests; }
        set
        {
            lock (gate)
            {
                if (alsoChests == value || value && !session.Grant.Admin || ChestsWait) return;
                var of = chestsOf!;
                askingChests = true; // the same change goes on: Remove objects keeps its other switch
                try { Drop(); } finally { askingChests = false; }
                alsoChests = value;
                incoming.Enqueue(() => AskAboutChests(of, value));
            }
        }
    }

    /// <summary>The preview <paramref name="of"/> again, with its chests or without them. Client thread, panel lock held.</summary>
    private void AskAboutChests(ChestsOf of, bool with)
    {
        if (!ReferenceEquals(chestsOf, of) || alsoChests != with || State.Phase != PreviewPhase.Empty) { alsoChests = false; return; }
        askingChests = true;
        bool asked = false;
        try
        {
            asked = armedTool is PanelTool tool && tool.Asked(of.Preview) ? tool.AskAgain(with)
                : StageAt(with ? WithChests(of.Asked) : of.Asked, of.Area, auto: true);
        }
        finally { askingChests = false; }
        if (asked) chestsOf = of with { Preview = State.PreviewId };
        else alsoChests = false;
    }

    private static PanelDraft WithChests(PanelDraft draft)
    {
        var p = draft.Parameters is null ? new Dictionary<string, string>() : new Dictionary<string, string>(draft.Parameters);
        p[ConfirmKey] = "1";
        return draft with { Parameters = p, IncludeProtected = true };
    }

    private void DrawChestSwitch(UiDraw ui, UiKit k)
    {
        if (!OffersChests) return;
        bool on = alsoChests;
        string label = ChipLabel(Numbered("also.chests", new(keptChests), static n => ShaperLocale.Get("panel.options.also_chests", n.A)), "also.chests");
        if (ui.Toggle(label, ref on, new() { Compact = true, Disabled = ChestsWait })) AlsoChests = on;
        if (alsoChests) Sentence(ui, k, ShaperLocale.Get("panel.options.also_chests_note"));
    }

    /// <summary>Another tool, another area or another world: nothing is known of its chests, and the switch is off.</summary>
    private void ForgetChests() { keptChests = 0; alsoChests = false; chestsOf = null; }

    /// <summary>A change was sent: what was switched on for it alone goes with no other, nor with the tool still in hand.</summary>
    private void EndOneTime()
    {
        if (includeProtected || blueprintProtected || temporaryOnce) (armedTool as PanelTool)?.EndOneTime(temporary);
        includeProtected = protectedForBrush = temporaryOnce = blueprintStopped = blueprintProtected = false;
        ForgetChests(); ForgetAnyway();
    }

    /// <summary>What a preview's answer says, with one sentence of ours for the server's two or three about what stays for its items
    /// (they end in a command to type, which only does something for an admin, who has the switch here). Text of another card's
    /// preview, which has no switch, stays the server's for an admin.</summary>
    private string ChestWords(string text, ShaperArgs? data)
    {
        int kept = Math.Max(0, data?.GetInt(AreaObjects.KeptItemsKey) ?? 0);
        bool own = RowCard(job?.Id ?? "") && VariantOf(job)?.Op is { } op && op == State.Draft?.Operation;
        if (own && !(alsoChests && kept == 0)) keptChests = kept; // switched on, the answer has none left: the label keeps its number
        if (own && !alsoChests) chestsOf = kept > 0 ? new(State.PreviewId, State.Draft!, frozenSelection) : null;
        if (kept == 0 || session.Grant.Admin && !own) return text;
        string stay = kept == 1 ? ShaperLocale.Get("panel.footer.chests_stay_one", kept) : ShaperLocale.Get("panel.footer.chests_stay_other", kept);
        if (session.Grant.Admin) return WithoutKept(text) + " " + stay;
        return WithoutKept(text) + " " + (kept == 1 ? ShaperLocale.Get("panel.footer.chests_empty_one", kept) : ShaperLocale.Get("panel.footer.chests_empty_other", kept));
    }

    /// <summary><paramref name="text"/> without the server's sentences about what stays for its items (<see cref="AreaObjects.ItemsNote"/>,
    /// in the player's language like the rest of the answer). An older server's other words stay as they are.</summary>
    internal static string WithoutKept(string text)
    {
        const string number = @"\d+(?:[.,'\u00A0\u202F\u2019 ]\d{3})*", command = "/sh .*? " + ConfirmKey;
        text = Cut(text, ShaperLocale.Get("ops.objects.full_kept_one", Gap), number);
        text = Cut(text, ShaperLocale.Get("ops.objects.full_kept_other", Gap), number);
        text = Cut(text, ShaperLocale.Get("ops.objects.unchecked_kept_one", Gap), number);
        text = Cut(text, ShaperLocale.Get("ops.objects.unchecked_kept_other", Gap), number);
        text = Cut(text, ShaperLocale.Get("ops.objects.remove_anyway_one", Gap), command);
        return Cut(text, ShaperLocale.Get("ops.objects.remove_anyway_other", Gap), command);

        static string Cut(string text, string sentence, string value) =>
            Regex.Replace(text, @"\s*" + Regex.Escape(sentence).Replace(Gap, value) + @"(?!\S)", "", RegexOptions.CultureInvariant);
    }
    private const string Gap = "\u0001"; // where a sentence has its number or command
}
