using Kiln;
using KilnShaper.Client;

namespace KilnShaper.Panel;

public sealed partial class ShaperPanel
{
    // The player's "Show control reminders", read once from the client settings and kept there when it changes.
    private bool? reminders;
    private bool showTips =>
        reminders ??= Config.Find("kiln-shaper-client") is ModConfig<ShaperClientSettings> c ? c.Value.ControlReminders : true;

    /// <summary>The client setting's key (kiln-shaper-client.json).</summary>
    internal const string RemindersKey = "controlReminders";

    /// <summary>The Settings card's Tips: the reminders' switch, and the first tip once more after it has gone.</summary>
    private void DrawReminders(UiDraw ui, UiKit k)
    {
        bool show = showTips;
        if (CardRows.Switch(ui, k, ChipLabel(ShaperLocale.Get("panel.settings.tips"), "tips.reminders"), ref show)) SetReminders(show);
        if (HelpProgress is { Visible: false } && CardRows.Button(ui, k, ChipLabel(ShaperLocale.Get("panel.settings.first_tip"), "tips.first"), beside: true)) ShowFirstTip();
    }

    /// <summary>Turns the control reminders on or off and saves it.</summary>
    internal void SetReminders(bool show)
    {
        reminders = show;
        SaveOnTick((out string error) => SaveReminders(Config.Find("kiln-shaper-client"), show, out error), ShaperLocale.Get("panel.settings.not_saved"));
    }

    /// <summary>Saves the switch in the client settings file. False with <paramref name="error"/> in plain words when it could not
    /// be saved.</summary>
    internal static bool SaveReminders(ConfigFile? config, bool show, out string error)
    {
        if (config is not null) return config.TrySet(RemindersKey, show, out error);
        error = ShaperLocale.Get("panel.settings.file_not_loaded");
        return false;
    }

    /// <summary>The first-use tip shows beside the ring again until "Got it".</summary>
    internal void ShowFirstTip()
    {
        HelpProgress?.Again();
        if (!showTips) SetReminders(true);
        Message = settingsSaid = ShaperLocale.Get("panel.settings.first_tip_back", ShaperLocale.Key("tools")); // the Settings card has no footer
    }

    /// <summary>The old look-only glance card is now the central tool strip, clear of game area banners.</summary>
    internal static (float X0, float Y0, float X1) GlanceBounds(float width, float height, float? scale = null)
    {
        var layout = new ShaperUiLayout(width, height, scale ?? Math.Min(width / 1920f, height / 1080f));
        return (layout.Strip.X, layout.Strip.Y, layout.Strip.Right);
    }
}
