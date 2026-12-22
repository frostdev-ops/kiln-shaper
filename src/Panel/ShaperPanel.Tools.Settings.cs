using Kiln;
using KilnShaper.Client;
using KilnShaper.Protocol;
using KilnShaper.Operations;
using KilnShaper.Tools;

namespace KilnShaper.Panel;

/// <summary>The Settings card: how things are shown, how changes are saved, and the kept areas. What the player chooses is written to
/// kiln-shaper-client.json at once.</summary>
public sealed partial class ShaperPanel
{
    private int settingsPage;
    // What a setting's save said (saved, or why not). It has its own line: a tool's words have no place on this card, and this
    // card's words none on a tool's.
    private string settingsSaid = "";

    /// <summary>A setting's name, its choices and its value on one row each, so that every page shows whole. What a
    /// setting does is said in the line under the card's title while it is pointed at.</summary>
    private void DrawSettings(UiDraw ui, UiKit k)
    {
        using var look = CardRows.Begin(ui, k);
        CardRows.Pages(ui, k, "settings.pages", TabCardControls.SettingsPages, ref settingsPage);
        CardRows.Say(ui, k, settingsSaid);
        switch (settingsPage)
        {
            case 0: DrawDisplaySettings(ui, k); break;
            case 1: DrawSavingSettings(ui, k); break;
            case 2: DrawKeptAreas(ui, k); break;
        }
    }

    private void DrawDisplaySettings(UiDraw ui, UiKit k)
    {
        string text = ShaperLocale.Get("panel.settings.text_heading"), detail = ShaperLocale.Get("panel.settings.preview_detail"),
            side = ShaperLocale.Get("side_panel.settings_heading"), overhead = ShaperLocale.Get("panel.settings.plan_heading");
        float column = CardRows.Column(k, "settings.column", [text, detail, side, overhead]);
        settingPointed = SettingNote.Text;
        DrawTextSize(ui, k, text, column);
        DrawSidePanelSettings(ui, k, side, column); // side-panel
        DrawPlanViewEntry(ui, k, overhead, column);
        CardRows.Heading(ui, k, ShaperLocale.Get("panel.settings.preview_heading"));
        float budget = renderer.FallbackBudget, top = ui.Cursor.ScreenY;
        if (CardRows.Number(ui, k, "settings.detail", detail, ref budget, 100, 10_000, 100, "%.0f", column)) SavePreviewBudget((int)MathF.Round(budget));
        if (CardRows.Pointed(ui, top)) settingPointed = SettingNote.Detail;
        bool hologram = BrushHologramShown;
        if (CardRows.Switch(ui, k, ShaperLocale.Get("panel.settings.hologram"), ref hologram)) SetBrushHologram(hologram);
        if (Pointed(k, ui.LastItem)) settingPointed = SettingNote.Hologram;
        if (session.Grant.Props && (session.Grant.Tabs & ShaperTabs.Props) != 0)
        {
            bool walls = WallOutlinesAlways;
            if (CardRows.Switch(ui, k, ChipLabel(ShaperLocale.Get("props.panel.show_walls"), "settings.walls"), ref walls, beside: true)) SetWallOutlines(walls);
            if (Pointed(k, ui.LastItem)) settingPointed = SettingNote.Walls;
        }
        CardRows.Heading(ui, k, ShaperLocale.Get("panel.settings.tips_heading"));
        DrawReminders(ui, k);
        string[] notes = SettingNotes();
        CardRows.Explain(ui, k, notes[(int)settingPointed], notes);
    }

    /// <summary>What the pointed row of the display page does, on the page's last lines (they are longer than the line under the
    /// title); with none pointed the text size's, the page's first row.</summary>
    private enum SettingNote { Text, Side, Plan, Detail, Hologram, Walls }
    private SettingNote settingPointed;
    private (int Words, int Kiln, string SideKey, string[] Notes)? settingNotes;

    internal string[] SettingNotes()
    {
        int kiln = (int)MathF.Round(ShaperTextScale.KilnScale * 100);
        string key = SideKeyName;
        if (settingNotes is not { } made || (made.Words, made.Kiln) != (footerWords, kiln) || made.SideKey != key)
            settingNotes = made = (footerWords, kiln, key,
            [
                ShaperLocale.Get("panel.settings.text_now", kiln), ShaperLocale.Get("side_panel.settings_note", key), ShaperLocale.Get("panel.settings.plan_note"),
                ShaperLocale.Get("panel.settings.preview_detail_note"), ShaperLocale.Get("panel.settings.hologram_note"), ShaperLocale.Get("props.panel.walls_note"),
            ]);
        return made.Notes;
    }

    private void DrawSavingSettings(UiDraw ui, UiKit k)
    {
        int kept = CardRows.Choice(ui, k, "settings.saving", ShaperLocale.Get("panel.settings.saving_heading"),
            [ShaperLocale.Get("panel.settings.kept"), ShaperLocale.Get("panel.settings.temporary")], temporary ? 1 : 0);
        if (kept >= 0 && temporary != (kept == 1)) { temporary = kept == 1; session.Temporary = temporary; OptionsChanged(); }
        CardRows.Note(ui, k, temporary ? ShaperLocale.Get("panel.settings.temporary_note") : ShaperLocale.Get("panel.settings.kept_note"));
        CardRows.Note(ui, k, ShaperLocale.Get("panel.settings.default_note"));
        CardRows.Heading(ui, k, ShaperLocale.Get("panel.settings.undo_heading"));
        CardRows.Note(ui, k, UndoNote());
        if (session.Grant.RequireMaterials)
        {
            CardRows.Heading(ui, k, ShaperLocale.Get("panel.settings.survival_heading"));
            CardRows.Note(ui, k, ShaperLocale.Get("panel.settings.survival_note"));
        }
    }

    private void DrawKeptAreas(UiDraw ui, UiKit k)
    {
        if (CardRows.Button(ui, k, ChipLabel(ShaperLocale.Get("panel.settings.kept_refresh"), "settings.kept.read"))) RefreshKept();
        string make = ShaperLocale.Key("confirm");
        // The one that is previewed, beside Refresh: its row may be far down the list.
        if (State.Draft?.Operation == "release" && HasPreview && CardRows.Button(ui, k, KeptReleaseLabel(make), UiButtonKind.Destructive,
            disabled: State.Phase != PreviewPhase.Ready, beside: true)) Apply();
        CardRows.Note(ui, k, KeptTotal());
        CardRows.Note(ui, k, KeptReleaseNote(make));
        if (keptId != 0 && keptRows.Count == 0) CardRows.Note(ui, k, ShaperLocale.Get("panel.settings.kept_loading"));
        else if (keptRows.Count == 0) CardRows.Note(ui, k, ShaperLocale.Get("panel.settings.kept_none"));
        string preview = ShaperLocale.Get("panel.settings.release_preview");
        foreach (var row in keptRows)
        {
            // the second step, on the area's own row: only an admin's, and only after the first was stopped
            bool stopped = releaseProtected && row.Index == releaseAsked && session.Grant.Admin;
            if (CardRows.Button(ui, k, ChipLabel(stopped ? ShaperLocale.Get("panel.settings.release_anyway") : preview, row.ButtonId), stopped ? UiButtonKind.Destructive : UiButtonKind.Secondary))
                PreviewRelease(row.Index, anyway: stopped);
            CardRows.Words(ui, k, row.Words, ink: UiToken.Ink);
        }
    }

    /// <summary>Whether this player can undo here, as the server decides it (<see cref="Ops.KernelOperation.UndoWorks"/>): it keeps
    /// undo steps, and materials aren't being paid for. No card offers Undo otherwise.</summary>
    internal static bool UndoWorks(Protocol.ShaperGrant grant) => grant.HistoryEntries > 0 && !grant.RequireMaterials;

    private (int Words, int Entries, string Text) undoNote = (-1, 0, "");
    internal string UndoNote()
    {
        int entries = UndoWorks(session.Grant) ? session.Grant.HistoryEntries : 0;
        if (undoNote.Words != footerWords || undoNote.Entries != entries)
            undoNote = (footerWords, entries, entries == 0 ? ShaperLocale.Get("chests.undo_off") : ShaperLocale.Get("panel.settings.undo_note", entries));
        return undoNote.Text;
    }

    private (int Words, int Total, string Text) keptTotal = (-1, 0, "");
    private string KeptTotal()
    {
        if (keptTotal.Words != footerWords || keptTotal.Total != KeptAreas) keptTotal = (footerWords, KeptAreas, ShaperLocale.Get("panel.settings.kept_altars", KeptAreas));
        return keptTotal.Text;
    }

    private (string Key, int Words, string Note, string Label) keptRelease = ("", -1, "", "");
    private string KeptReleaseNote(string make) => KeptRelease(make).Note;
    private string KeptReleaseLabel(string make) => KeptRelease(make).Label;
    private (string Key, int Words, string Note, string Label) KeptRelease(string make)
    {
        if (keptRelease.Key != make || keptRelease.Words != footerWords)
            keptRelease = (make, footerWords, ShaperLocale.Get("panel.settings.release_note", make), ShaperLocale.Get("panel.settings.release", make) + "##settings.release");
        return keptRelease;
    }

    // s5-holo: the brush hologram's switch.
    private bool? showHologram;

    /// <summary>Whether the held Shaper Brush shows its hologram (the player's ShowBrushHologram).</summary>
    internal bool BrushHologramShown =>
        showHologram ??= Config.Find("kiln-shaper-client") is ModConfig<ShaperClientSettings> c ? c.Value.ShowBrushHologram : true;

    /// <summary>Saves the hologram switch (client main thread, like the other settings).</summary>
    internal void SetBrushHologram(bool show)
    {
        showHologram = show;
        SaveOnTick((out string error) => Preview.BrushHologram.SaveSetting(Config.Find("kiln-shaper-client"), show, out error), ShaperLocale.Get("panel.settings.not_saved"));
    }

    // 1.6.1: Shaper's own Text size ("Same as Kiln", 80 %, 100 %, 120 %, 140 %), for players who want a bigger ring without
    // making all of Kiln bigger (HadToRegister).
    private void DrawTextSize(UiDraw ui, UiKit k, string label, float column)
    {
        int own = ShaperTextScale.OwnPercent;
        var steps = ShaperTextScale.Steps;
        if (textSteps is not { } made || made.Words != footerWords)
            textSteps = made = (footerWords, steps.Select(step => step == 0 ? ShaperLocale.Get("panel.settings.text_same") : ShaperLocale.Get("panel.settings.text_step", step)).ToArray());
        int selected = -1;
        for (int i = 0; i < steps.Count; i++) if (steps[i] == own) selected = i;
        int picked = CardRows.Choice(ui, k, "settings.text", label, made.Labels, selected, column: column);
        if (picked >= 0 && steps[picked] != own) SetTextSize(steps[picked]);
    }
    private (int Words, string[] Labels)? textSteps;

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
            if (save(out error)) { incoming.Enqueue(() => Message = settingsSaid = ShaperLocale.Get("panel.settings.saved")); return; }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { error = e.Message; }
        incoming.Enqueue(() => Message = settingsSaid = failed + " " + error);
    });

    private delegate bool SaveSetting(out string error);

    // "Always show wall outlines" is on the Props card and here, and is remembered. The Props tool holds it.
    private bool? wallsKept;

    /// <summary>Whether the outlines of the walls nearby stay while the Props tool is away.</summary>
    internal bool WallOutlinesAlways => Props.PropsClientModels.For(session).Tool.AlwaysShowWalls;

    internal void SetWallOutlines(bool always) => Props.PropsClientModels.For(session).Edit(t => t with { AlwaysShowWalls = always });

    /// <summary>The first tick gives the Props tool what the player chose the last time; after that a change, on either card, is
    /// saved.</summary>
    private void TickWallOutlines()
    {
        if (wallsKept is null)
        {
            bool saved = Config.Find("kiln-shaper-client") is ModConfig<ShaperClientSettings> { Value.AlwaysShowWallOutlines: true };
            if (saved) SetWallOutlines(true);
            wallsKept = WallOutlinesAlways;
            return;
        }
        if (WallOutlinesAlways != wallsKept) KeepWallOutlines(!wallsKept.Value);
    }

    // On its own: what it captures is made only when there is something to save, not on every tick.
    private void KeepWallOutlines(bool always)
    {
        wallsKept = always;
        SaveOnTick((out string error) => SaveWallOutlines(Config.Find("kiln-shaper-client"), always, out error), ShaperLocale.Get("panel.settings.not_saved"));
    }

    /// <summary>The setting's key in <c>kiln-shaper-client.json</c>.</summary>
    internal const string WallOutlinesKey = "alwaysShowWallOutlines";

    private static bool SaveWallOutlines(ConfigFile? config, bool always, out string error)
    {
        if (config is null) { error = ShaperLocale.Get("panel.settings.file_not_loaded"); return false; }
        return config.TrySet(WallOutlinesKey, always, out error);
    }
}
