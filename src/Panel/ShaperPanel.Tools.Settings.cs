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
        incoming.Enqueue(() =>
        {
            if (!Preview.BrushHologram.SaveSetting(Config.Find("kiln-shaper-client"), show, out var error))
                Message = "The setting could not be saved. " + error;
        });
    }

    /// <summary>Saves the switch (client main thread, like the preview budget).</summary>
    internal void SetKeepSelection(bool keep)
    {
        keepSelection = keep;
        incoming.Enqueue(() =>
        {
            if (!SelectionDisplay.Save(Config.Find("kiln-shaper-client"), keep, out var error))
                Message = "The setting could not be saved. " + error;
        });
    }
}
