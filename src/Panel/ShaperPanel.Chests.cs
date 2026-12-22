using System.Text.RegularExpressions;
using Kiln;
using KilnShaper.Ops;
using KilnShaper.Protocol;

namespace KilnShaper.Panel;

/// <summary>Chests that stay for their items. The preview's answer has their number (<see cref="AreaObjects.KeptItemsKey"/>): the card
/// says in one sentence that they stay, and an admin gets a switch that takes them along, for the one change it was switched on for.
/// The server decides: it protects every chest with items, so without an admin's "include protected objects" its <c>confirm</c>
/// does nothing, and the switch sends both. The number also counts what the server can't look into, so no text says that all of
/// them hold items.</summary>
public sealed partial class ShaperPanel
{
    private const string ConfirmKey = "confirm";
    // The last preview's number; the switch.
    private int keptChests;
    private bool alsoChests;

    /// <summary>Whether the card has the switch: to an admin, where something stays for its items.</summary>
    internal bool OffersChests { get { lock (gate) return session.Grant.Admin && (keptChests > 0 || alsoChests); } }

    /// <summary>The switch, as the card sets it.</summary>
    internal bool AlsoChests
    {
        get { lock (gate) return alsoChests; }
        set { lock (gate) { if (alsoChests == value) return; alsoChests = value; OptionsChanged(); } }
    }

    private void DrawChestSwitch(UiDraw ui, UiKit k)
    {
        if (!OffersChests) return;
        OptionSwitch(ui, "also.chests", Numbered("also.chests", new(keptChests), static n => ShaperLocale.Get("panel.options.also_chests", n.A)), ref alsoChests);
        if (alsoChests) Sentence(ui, k, ShaperLocale.Get("panel.options.also_chests_note"));
    }

    /// <summary>The draft of the card's tool, with the chests where the switch is on. The lasting settings are not touched.</summary>
    private PanelDraft MakeDraft(JobVariant v)
    {
        var draft = DraftOf(v);
        if (!alsoChests || !session.Grant.Admin) return draft;
        var p = draft.Parameters is null ? new Dictionary<string, string>() : new Dictionary<string, string>(draft.Parameters);
        p[ConfirmKey] = "1";
        return draft with { Parameters = p, IncludeProtected = true };
    }

    /// <summary>Another tool, another area or another world: nothing is known of its chests, and the switch is off.</summary>
    private void ForgetChests() { keptChests = 0; alsoChests = false; }

    /// <summary>A change was sent: what was switched on for it alone goes with no other, nor with the tool still in hand.</summary>
    private void EndOneTime()
    {
        if (alsoChests || includeProtected || temporaryOnce) (armedTool as PanelTool)?.EndOneTime(alsoChests, temporary);
        includeProtected = temporaryOnce = false;
        ForgetChests();
    }

    /// <summary>What a preview's answer says, with one sentence of ours for the server's two or three about what stays for its items
    /// (they end in a command to type, which only does something for an admin, who has the switch here). Text of another card's
    /// preview, which has no switch, stays the server's for an admin.</summary>
    private string ChestWords(string text, ShaperArgs? data)
    {
        int kept = Math.Max(0, data?.GetInt(AreaObjects.KeptItemsKey) ?? 0);
        bool own = RowCard(job?.Id ?? "") && VariantOf(job)?.Op is { } op && op == State.Draft?.Operation;
        if (own && !(alsoChests && kept == 0)) keptChests = kept; // switched on, the answer has none left: the label keeps its number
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
