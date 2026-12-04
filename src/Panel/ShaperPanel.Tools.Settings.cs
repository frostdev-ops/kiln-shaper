using Kiln;
using KilnShaper.Client;
using KilnShaper.Tools;

namespace KilnShaper.Panel;

/// <summary>s1-tools: the Settings tab's "keep the selection shown" switch; s5-holo: its "Brush hologram" switch
/// (kiln-shaper-client.json).</summary>
public sealed partial class ShaperPanel
{
    private bool? keepSelection;

    private void DrawKeepSelection(UiDraw ui)
    {
        bool keep = keepSelection ??= Config.Find("kiln-shaper-client") is ModConfig<ShaperClientSettings> c ? c.Value.KeepSelectionShown : true;
        if (ui.Toggle("Keep showing the selection after leaving Shaper mode", ref keep)) SetKeepSelection(keep);
        PanelLayout.Note(ui, "The outline stays, a little dimmer. Clearing the selection removes it.");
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
        PanelLayout.Note(ui, "While you hold the Shaper Brush, a see-through shape shows what it would change: blue for ground it adds or repaints, red for ground it takes away.");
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
            if (save(out error)) return;
        }
        catch (Exception e) when (e is not OutOfMemoryException) { error = e.Message; }
        incoming.Enqueue(() => Message = failed + error);
    });

    private delegate bool SaveSetting(out string error);
}
