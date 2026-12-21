using Kiln;
using KilnShaper.Client;

namespace KilnShaper.Panel;

/// <summary>Which edge of the screen the side panel docks to.</summary>
internal enum SideDock { Right, Left }

/// <summary>The side panel's two tabs: the ground tools, and the player's saved blueprints.</summary>
internal enum SideTab { Terrain, Blueprints }

/// <summary>What the side panel shows: nothing, its folded edge tab, or the whole panel.</summary>
internal enum SideShow { Hidden, Tab, Panel }

/// <summary>What the side panel's rules read, once per tick.</summary>
/// <param name="ModeOn">Shaper mode is on (and not paused by a game screen).</param>
/// <param name="SettingOn">The player's "Side panel: On" (Settings → Display).</param>
/// <param name="CanUse">The server lets the player use Shaper.</param>
/// <param name="MenuOpen">Kiln's own menu is open over everything.</param>
/// <param name="Folded">The player folded the panel to its edge tab.</param>
/// <param name="CardOpen">A Shaper card (or the material picker) is open: Kiln already gives the player a free pointer.</param>
/// <param name="RingOpen">The tool ring is open: it keeps its own full-screen input surface.</param>
/// <param name="Focus">The player pressed the side panel's key ("Use the side panel", F2) to use it.</param>
internal readonly record struct SidePanelInputs(bool ModeOn, bool SettingOn, bool CanUse, bool MenuOpen, bool Folded,
    bool CardOpen, bool RingOpen, bool Focus);

/// <summary>The side panel this tick: what it shows, and whether it takes clicks (an Interactive window) or is only a picture
/// (a window that never takes input).</summary>
internal readonly record struct SidePanelState(SideShow Show, bool Clickable);

/// <summary>The side panel's pointer scheme (out/side-panel/STATUS.md). While the player plays, the panel is a picture: a Kiln
/// window made with <c>Interactive = false</c>, which never takes the mouse or a key, so brushing and looking around are
/// untouched. It takes clicks only while the pointer is already free because of Shaper (a card or the material picker is
/// open), or after the player pressed its own key (F2 by default, Kiln's Keys page). The tool ring keeps its own input surface,
/// so the panel stays a picture while the ring is open. Pure: the panel and the host tests use the same answers.</summary>
internal static class SidePanelRules
{
    /// <summary>The panel's state for these inputs.</summary>
    public static SidePanelState Decide(in SidePanelInputs i)
    {
        if (!i.ModeOn || !i.SettingOn || !i.CanUse || i.MenuOpen) return new(SideShow.Hidden, false);
        bool clickable = !i.RingOpen && (i.CardOpen || i.Focus);
        return new(i.Folded ? SideShow.Tab : SideShow.Panel, clickable);
    }

    /// <summary>Whether the panel's key may free the pointer for the panel now. Never during a stroke (a mouse button of
    /// Shaper's held down, the eyedropper held), never with the ring open, never outside Shaper mode or with the panel off.</summary>
    public static bool MayFocus(bool modeOn, bool settingOn, bool canUse, bool ringOpen, bool stroking) =>
        modeOn && settingOn && canUse && !ringOpen && !stroking;

    /// <summary>The side panel's key on Kiln's Keys page ("Use the side panel").</summary>
    public const string KeyId = "kiln-shaper.side_panel";

    /// <summary>Its default: a key neither Shaper (T, Tab, G, Enter, Esc, Delete, Q, R, M, 1–8, Ctrl+Z/Y/C/X/V, the wheel,
    /// the middle button, F6), Kiln (F7, F8, F9) nor the game (WASD, Space, Shift, Ctrl, C, E, I, V, B, Q, X, Y, Tab, 1–6, M)
    /// uses. Alt is Shaper's strength key with the wheel, so not Alt.</summary>
    public const string DefaultKey = "F2";

    /// <summary>side-panel-fit (Echo D. Void): the key that shows or hides the panel (Settings → Display → Side panel: On ·
    /// Off, saved), on Kiln's Keys page as "Shaper: show or hide the side panel". Only in Shaper mode.</summary>
    public const string ShowKeyId = "kiln-shaper.side_panel.show";

    /// <summary>Its default: Shift with the panel's own key. Kiln matches a key's modifiers exactly (KeyBindings: F2 alone
    /// does not fire on Shift+F2, nor Shift+F2 on F2), and nothing of Shaper's, Kiln's or the game's is on Shift+F2.</summary>
    public const string ShowDefaultKey = "Shift+F2";
}

/// <summary>The side panel's three choices in the client settings file (kiln-shaper-client.json): on or off, which edge, and
/// folded. Saving is tick-thread only (<c>ConfigFile.TrySet</c>).</summary>
internal static class SidePanelSettings
{
    public const string OnKey = "sidePanel", LeftKey = "sidePanelLeft", FoldedKey = "sidePanelFolded";

    /// <summary>The three choices in <paramref name="settings"/> (defaults when null: on, right, open).</summary>
    public static (bool On, SideDock Dock, bool Folded) Read(ShaperClientSettings? settings) => settings is null
        ? (true, SideDock.Right, false)
        : (settings.SidePanel, settings.SidePanelLeft ? SideDock.Left : SideDock.Right, settings.SidePanelFolded);

    /// <summary>Saves one choice. False with the reason when the settings file isn't loaded or refused it.</summary>
    public static bool Save(ConfigFile? config, string key, bool value, out string error)
    {
        if (config is null) { error = ShaperLocale.Get("panel.settings.file_not_loaded"); return false; }
        return config.TrySet(key, value, out error);
    }
}
