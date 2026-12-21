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
                DrawTextSize(ui);
                ui.SectionDivider(ShaperLocale.Get("panel.settings.preview_heading"));
                float budget = renderer.FallbackBudget;
                if (TabCardControls.Number(ui, k, "settings.detail", ShaperLocale.Get("panel.settings.preview_detail"), ref budget, 100, 10_000, 100, "%.0f")) SavePreviewBudget((int)MathF.Round(budget));
                if (!CompactCard) PanelLayout.Note(ui, ShaperLocale.Get("panel.settings.preview_detail_note"));
                DrawBrushHologram(ui);
                DrawPlanViewEntry(ui, k);
                DrawSidePanelSettings(ui); // side-panel
                ui.SectionDivider(ShaperLocale.Get("panel.settings.tips_heading"));
                ui.Toggle(ShaperLocale.Get("panel.settings.tips"), ref showTips);
                break;
            case 1:
                ui.SectionDivider(ShaperLocale.Get("panel.settings.saving_heading"));
                if (Chip(ui, "kept", ShaperLocale.Get("panel.settings.kept"), !temporary)) { temporary = false; session.Temporary = false; OptionsChanged(); }
                if (Chip(ui, "temporary", ShaperLocale.Get("panel.settings.temporary"), temporary, beside: true)) { temporary = true; session.Temporary = true; OptionsChanged(); }
                PanelLayout.Note(ui, temporary ? ShaperLocale.Get("panel.settings.temporary_note") : ShaperLocale.Get("panel.settings.kept_note"));
                PanelLayout.Note(ui, ShaperLocale.Get("panel.settings.default_note"));
                ui.SectionDivider(ShaperLocale.Get("panel.settings.undo_heading"));
                PanelLayout.Note(ui, ShaperLocale.Get("panel.settings.undo_note", session.Grant.HistoryEntries));
                if (session.Grant.RequireMaterials)
                {
                    ui.SectionDivider(ShaperLocale.Get("panel.settings.survival_heading"));
                    PanelLayout.Note(ui, ShaperLocale.Get("panel.settings.survival_note"));
                }
                break;
            case 2:
                ui.SectionDivider(ShaperLocale.Get("panel.settings.kept_heading"));
                if (Chip(ui, "kept.read", ShaperLocale.Get("panel.settings.kept_refresh"))) RefreshKept();
                if (State.Draft?.Operation == "release" && HasPreview && PanelLayout.Button(ui, k, ShaperLocale.Get("panel.settings.release", ShaperLocale.Key("confirm")) + "##settings.release", UiButtonKind.Destructive,
                    disabled: State.Phase != PreviewPhase.Ready)) Apply();
                PanelLayout.Note(ui, ShaperLocale.Get("panel.settings.kept_altars", KeptAreas));
                PanelLayout.Note(ui, ShaperLocale.Get("panel.settings.release_note", ShaperLocale.Key("confirm")));
                if (keptId != 0) PanelLayout.Note(ui, ShaperLocale.Get("panel.settings.kept_loading"));
                else if (keptRows.Count == 0) PanelLayout.Note(ui, ShaperLocale.Get("panel.settings.kept_none"));
                foreach (var row in keptRows)
                {
                    PanelLayout.Note(ui, ShaperLocale.Get("panel.settings.kept_row", row.Index, row.Chunks));
                    if (Chip(ui, "release." + row.Index, ShaperLocale.Get("panel.settings.release_preview")))
                        Stage(new("release", Parameters: new Dictionary<string, string> { ["area"] = row.Index.ToString(System.Globalization.CultureInfo.InvariantCulture) }));
                }
                break;
        }
    }

    // s5-holo: the brush hologram's switch.
    private bool? showHologram;

    /// <summary>Whether the held Shaper Brush shows its hologram (the player's ShowBrushHologram).</summary>
    internal bool BrushHologramShown =>
        showHologram ??= Config.Find("kiln-shaper-client") is ModConfig<ShaperClientSettings> c ? c.Value.ShowBrushHologram : true;

    private void DrawBrushHologram(UiDraw ui)
    {
        bool show = BrushHologramShown;
        if (ui.Toggle(ShaperLocale.Get("panel.settings.hologram"), ref show)) SetBrushHologram(show);
        if (!CompactCard) PanelLayout.Note(ui, ShaperLocale.Get("panel.settings.hologram_note"));
    }

    /// <summary>Saves the hologram switch (client main thread, like the other settings).</summary>
    internal void SetBrushHologram(bool show)
    {
        showHologram = show;
        SaveOnTick((out string error) => Preview.BrushHologram.SaveSetting(Config.Find("kiln-shaper-client"), show, out error), ShaperLocale.Get("panel.settings.not_saved"));
    }

    // 1.6.1: Shaper's own Text size ("Same as Kiln", 80 %, 100 %, 120 %, 140 %), for players who want a bigger ring without
    // making all of Kiln bigger (HadToRegister).
    private void DrawTextSize(UiDraw ui)
    {
        ui.SectionDivider(ShaperLocale.Get("panel.settings.text_heading"));
        int own = ShaperTextScale.OwnPercent;
        var steps = ShaperTextScale.Steps;
        for (int i = 0; i < steps.Count; i++)
        {
            int step = steps[i];
            string label = step == 0 ? ShaperLocale.Get("panel.settings.text_same") : ShaperLocale.Get("panel.settings.text_step", step);
            if (Chip(ui, "text." + step, label, own == step, beside: i > 0) && own != step) SetTextSize(step);
        }
        if (!CompactCard) PanelLayout.Note(ui, ShaperLocale.Get("panel.settings.text_note", (int)MathF.Round(ShaperTextScale.KilnScale * 100)));
    }

    /// <summary>Shaper's own Text size: <paramref name="percent"/> (0 for "Same as Kiln") applies now and is saved in the client
    /// settings file (<see cref="ShaperClientSettings.TextSize"/>) on Kiln's tick thread.</summary>
    internal void SetTextSize(int percent)
    {
        ShaperTextScale.Choose(percent);
        SaveOnTick((out string error) => ShaperTextScale.Save(Config.Find("kiln-shaper-client"), percent, out error), ShaperLocale.Get("panel.settings.not_saved"));
    }

    /// <summary>A settings write (<c>ConfigFile.TrySet</c>) is tick-thread only, and the panel runs on the game's main thread
    /// (hotfix-101): the write goes to Kiln's tick thread, and a failure comes back through the panel's queue as
    /// <paramref name="failed"/> + why.</summary>
    private void SaveOnTick(SaveSetting save, string failed) => session.PostToTick(() =>
    {
        string error;
        try
        {
            if (save(out error)) { incoming.Enqueue(() => Message = ShaperLocale.Get("panel.settings.saved")); return; }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { error = e.Message; }
        incoming.Enqueue(() => Message = failed + " " + error);
    });

    private delegate bool SaveSetting(out string error);
}
