using Kiln;

namespace KilnShaper.Panel;

/// <summary>Shared chrome and client-only onboarding. The ring owns its art; admin navigation lives in a child card
/// on its existing input surface, so a second window can never steal the ring's focus (or vice versa).</summary>
public sealed partial class ShaperPanel
{
    private readonly UiKit chromeKit = new();
    internal PanelHelpProgress? HelpProgress { get; set; }
    private long retryHelpSaveAt;
    private float? chromeAlpha;
    private bool chromeWatching;

    private void TickChrome()
    {
        if (!chromeWatching) { Ui.Frame += PanelChrome.ObserveCapture; chromeWatching = true; }
        float alpha = PanelChrome.BackgroundAlpha(Ui.Themes.Player);
        if (chromeAlpha is { } previous && previous != alpha)
        {
            // Options are immutable. Re-create reading surfaces when the player raises/lowers their opacity setting.
            card?.Dispose(); flyout?.Dispose(); paletteWindow?.Dispose(); card = flyout = paletteWindow = null;
            paletteViewport = default;  // where they were stays: Kiln remembers it
        }
        chromeAlpha = alpha;
        HelpProgress ??= new(ReadHelp, WriteHelp);
        var steam = SteamMessages.Status;
        HelpProgress.Player = (steam.Flags & SteamMessagesFlags.HasIdentity) != 0 ? steam.LocalSteamId : 0;
        _ = HelpProgress.Visible; // Load on the client tick, never during drawing.
        ObserveHelpUse();
        if (UiGameLook.Available && Clock() - cardScaleReadAt >= 1000)
        {
            cardScaleReadAt = Clock();
            ReadCardScale(KilnMatchesGameScale());
        }
        if (Clock() >= retryHelpSaveAt)
        {
            try { HelpProgress.Flush(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Message = ShaperLocale.Get("panel.help.not_saved") + " " + e.Message;
                retryHelpSaveAt = Clock() + 30_000;
            }
        }
    }

    // Kiln's "Match the game's UI scale" decides which scale the cards draw at. An open card says so itself (PlaceCard); with
    // none open the side panel, which keeps clear of where the cards open, goes by the setting (a switch showed only once a
    // card had opened).
    private long cardScaleReadAt = long.MinValue / 2;
    internal bool CardsAtDpi => sideCardsAtDpi;
    /// <param name="matches">Kiln's setting; null: this Kiln doesn't say (what the last card showed stays).</param>
    internal void ReadCardScale(bool? matches)
    {
        lock (gate) if (matches is { } on && (!State.Open || Palette.Open)) sideCardsAtDpi = !on;
    }
    private static bool? KilnMatchesGameScale()
    {
        try { return Config.Find("game-look-client")?.Get("matchGameUiScale") as bool?; }
        catch (KeyNotFoundException) { return null; }
    }

    internal void ObserveHelpUse()
    {
        if (job is { Variants.Count: > 0 } || armedTool is not null || HasPreview) HelpProgress?.Complete();
    }

    private void DisposeChrome()
    {
        if (chromeWatching) Ui.Frame -= PanelChrome.ObserveCapture;
        chromeWatching = false; PanelChrome.ForgetCapture();
    }

    private static string HelpFile => Path.Combine(Config.Directory, "kiln-shaper", "ui-help.json");
    private static string? ReadHelp() => File.Exists(HelpFile) ? File.ReadAllText(HelpFile) : null;
    private static void WriteHelp(string json) => WriteFile(HelpFile, json);
    private static void WriteFile(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path + ".tmp", text);
        File.Move(path + ".tmp", path, overwrite: true);
    }

    // Which windows the player placed (PanelPlacedFile): read when the windows are made, written on the tick when it changes.
    private string? placedText;
    private (bool Card, bool Materials, bool Moved)? placedSaved; // what the file says: its text is made only on a change
    private long retryPlacedAt;
    private static string PlacedFile => Path.Combine(Config.Directory, "kiln-shaper", "ui-windows.txt");
    private static string ReadPlaced()
    {
        try { return File.Exists(PlacedFile) ? File.ReadAllText(PlacedFile) : ""; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }

    private void SavePlaced()
    {
        if (placedText is null || cardPlace is null || flyoutPlace is null || Clock() < retryPlacedAt) return;
        var placed = (!cardPlace.Following, !flyoutPlace.Following, cardPlace.Moved);
        if (placed == placedSaved) return;
        string now = PanelPlacedFile.Text(placed.Item1, placed.Item2, placed.Moved);
        if (now == placedText) { placedSaved = placed; return; }
        try { WriteFile(PlacedFile, now); placedText = now; placedSaved = placed; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { retryPlacedAt = Clock() + 30_000; }
    }

    partial void DrawPaletteChrome(UiDraw ui)
    {
        if (!ui.HasLayout || !UiWidgets.Available) return;
        using var look = ui.Look(UiStyle.Game);
        var k = chromeKit.Begin(ui);
        var b = PanelChromeLayout.Navigation(ui.Width, ui.Height, ui.Scale);
        k.Rect(b.X, b.Y, b.Right, b.Bottom, PanelArt.Surface(PanelChrome.BackgroundAlpha(Ui.Themes.Player)));
        k.Rect(b.X, b.Y, b.Right, b.Bottom, k.TokenColor(UiToken.Edge), Math.Max(1, k.U(1)));
        float pad = k.U(12);
        PanelLayout.RegionAt(ui, k, "##chrome.navigation", new(b.X + pad, b.Y + pad, b.Width - 2 * pad, b.Height - 2 * pad), () =>
        {
            ui.Text(ShaperLocale.Get("panel.help.world_tools"));
            if (PanelTabContainer.Navigation(ui, k, job?.Id, session.Grant, vertical: true) is { } chosen) OpenJob(chosen);
            DrawFirstUseHelp(ui, k);
        });
    }

    private void DrawCardNavigation(UiDraw ui, UiKit k)
    {
        if (PanelTabContainer.Navigation(ui, k, job?.Id, session.Grant, compact: CompactCard) is { } chosen) OpenJob(chosen);
    }

    private void DrawFirstUseHelp(UiDraw ui, UiKit k)
    {
        if (!showTips || HelpProgress is not { Visible: true }) return;
        ui.SectionDivider(ShaperLocale.Get("panel.pick_tool"));
        PanelLayout.Note(ui, ShaperLocale.Get("panel.help.first_use", ShaperLocale.Key("tools"), ShaperLocale.Key("cards"), ShaperLocale.Key("settings")));
        if (PanelLayout.Button(ui, k, ShaperLocale.Get("panel.help.got_it") + "##help.dismiss")) HelpProgress.Complete();
    }

    private void DrawHome(UiDraw ui, UiKit k)
    {
        var area = k.ContentArea;
        PanelLayout.Region(ui, k, "##chrome.home", area.Width, area.Height, () =>
        {
            ui.Text("KILN SHAPER");
            if (PanelLayout.Button(ui, k, ShaperLocale.Get("panel.pick_tool") + "##home.tools", UiButtonKind.Primary, compact: false)) Palette.Browse();
            DrawCardNavigation(ui, k);
            DrawFirstUseHelp(ui, k);
            if (!session.Grant.CanUse) PanelLayout.Note(ui, session.Grant.Text);
        });
    }
}
