using Kiln;
using KilnShaper.Client;
using KilnShaper.Tools;

namespace KilnShaper.Panel;

/// <summary>s1-tools: the Settings tab's "keep the selection shown" switch (kiln-shaper-client.json).</summary>
public sealed partial class ShaperPanel
{
    private bool? keepSelection;

    private void DrawKeepSelection(UiDraw ui)
    {
        bool keep = keepSelection ??= Config.Find("kiln-shaper-client") is ModConfig<ShaperClientSettings> c ? c.Value.KeepSelectionShown : true;
        if (ui.Toggle("Keep showing the selection after leaving Shaper mode", ref keep)) SetKeepSelection(keep);
        ui.InfoLine("The outline stays, a little dimmer. Clearing the selection removes it.");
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
