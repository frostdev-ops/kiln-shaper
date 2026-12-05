using Kiln;
using KilnShaper.Tools;

namespace KilnShaper.Panel;

/// <summary>Shared reading surfaces. The transparent palette input window is not a reading surface.</summary>
internal static class PanelChrome
{
    private static volatile bool overlayCaptured;
    internal static bool OverlayCaptured => overlayCaptured;
    internal static void ObserveCapture(UiDraw ui) => overlayCaptured = ui.Capturing;
    internal static void ForgetCapture() => overlayCaptured = false;
    internal static UiWindowOptions Window(float width, float height, string placementId, UiPlayerLook player) => new()
    {
        Interactive = true, Backdrop = false, TitleBar = false, StartOpen = false,
        Width = width, Height = height, PlacementId = placementId,
        Style = UiStyle.Game, BackgroundAlpha = BackgroundAlpha(player),
    };

    internal static float BackgroundAlpha(UiPlayerLook player) => player.Look == UiLook.Translucent && float.IsFinite(player.Background)
        ? Math.Clamp(player.Background, .85f, 1f) : 1f;

    internal static SelectionStyle Outline(SelectionStyle style, bool cardOpen, bool menuOpen, bool playHudShown) =>
        cardOpen || menuOpen || !playHudShown ? SelectionStyle.Hidden : style;
}
