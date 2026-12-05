using Kiln;
using KilnShaper.Share;

namespace KilnShaper.Panel;

/// <summary>One Save Blueprint control shared by Copy & Paste and Blueprints. The share bridge owns the IO and reports
/// completion back to the panel tick; drawing never writes files or sends a world edit.</summary>
public sealed partial class ShaperPanel
{
    private string blueprintSaveName = "my_build";
    private bool blueprintSaveOpen, blueprintSaveSelection = true;
    private Task? blueprintSaveTask;

    internal bool SaveBlueprint(string name, bool fromSelection)
    {
        if (ShaperSchematicActions.Current is not { CanSave: true } actions)
        { Message = "Blueprint saving isn't available on this server."; return false; }
        if (!ShareServerLibrary.SafeName(ShareServerLibrary.PlainName(name)))
        { Message = "Use a short name with letters, numbers, spaces, dashes or underscores."; return false; }
        if (fromSelection && session.Selection.Selection is null)
        { Message = "Mark an area first, or choose the clipboard."; return false; }
        actions.SaveBlueprint(name, fromSelection);
        if (actions is SharePanelActions share)
        {
            blueprintSaveTask = share.Completion;
            _ = RefreshSavedBlueprint(share.Completion, actions);
        }
        blueprintStatus = "Saving Blueprint to this PC…";
        return true;
    }

    private async Task RefreshSavedBlueprint(Task task, ISchematicPanelActions actions)
    {
        await task.ConfigureAwait(false);
        incoming.Enqueue(() =>
        {
            if (disposed) return;
            library?.Rescan(); RefreshLocal(); RefreshServerBlueprints();
            blueprintStatus = actions.Status; blueprintSaveTask = null;
        });
    }

    private void DrawSaveBlueprint(UiDraw ui)
    {
        if (ShaperSchematicActions.Current is not { CanSave: true } actions) return;
        if (Chip(ui, "blueprint.save.open", "Save Blueprint", blueprintSaveOpen)) blueprintSaveOpen = !blueprintSaveOpen;
        if (!blueprintSaveOpen) return;
        ui.TextBox("Blueprint name", ref blueprintSaveName, "my_build", maxBytes: 64);
        bool selection = session.Selection.Selection is not null;
        if (!selection) blueprintSaveSelection = false;
        if (Chip(ui, "blueprint.save.selection", "Marked area", blueprintSaveSelection, disabled: !selection)) blueprintSaveSelection = true;
        if (Chip(ui, "blueprint.save.clipboard", "Clipboard", !blueprintSaveSelection, beside: true)) blueprintSaveSelection = false;
        if (Chip(ui, "blueprint.save.pc", "Save to this PC", disabled: blueprintSaveTask is { IsCompleted: false }))
            SaveBlueprint(blueprintSaveName, blueprintSaveSelection);
        PanelLayout.Note(ui, "A personal Blueprint with the same name is replaced.");
        PanelLayout.Note(ui, actions.Status);
    }
}
