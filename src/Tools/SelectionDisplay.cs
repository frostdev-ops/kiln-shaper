using System.Globalization;
using Kiln;
using KilnShaper.Client;

namespace KilnShaper.Tools;

/// <summary>How the selection's outline is drawn this frame.</summary>
public enum SelectionStyle
{
    /// <summary>Not drawn.</summary>
    Hidden,
    /// <summary>Shaper mode or the Shaper Wand: full colour, with the size label and the aim cell.</summary>
    Bright,
    /// <summary>After leaving the mode (the player's "keep the selection shown" setting): fainter, outline and corners only.</summary>
    Dim,
}

/// <summary>When and how the selection stays visible (s1-tools item 1). Pure rules, read by <see cref="ShaperClient"/> every
/// frame; clearing the selection (Esc in the mode, <c>//sel clear</c>) removes it because there is nothing left to draw.</summary>
public static class SelectionDisplay
{
    /// <summary>The setting's key in <c>kiln-shaper-client.json</c>.</summary>
    public const string SettingKey = "keepSelectionShown";

    /// <summary>The style for this frame: bright in Shaper mode or with the wand in hand; dim while the player keeps it shown
    /// and the play HUD is up (no game menu, no photo mode); else hidden.</summary>
    public static SelectionStyle For(bool modeOn, bool wandHeld, bool keepShown, bool playHudShown) =>
        modeOn || wandHeld ? SelectionStyle.Bright
        : keepShown && playHudShown ? SelectionStyle.Dim
        : SelectionStyle.Hidden;

    /// <summary>A colour for a style: as it is when bright, about half as strong and a little darker when dim, clear when hidden.</summary>
    public static Color Tint(Color c, SelectionStyle style) => style switch
    {
        SelectionStyle.Bright => c,
        SelectionStyle.Dim => new Color((byte)(c.R * 85 / 100), (byte)(c.G * 85 / 100), (byte)(c.B * 85 / 100), (byte)(c.A * 45 / 100)),
        _ => new Color(c.R, c.G, c.B, 0),
    };

    /// <summary>"12 × 4 × 9 cells", in the game's language (client).</summary>
    public static string Label(CellBox b) => b.Count == 1
        ? ShaperLocale.Get("ops.held.size_one", b.SizeX, b.SizeY, b.SizeZ)
        : ShaperLocale.Get("ops.held.size_other", b.SizeX, b.SizeY, b.SizeZ);

    /// <summary>Saves the player's choice in the client settings file. False with <paramref name="error"/> in plain words when it
    /// could not be saved.</summary>
    public static bool Save(ConfigFile? config, bool keepShown, out string error)
    {
        if (config is null)
        {
            error = ShaperLocale.Get("ops.held.settings_not_loaded");
            return false;
        }
        return config.TrySet(SettingKey, keepShown, out error);
    }
}
