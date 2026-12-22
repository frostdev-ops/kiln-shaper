using Kiln;
using Kiln.TestKit;
using KilnShaper.Client;
using KilnShaper.Panel;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>The side panel's windows are locked against the player's drag and resize where the running Kiln can (33.25), and as
/// before where it can't. The tests build against 33.7's test kit; those that need a Kiln with the lock run once it is newer.</summary>
public sealed class SidePanelLockTests : IDisposable
{
    public SidePanelLockTests() => ShaperTextScale.Use(null);
    public void Dispose() => ShaperTextScale.Use(null);

    private sealed class LockMod : Mod;

    // ---------------------------------------------------------------- finding the options

    private sealed record Both { public bool Movable { get; init; } = true; public bool Resizable { get; init; } = true; public float Width { get; init; } = 3; }
    private sealed record OnlyOne { public bool Resizable { get; init; } = true; }
    private sealed record OtherKind { public int Movable { get; init; } public bool Resizable { get; init; } = true; }
    private sealed record ReadOnly { public bool Movable => true; public bool Resizable => true; }
    private sealed record Refuses { public bool Movable { get => true; init => throw new NotSupportedException(); } public bool Resizable { get; init; } = true; }
    private sealed record NeedsMore(int Size) { public bool Movable { get; init; } = true; public bool Resizable { get; init; } = true; }

    [Fact]
    public void The_lock_is_found_by_name_and_only_when_both_options_take_it()
    {
        var options = new Both();
        var found = WindowLock.Find(typeof(Both));
        Assert.Equal(["Movable", "Resizable"], found.Select(o => o.Name));
        Assert.True(options.Movable && options.Resizable); // tried on an instance of its own
        foreach (var type in new[] { typeof(OnlyOne), typeof(OtherKind), typeof(ReadOnly), typeof(Refuses), typeof(NeedsMore), typeof(object), typeof(IDisposable) })
            Assert.Empty(WindowLock.Find(type));
    }

    [Fact]
    public void Both_side_windows_are_locked_where_Kiln_can_and_Shaper_s_cards_never_are()
    {
        bool can = typeof(UiWindowOptions).GetProperty("Movable") is not null;
        Assert.Equal(can, WindowLock.Available);
        static bool Locked(UiWindowOptions o) => new[] { "Movable", "Resizable" }.All(name => o.GetType().GetProperty(name)?.GetValue(o) is false);
        foreach (bool interactive in new[] { false, true })
        {
            var side = ShaperPanel.SideOptions(interactive, null);
            Assert.Equal(can, Locked(side));
            Assert.False(side.RememberPlacement); // docked: Kiln has no place of its own to give back ("Clear UI placement" leaves it be)
            Assert.Equal(interactive, side.Interactive);
        }
        var look = new UiPlayerLook(UiLook.Game, null, 1, 1, 1);
        Assert.False(Locked(PanelChrome.Window(PanelChrome.CardSpot(488, 576), "kiln-shaper.card", look)));
        Assert.False(Locked(PanelChrome.Window(PanelChrome.FlyoutSpot(488, 576), "kiln-shaper.materials", look)));
    }

    // ---------------------------------------------------------------- the corners

    [Fact]
    public void A_locked_panel_has_no_resize_corners_to_keep_clear_of_and_still_fits()
    {
        var words = SideWords.Read("F2");
        int roomier = 0;
        foreach (var (w, h) in new[] { (1920f, 1080f), (1280f, 720f), (2560f, 1600f) })
        foreach (float dpi in new[] { 100f, 200f, 300f })
        foreach (float text in new[] { 1f, 1.4f })
        foreach (var dock in new[] { SideDock.Right, SideDock.Left })
        {
            var m = new SidePanelEchoTests.KilnModel(w, h, dpi);
            var input = m.Input(text, dock, false, SideTab.Terrain, new(false, 0, false), true);
            var free = m.Build(input, words, [], null);
            var locked = m.Build(input with { SizeLocked = true }, words, [], null);
            string where = $"{m} text {text} {dock}";
            SidePanelTests.CheckFits(locked, where);
            SidePanelTests.CheckNothingCut(locked, where);
            Assert.True(locked.Footer.Height <= free.Footer.Height && locked.Window.Height - locked.Footer.Height >= free.Window.Height - free.Footer.Height - 1, where);
            if (locked.Footer.Height < free.Footer.Height) roomier++;
        }
        Assert.True(roomier > 0);
    }

    // ---------------------------------------------------------------- Kiln's own placement code

    private static readonly (float W, float H, float Dpi)[] Screens = [(1920, 1080, 100), (1280, 720, 300), (2560, 1600, 200), (3840, 2160, 150)];

    private static SidePanelLayout Layout(HarnessUiPlacement ui, float text = 1, bool folded = false)
    {
        var m = new SidePanelEchoTests.KilnModel(ui.ViewportWidth, ui.ViewportHeight, ui.Scale * 100);
        var input = m.Input(text, SideDock.Right, folded, SideTab.Terrain, new(false, 0, false), false) with { SizeLocked = WindowLock.Available };
        return m.Build(input, SideWords.Read("F2"), [], null);
    }

    private static void Screen(HarnessUiPlacement ui, (float W, float H, float Dpi) screen)
    {
        (ui.ViewportWidth, ui.ViewportHeight) = (screen.W, screen.H);
        ui.Scale = new SidePanelEchoTests.KilnModel(screen.W, screen.H, screen.Dpi).Dpi;
    }

    /// <summary>One overlay frame of a side window as DrawSide plays it: Kiln draws it, PlaceSide docks it. How far off it was.</summary>
    private static float Frame(HarnessUiPlacement ui, ShaperPanel panel, UiWindow window, UiWindow twin, SidePanelLayout l)
    {
        Assert.NotNull(ui.Frame(window));
        float off = ShaperPanel.SideOff(PanelPlacement.Drawn(window.Placement, ui.ViewportWidth, ui.ViewportHeight, ui.Scale)!.Value, SidePanelLayout.WindowRect(l));
        panel.PlaceSide(ui.ViewportWidth, ui.ViewportHeight, ui.Scale, window, twin, l);
        return off;
    }

    private static void With(Action<HarnessUiPlacement, ShaperPanel, UiWindow, UiWindow> test)
    {
        using var kiln = new KilnHarness();
        var mod = kiln.Load<LockMod>(new ModManifest("shaper-side-lock"));
        kiln.Step();
        using var panel = new ShaperPanel(new PanelSessionTests.Session());
        kiln.As(mod, () =>
        {
            var (view, input) = panel.MakeSideWindows();
            test(kiln.UiPlacement, panel, view, input);
            view.Dispose(); input.Dispose();
        });
    }

    [Fact]
    public void The_panel_is_docked_a_frame_later_after_a_new_screen_scale_Text_size_or_fold() => With((ui, panel, view, input) =>
    {
        view.Open = true;
        foreach (var screen in Screens)
        foreach (var (text, folded) in new[] { (1f, false), (1.4f, false), (1f, true) })
        {
            Screen(ui, screen);
            var l = Layout(ui, text, folded);
            var at = SidePanelLayout.WindowRect(l);
            Assert.True(at.X >= 0 && at.Y >= 0 && at.Right <= screen.W && at.Bottom <= screen.H, $"{screen}: {at} off screen"); // never bigger than the screen
            Frame(ui, panel, view, input, l);
            for (int frame = 0; frame < 6; frame++) Assert.True(Frame(ui, panel, view, input, l) <= 1, $"{screen} {text} {folded}, frame {frame}");
        }
    });

    [Fact]
    public void A_window_pulled_away_goes_back_on_its_own() => With((ui, panel, view, input) =>
    {
        // before Kiln 33.25 a drag does this; with the lock only another window of its dock group can
        view.Open = true;
        var l = Layout(ui);
        for (int frame = 0; frame < 3; frame++) Frame(ui, panel, view, input, l);
        ui.PlayerPlaces(view, .4f, .4f, 500, 300);
        Assert.True(Frame(ui, panel, view, input, l) > 100);
        for (int frame = 0; frame < 4; frame++) Frame(ui, panel, view, input, l); // PlaceSide gives a place it has just given three frames
        Assert.True(Frame(ui, panel, view, input, l) <= 1);
    });

    [Fact]
    public void A_locked_window_shown_for_the_first_time_or_made_again_opens_where_the_panel_is()
    {
        Assert.SkipUnless(WindowLock.Available, "needs a test kit of Kiln 0.2.0-dev.33.25 or newer");
        With((ui, panel, view, input) =>
        {
            view.Open = true;
            var l = Layout(ui);
            for (int frame = 0; frame < 3; frame++) Frame(ui, panel, view, input, l);
            view.Open = false; input.Open = true;                  // F2 for the first time in this game start
            Assert.True(Frame(ui, panel, input, view, l) <= 1);
            input.Open = false; view.Open = true;                  // and back
            Assert.True(Frame(ui, panel, view, input, l) <= 1);
            var (again, other) = panel.MakeSideWindows();          // another opacity in Kiln's settings
            again.Open = true;
            Assert.True(Frame(ui, panel, again, other, l) <= 1);
            again.Open = false; other.Open = true;
            Assert.True(Frame(ui, panel, other, again, l) <= 1);
            again.Dispose(); other.Dispose();
        });
    }
}
