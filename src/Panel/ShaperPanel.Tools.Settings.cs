using Kiln;
using KilnShaper.Client;
using KilnShaper.Tools;

namespace KilnShaper.Panel;

/// <summary>s1-tools: the Settings tab's "keep the selection shown" switch; s5-holo: its "Brush hologram" switch
/// (kiln-shaper-client.json).</summary>
public sealed partial class ShaperPanel
{
    private int settingsPage;

    private void DrawSettings(UiDraw ui, UiKit k)
    {
        TabCardControls.Pages(ui, k, "settings.pages", TabCardControls.SettingsPages, ref settingsPage);
        PanelLayout.Note(ui, Message);
        switch (settingsPage)
        {
            case 0:
                ui.SectionDivider("Preview and outlines");
                float budget = renderer.FallbackBudget;
                if (TabCardControls.Number(ui, k, "settings.detail", "Preview detail", ref budget, 100, 10_000, 100, "%.0f")) SavePreviewBudget((int)MathF.Round(budget));
                if (!CompactCard) PanelLayout.Note(ui, "Lower detail helps when your game cannot draw see-through faces.");
                DrawKeepSelection(ui);
                DrawBrushHologram(ui);
                ui.SectionDivider("Tips");
                ui.Toggle("Show control reminders", ref showTips);
                break;
            case 1:
                ui.SectionDivider("Saving your changes");
                if (Chip(ui, "kept", "Kept", !temporary)) { temporary = false; session.Temporary = false; OptionsChanged(); }
                if (Chip(ui, "temporary", "Temporary", temporary, beside: true)) { temporary = true; session.Temporary = true; OptionsChanged(); }
                PanelLayout.Note(ui, temporary ? "Your changes go at the next server restart." : "Your changes stay after a restart.");
                PanelLayout.Note(ui, "This is the default for your next edits. It doesn't change edits you already made.");
                ui.SectionDivider("Undo");
                PanelLayout.Note(ui, $"The server keeps your newest {session.Grant.HistoryEntries:N0} undo steps. They are lost at a restart, even for kept changes.");
                break;
            case 2:
                ui.SectionDivider("Kept areas");
                if (Chip(ui, "kept.read", "Refresh kept areas")) RefreshKept();
                if (State.Draft?.Operation == "release" && HasPreview && PanelLayout.Button(ui, k, "Release it · Enter##settings.release", UiButtonKind.Destructive,
                    disabled: State.Phase != PreviewPhase.Ready)) Apply();
                PanelLayout.Note(ui, $"Your kept areas add {KeptAreas:N0} extra Flame Altars to the world's list. These are save areas, not usable altars.");
                PanelLayout.Note(ui, "Releasing an area stops keeping it saved. Preview it first; Enter confirms. This has no undo.");
                if (keptId != 0) PanelLayout.Note(ui, "Loading kept areas…");
                else if (keptRows.Count == 0) PanelLayout.Note(ui, "No kept areas loaded. Refresh to check the server.");
                foreach (var row in keptRows)
                {
                    PanelLayout.Note(ui, $"Saved area {row.Index} · {row.Chunks:N0} parts");
                    if (Chip(ui, "release." + row.Index, "Preview releasing this area"))
                        Stage(new("release", Parameters: new Dictionary<string, string> { ["area"] = row.Index.ToString(System.Globalization.CultureInfo.InvariantCulture) }));
                }
                break;
        }
    }

    private bool? keepSelection;

    private void DrawKeepSelection(UiDraw ui)
    {
        bool keep = keepSelection ??= Config.Find("kiln-shaper-client") is ModConfig<ShaperClientSettings> c ? c.Value.KeepSelectionShown : true;
        if (ui.Toggle("Keep selection visible", ref keep)) SetKeepSelection(keep);
        if (!CompactCard) PanelLayout.Note(ui, "After leaving Shaper mode, the outline stays a little dimmer. Clearing the selection removes it.");
    }

    // s5-holo: the brush hologram's switch.
    private bool? showHologram;

    /// <summary>Whether the held Shaper Brush shows its hologram (the player's ShowBrushHologram).</summary>
    internal bool BrushHologramShown =>
        showHologram ??= Config.Find("kiln-shaper-client") is ModConfig<ShaperClientSettings> c ? c.Value.ShowBrushHologram : true;

    private void DrawBrushHologram(UiDraw ui)
    {
        bool show = BrushHologramShown;
        if (ui.Toggle("Brush hologram", ref show)) SetBrushHologram(show);
        if (!CompactCard) PanelLayout.Note(ui, "While you hold the Shaper Brush, a see-through shape shows what it would change: blue for ground it adds or repaints, red for ground it takes away.");
    }

    /// <summary>Saves the hologram switch (client main thread, like the other settings).</summary>
    internal void SetBrushHologram(bool show)
    {
        showHologram = show;
        SaveOnTick((out string error) => Preview.BrushHologram.SaveSetting(Config.Find("kiln-shaper-client"), show, out error), "The setting could not be saved. ");
    }

    /// <summary>Saves the switch (client main thread, like the preview budget).</summary>
    internal void SetKeepSelection(bool keep)
    {
        keepSelection = keep;
        SaveOnTick((out string error) => SelectionDisplay.Save(Config.Find("kiln-shaper-client"), keep, out error), "The setting could not be saved. ");
    }

    /// <summary>A settings write (<c>ConfigFile.TrySet</c>) is tick-thread only, and the panel runs on the game's main thread
    /// (hotfix-101): the write goes to Kiln's tick thread, and a failure comes back through the panel's queue as
    /// <paramref name="failed"/> + why.</summary>
    private void SaveOnTick(SaveSetting save, string failed) => session.PostToTick(() =>
    {
        string error;
        try
        {
            if (save(out error)) { incoming.Enqueue(() => Message = "Setting saved."); return; }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { error = e.Message; }
        incoming.Enqueue(() => Message = failed + error);
    });

    private delegate bool SaveSetting(out string error);
}
