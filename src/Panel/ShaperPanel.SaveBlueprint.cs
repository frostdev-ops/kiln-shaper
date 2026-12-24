using Kiln;
using KilnShaper.Protocol;
using KilnShaper.Share;

namespace KilnShaper.Panel;

/// <summary>One Save Blueprint control shared by Copy & Paste and Blueprints. The share bridge owns the IO and reports
/// completion back to the panel tick; drawing never writes files or sends a world edit.
/// <para>The name starts as the next free one, and a name that is taken asks first: the button then reads "Replace my_build", and
/// only a second press saves over it.</para></summary>
public sealed partial class ShaperPanel
{
    private string blueprintSaveName = "my_build", blueprintSaveBase = "my_build";
    private bool blueprintSaveTyped, blueprintSaveOpen, blueprintSaveTerrain = true, blueprintSaveProps = true;
    private string? blueprintSaveAsks, blueprintJustSaved;
    private long blueprintSaveAskedAt;
    private int blueprintNames, blueprintNamesFor = -1; // counts the lists read, and the count the suggested name is for
    private SelectionWire? blueprintSaveCopyOver;
    private Task? blueprintSaveTask;

    /// <summary>The name in the Save Blueprint field: the next free one until the player types their own.</summary>
    internal string BlueprintSaveName
    {
        get { lock (gate) { SuggestSaveName(); return blueprintSaveName; } }
        set { lock (gate) { blueprintSaveName = value; blueprintSaveTyped = true; ForgetSaveAsk(); } }
    }

    /// <summary>The taken name the next press replaces; null while a press only saves under a free one.</summary>
    internal string? BlueprintSaveAsks { get { lock (gate) return blueprintSaveAsks; } }

    /// <summary>What Save Blueprint takes: the marked area, or the player's copy where they chose it over this very area
    /// (UXB-19: a new area is what they mean again) or no area is marked.</summary>
    internal bool SavesMarkedArea => session.Selection.Selection is { } area && !area.Equals(blueprintSaveCopyOver);

    internal void SaveFromCopy(bool copy)
    {
        lock (gate) { blueprintSaveCopyOver = copy ? session.Selection.Selection : null; ForgetSaveAsk(); }
    }

    /// <summary>What Save Blueprint waits for: an area, or a copy. Null: there is something to save. A server up to 1.7.2 doesn't say
    /// whether the player has a copy, so there it is only known once it answers.</summary>
    internal string? NothingToSave => SavesMarkedArea || MayHaveCopy ? null
        : session.Selection.Selection is null ? ShaperLocale.Get("toasts.select_first") : ShaperLocale.Get("panel.copy.none");

    private bool MayHaveCopy => session.Copy is not null || !AimsShapes;

    /// <summary>The Save button: saves under a free name; a taken one only asks, and the press after that replaces it. The second half
    /// of a double click is no such press: the button said "Save" when it began.</summary>
    internal bool PressSaveBlueprint()
    {
        lock (gate)
        {
            bool replace = blueprintSaveAsks is { } asked && asked == BlueprintNames.Plain(BlueprintSaveName);
            if (replace && Clock() - blueprintSaveAskedAt < SeenMs) return false;
            return SaveBlueprint(blueprintSaveName, SavesMarkedArea, blueprintSaveTerrain, blueprintSaveProps, replace);
        }
    }

    internal bool SaveBlueprint(string name, bool fromSelection, bool includeTerrain = true, bool includeProps = true, bool replace = false)
    {
        if (ActiveSchematicActions is not { CanSave: true } actions)
        { Message = ShaperLocale.Get("panel.save.unavailable"); return false; }
        string plain = BlueprintNames.Plain(name);
        if (!ShareServerLibrary.SafeName(plain))
        { Message = ShaperLocale.Get("panel.save.bad_name"); return false; }
        if (fromSelection && session.Selection.Selection is null)
        { Message = ShaperLocale.Get("panel.save.no_area"); return false; }
        if (BridgeBusy(actions)) // it would turn the save away, and the other job's words would hide that
        { Message = blueprintStatus = ShaperLocale.Get("share.panel.wait"); return false; }
        if (!replace && (BlueprintNameTaken(plain) || SavedOnThisPc(actions, plain))) { AskToReplace(plain); return false; }
        blueprintSaveAsks = null;
        actions.SaveBlueprintAs(name, fromSelection, includeTerrain, includeProps, replace);
        if (actions is SharePanelActions share)
        {
            blueprintSaveTask = share.Completion;
            _ = RefreshSavedBlueprint(share.Completion, actions, plain);
        }
        blueprintStatus = ShaperLocale.Get("panel.save.saving");
        return true;
    }

    private void AskToReplace(string plain)
    {
        blueprintSaveAsks = plain; blueprintSaveAskedAt = Clock();
        Message = blueprintStatus = ShaperLocale.Get("panel.save.taken", plain);
    }

    /// <summary>The question goes with what it was about: another name, another area, the card's rows closed. "castle already exists"
    /// would be read as an answer to the next name.</summary>
    private void ForgetSaveAsk()
    {
        if (blueprintSaveAsks is null) return;
        blueprintSaveAsks = null;
        if (Message == blueprintStatus) Message = "";
        blueprintStatus = "";
    }

    /// <summary>A Blueprint of this name is on this PC, or among the player's copies on the server: a save would replace both.</summary>
    private bool BlueprintNameTaken(string plain)
    {
        if (plain == blueprintJustSaved) return true; // on the server now, and the list of this PC may still be read
        if (library is { } lib)
            foreach (var entry in lib.Entries)
                if (Path.GetFileNameWithoutExtension(entry.Path).Equals(plain, StringComparison.OrdinalIgnoreCase)) return true;
        foreach (var row in copyRows)
            if (BlueprintNames.Plain(row.Name) == plain) return true;
        return false;
    }

    /// <summary>One look at the folder when Save is pressed: a file made since the list was read counts too.</summary>
    private static bool SavedOnThisPc(ISchematicPanelActions actions, string plain) =>
        actions is SharePanelActions share && File.Exists(Path.Combine(share.PersonalDirectory, plain + ".kschem"));

    /// <summary>The next free name, until the player types one; found again only when a list was read or something was saved.</summary>
    private void SuggestSaveName()
    {
        if (blueprintSaveTyped || blueprintNamesFor == blueprintNames) return;
        blueprintNamesFor = blueprintNames;
        blueprintSaveName = BlueprintNames.Next(blueprintSaveBase, BlueprintNameTaken);
    }

    /// <param name="plain">The name that is being saved: the player may type another one meanwhile, and that one stays.</param>
    private async Task RefreshSavedBlueprint(Task task, ISchematicPanelActions actions, string plain)
    {
        await task.ConfigureAwait(false);
        incoming.Enqueue(() =>
        {
            if (disposed) return;
            blueprintStatus = actions.Status; blueprintSaveTask = null;
            bool same = BlueprintNames.Plain(blueprintSaveName) == plain;
            if (actions is SharePanelActions { TakenName: { } taken })
            {
                if (same) AskToReplace(taken);
                else blueprintStatus = "";
            }
            else if (actions is SharePanelActions { SavedName: { } saved })
            {
                // the next one: "castle" was saved, so "castle_2" is suggested
                blueprintJustSaved = blueprintSaveBase = saved;
                if (same) blueprintSaveTyped = false;
                blueprintNames++;
                Message = blueprintStatus = ShaperLocale.Get("panel.save.saved", saved);
            }
            RefreshOwnBlueprints();
        });
    }

    /// <summary>What else the Copy & Paste card does with a copy, in one row: "Put it on the marked corner"
    /// (<paramref name="onMark"/>: the Paste page), "Back where it was copied" (where that is known) and Save Blueprint, with its rows
    /// under it while it is open.</summary>
    private void DrawCopyActions(UiDraw ui, UiKit k, CellPos? back, bool onMark = false)
    {
        var actions = ActiveSchematicActions is { CanSave: true } can ? can : null;
        var save = new RowButton(ChipLabel(ShaperLocale.Get("panel.blueprints.pages.save"), "blueprint.save.open"), blueprintSaveOpen);
        RowButton? mark = null;
        if (onMark)
        {
            string? why = WhyNotOnMark();
            mark = new(ChipLabel(ShaperLocale.Get("panel.copy.on_mark_button"), "copy.on_mark"), Disabled: why is not null,
                Hint: why ?? OnMarkTip());
        }
        bool open = false;
        if (back is { } from)
        {
            var place = new RowButton(ChipLabel(ShaperLocale.Get("panel.copy.where_copied"), "copy.back"));
            int hit = mark is { } first
                ? actions is null ? ButtonRow(ui, k, "copy.mark_back", [first, place]) : ButtonRow(ui, k, "copy.mark_actions", [first, place, save])
                : actions is null ? ButtonRow(ui, k, "copy.back", [place]) : ButtonRow(ui, k, "copy.actions", [place, save]);
            if (mark is not null && hit >= 0)
            {
                if (hit == 0) PasteOnMark();
                hit--; // the others count as without it
            }
            if (hit == 0) PasteBack(from);
            open = hit == 1;
        }
        else if (mark is { } only)
        {
            int hit = actions is null ? ButtonRow(ui, k, "copy.mark", [only]) : ButtonRow(ui, k, "copy.mark_save", [only, save]);
            if (hit == 0) PasteOnMark();
            open = hit == 1;
        }
        else if (actions is not null) open = ButtonRow(ui, k, "copy.save", [save]) == 0;
        if (open)
        {
            blueprintSaveOpen = !blueprintSaveOpen;
            ForgetSaveAsk();
            if (blueprintSaveOpen) RefreshOwnBlueprints(); // the names that are taken
        }
        if (!blueprintSaveOpen || actions is null) return;
        using var look = CardRows.Begin(ui, kit);
        DrawSaveRows(ui, kit, actions);
        // the Blueprints card has a band for it
        CardRows.Note(ui, kit, BridgeBusy(actions) ? actions.Status : blueprintSaveAsks is not null ? blueprintStatus : null);
    }

    /// <summary>The name and its button, what to save, and what goes with it.</summary>
    /// <param name="foot">Where the button goes on a page of its own; null: beside the name.</param>
    private void DrawSaveRows(UiDraw ui, UiKit k, ISchematicPanelActions actions, PageFoot? foot = null)
    {
        SuggestSaveName();
        foot?.NoUndo(); // it would take back a change to the world, not the save
        string called = ShaperLocale.Get("panel.save.name"), source = ShaperLocale.Get("panel.save.source");
        float column = CardRows.Column(k, "blueprint.save.column", [called, source]);
        var (save, shorter) = blueprintSaveAsks is { } asks ? SaveReplaceLabel(asks) : (ChipLabel(ShaperLocale.Get("panel.blueprints.actions.save_to_pc"), "blueprint.save.pc"), null);
        CardRows.Label(ui, k, called, over: false, column, field: true);
        float room = CardRows.Room(ui, k);
        if (foot is null && shorter is not null && CardRows.ButtonUnits(k, save) > room) save = shorter; // a very long name
        float left = foot is null ? room - CardRows.ButtonUnits(k, save) - CardRowRules.GapUnits - 2 : room;
        if (ui.TextBox("##blueprint.save.name", ref blueprintSaveName, "my_build", maxBytes: 64, new() { Width = left >= 150 ? Math.Min(320, left) : room }))
        { blueprintSaveTyped = true; ForgetSaveAsk(); }
        var kind = blueprintSaveAsks is null ? UiButtonKind.Primary : UiButtonKind.Destructive;
        string? wait = BridgeBusy(actions) ? actions.Status : NothingToSave;
        if (foot is null ? CardRows.Button(ui, k, save, kind, disabled: wait is not null, beside: true) : foot.Press(save, wait, kind, shorter))
            PressSaveBlueprint();
        bool marked = session.Selection.Selection is not null;
        int picked = CardRows.Choice(ui, k, "blueprint.save.source", source, [ShaperLocale.Get("panel.save.from_area"), ShaperLocale.Get("panel.save.from_clipboard")],
            SavesMarkedArea ? 0 : 1, disabled: (marked ? 0u : 1u) | (MayHaveCopy ? 0u : 2u), column);
        if (picked >= 0) SaveFromCopy(picked == 1);
        if (CardRows.Switch(ui, k, ChipLabel(ShaperLocale.Get("panel.save.include_terrain"), "blueprint.save.terrain"), ref blueprintSaveTerrain)
            | CardRows.Switch(ui, k, ChipLabel(ShaperLocale.Get("panel.save.include_props"), "blueprint.save.props"), ref blueprintSaveProps, beside: true))
            ForgetSaveAsk();
    }

    private (string Name, int Words, string Label, string? Short)? saveReplaceLabel;
    private (string Label, string? Short) SaveReplaceLabel(string name)
    {
        if (saveReplaceLabel is not { } kept || kept.Name != name || kept.Words != footerWords)
            saveReplaceLabel = kept = (name, footerWords, ShaperLocale.Get("panel.save.replace", name) + "##blueprint.save.pc", ShaperLocale.Get("panel.save.replace_short") + "##blueprint.save.pc");
        return (kept.Label, kept.Short);
    }
}
