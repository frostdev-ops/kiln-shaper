using Kiln;
using KilnShaper.Share;

namespace KilnShaper.Panel;

/// <summary>One Save Blueprint control shared by Copy & Paste and Blueprints. The share bridge owns the IO and reports
/// completion back to the panel tick; drawing never writes files or sends a world edit.</summary>
public sealed partial class ShaperPanel
{
    private string blueprintSaveName = "my_build";
    private bool blueprintSaveOpen, blueprintSaveSelection = true, blueprintSaveTerrain = true, blueprintSaveProps = true;
    private Task? blueprintSaveTask;

    internal bool SaveBlueprint(string name, bool fromSelection, bool includeTerrain = true, bool includeProps = true)
    {
        if (ActiveSchematicActions is not { CanSave: true } actions)
        { Message = ShaperLocale.Get("panel.save.unavailable"); return false; }
        if (!ShareServerLibrary.SafeName(ShareServerLibrary.PlainName(name)))
        { Message = ShaperLocale.Get("panel.save.bad_name"); return false; }
        if (fromSelection && session.Selection.Selection is null)
        { Message = ShaperLocale.Get("panel.save.no_area"); return false; }
        if (BridgeBusy(actions)) // it would turn the save away, and the other job's words would hide that
        { Message = blueprintStatus = ShaperLocale.Get("share.panel.wait"); return false; }
        if (includeTerrain && includeProps)
            actions.SaveBlueprint(name, fromSelection);
        else
            actions.SaveBlueprintWithOptions(name, fromSelection, includeTerrain, includeProps);
        if (actions is SharePanelActions share)
        {
            blueprintSaveTask = share.Completion;
            _ = RefreshSavedBlueprint(share.Completion, actions);
        }
        blueprintStatus = ShaperLocale.Get("panel.save.saving");
        return true;
    }

    private async Task RefreshSavedBlueprint(Task task, ISchematicPanelActions actions)
    {
        await task.ConfigureAwait(false);
        incoming.Enqueue(() =>
        {
            if (disposed) return;
            RefreshOwnBlueprints();
            blueprintStatus = actions.Status; blueprintSaveTask = null;
        });
    }

    private void DrawSaveBlueprint(UiDraw ui)
    {
        if (ActiveSchematicActions is not { CanSave: true } actions) return;
        if (Chip(ui, "blueprint.save.open", ShaperLocale.Get("panel.blueprints.pages.save"), blueprintSaveOpen)) blueprintSaveOpen = !blueprintSaveOpen;
        if (!blueprintSaveOpen) return;
        ui.TextBox(ShaperLocale.Get("panel.save.name"), ref blueprintSaveName, "my_build", maxBytes: 64);
        bool selection = session.Selection.Selection is not null;
        if (!selection) blueprintSaveSelection = false;
        if (Chip(ui, "blueprint.save.selection", ShaperLocale.Get("panel.save.from_area"), blueprintSaveSelection, disabled: !selection)) blueprintSaveSelection = true;
        if (Chip(ui, "blueprint.save.clipboard", ShaperLocale.Get("panel.save.from_clipboard"), !blueprintSaveSelection, beside: true)) blueprintSaveSelection = false;
        ui.Toggle(ShaperLocale.Get("panel.save.include_terrain"), ref blueprintSaveTerrain);
        ui.Toggle(ShaperLocale.Get("panel.save.include_props"), ref blueprintSaveProps);
        if (Chip(ui, "blueprint.save.pc", ShaperLocale.Get("panel.blueprints.actions.save_to_pc"), disabled: BridgeBusy(actions)))
            SaveBlueprint(blueprintSaveName, blueprintSaveSelection, blueprintSaveTerrain, blueprintSaveProps);
        PanelLayout.Note(ui, ShaperLocale.Get("panel.save.replaces"));
        PanelLayout.Note(ui, actions.Status);
    }
}
