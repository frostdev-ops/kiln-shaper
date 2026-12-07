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

    /// <summary>A reading surface Kiln remembers (Nexus 484): it opens where the player left it, at the size they gave it,
    /// across closing, tool changes and game starts. <paramref name="first"/> is where it opens before anything is remembered
    /// (Shaper's layout on a 1920 × 1080 display; PanelPlacement fits it to the real display on that first open).</summary>
    internal static UiWindowOptions Window(PanelSpot first, string placementId, UiPlayerLook player) =>
        Window(first.Width, first.Height, placementId, player) with { Position = (first.X, first.Y), RememberPlacement = true };

    private const float ReferenceWidth = 1920, ReferenceHeight = 1080;

    /// <summary>The card's first place, before Kiln remembers one.</summary>
    internal static PanelSpot CardSpot(float cardWidth, float cardHeight) => PanelSpot.Of(
        PanelChromeLayout.Options(ReferenceWidth, ReferenceHeight, 1, cardWidth, cardHeight, false).Card, ReferenceWidth, ReferenceHeight, 1);

    /// <summary>The material picker's first place, before Kiln remembers one.</summary>
    internal static PanelSpot FlyoutSpot(float cardWidth, float cardHeight) => PanelSpot.Of(
        PanelChromeLayout.Options(ReferenceWidth, ReferenceHeight, 1, cardWidth, cardHeight, true).Flyout, ReferenceWidth, ReferenceHeight, 1);

    internal static float BackgroundAlpha(UiPlayerLook player) => player.Look == UiLook.Translucent && float.IsFinite(player.Background)
        ? Math.Clamp(player.Background, .85f, 1f) : 1f;

    internal static SelectionStyle Outline(SelectionStyle style, bool cardOpen, bool menuOpen, bool playHudShown) =>
        cardOpen || menuOpen || !playHudShown ? SelectionStyle.Hidden : style;
}
