using Kiln;
using KilnShaper.Panel;
using Xunit;
using Kiln.TestKit;

namespace KilnShaper.Tests;

/// <summary>Nexus 484 (1.4.1): the tool window and the material picker stay where the player put them, at the size they
/// gave them, across closing and reopening, tool changes and game starts. Shaper places a window only while the player has
/// not moved or resized it, and after a display change only pulls it back on screen.</summary>
public sealed class PanelPlacementTests
{
    // a 1600 × 900 display at 150 %: the layout fits the card under the screen's top band, unlike the 1080p first place
    private const float W = 1600, H = 900, S = 1.5f;
    private static readonly PanelSpot CardOptions = PanelChrome.CardSpot(488, 576);
    private static readonly PanelSpot FlyoutOptions = PanelChrome.FlyoutSpot(488, 576);

    private static ShaperRect Card(int height = 576, bool flyout = false, float w = W, float h = H, float s = S) =>
        PanelChromeLayout.Options(w, h, s, 488, height, flyout).Card;

    /// <summary>A card Shaper placed on its first open (no remembered placement: Kiln drew the window's options).</summary>
    private static PanelPlacement Placed(out ShaperRect at)
    {
        var p = new PanelPlacement(CardOptions);
        at = Card();
        Assert.Equal(at, p.Decide(CardOptions.Pixels(W, H, S), at, W, H, S, false));
        Assert.Null(p.Decide(at, at, W, H, S, false));
        return p;
    }

    [Fact]
    public void The_first_open_places_the_card_where_Shaper_lays_it_out()
    {
        var p = Placed(out var at);
        Assert.True(p.Following);
        Assert.Null(p.Decide(at, at, W, H, S, false));
    }

    [Fact]
    public void A_reopen_keeps_where_the_player_moved_and_sized_the_card()
    {
        var p = Placed(out _);
        var player = new ShaperRect(140, 100, 700, 700);
        Assert.Null(p.Decide(player, Card(), W, H, S, playerHolds: true));          // the drag itself
        Assert.Null(p.Decide(player, Card(), W, H, S, false));                     // let go: the player's
        Assert.False(p.Following);
        // closed and opened again: Kiln shows the remembered rect, Shaper leaves it (also when the flyout's layout differs)
        for (int frame = 0; frame < 3; frame++) Assert.Null(p.Decide(player, Card(), W, H, S, false));
        Assert.Null(p.Decide(player, Card(flyout: true), W, H, S, false));
    }

    [Fact]
    public void A_tool_change_keeps_the_players_size()
    {
        var p = Placed(out _);
        var resized = Card() with { Height = 300 };                               // smaller than any tool wants
        Assert.Null(p.Decide(resized, Card(), W, H, S, false));                   // no grip flag: told by the bounds alone
        Assert.Null(p.Decide(resized, Card(300), W, H, S, false));                // the welcome card's height
        Assert.Null(p.Decide(resized, PanelChromeLayout.Options(W, H, S, 900, 576, false).Card, W, H, S, false)); // Blueprints
    }

    [Fact]
    public void An_untouched_card_still_follows_each_tools_size()
    {
        var p = Placed(out _);
        var welcome = Card(300);
        Assert.NotEqual(Card(), welcome);
        Assert.Equal(welcome, p.Decide(Card(), welcome, W, H, S, false));
        Assert.Null(p.Decide(welcome, welcome, W, H, S, false));
        Assert.True(p.Following);
    }

    [Fact]
    public void A_game_start_keeps_the_remembered_placement()
    {
        var p = new PanelPlacement(CardOptions, playerPlaced: true);
        var remembered = new ShaperRect(900, 60, 620, 800);
        Assert.Null(p.Decide(remembered, Card(), W, H, S, false));
        Assert.Null(p.Decide(remembered, Card(300), W, H, S, false));
        Assert.False(p.Following);
    }

    [Fact]
    public void A_smaller_display_pulls_the_card_back_on_screen_at_the_players_size()
    {
        var p = Placed(out _);
        var player = new ShaperRect(1000, 300, 500, 520);
        Assert.Null(p.Decide(player, Card(), W, H, S, false));
        // 1280 x 720: the window keeps its pixels, now past the right and bottom edges
        var back = p.Decide(player, Card(w: 1280, h: 720, s: 1), 1280, 720, 1, false);
        Assert.Equal(new ShaperRect(780, 200, 500, 520), back);
        Assert.False(p.Following);                                                  // still the player's
        Assert.Null(p.Decide(back!.Value, Card(300, w: 1280, h: 720, s: 1), 1280, 720, 1, false));
    }

    [Fact]
    public void A_card_bigger_than_the_new_display_is_shrunk_to_fit()
    {
        var p = new PanelPlacement(CardOptions, playerPlaced: true);
        var big = new ShaperRect(50, 20, 1500, 860);
        Assert.Null(p.Decide(big, Card(), W, H, S, false));
        Assert.Equal(new ShaperRect(0, 0, 1280, 720), p.Decide(big, Card(w: 1280, h: 720, s: 1), 1280, 720, 1, false));
    }

    [Fact]
    public void A_card_the_player_drags_partly_off_screen_is_left_there()
    {
        var p = Placed(out _);
        var off = new ShaperRect(1300, 400, 600, 700);
        Assert.Null(p.Decide(off, Card(), W, H, S, playerHolds: true));
        Assert.Null(p.Decide(off, Card(), W, H, S, false));
    }

    [Fact]
    public void An_untouched_card_is_laid_out_again_for_a_new_display()
    {
        var p = Placed(out var at);
        var small = Card(w: 1280, h: 720, s: 1);
        Assert.NotEqual(at, small);
        Assert.Equal(small, p.Decide(at, small, 1280, 720, 1, false));
        Assert.True(p.Following);
    }

    [Fact]
    public void What_Kiln_drew_after_Shaper_placed_it_stays_Shaper_s()
    {
        var p = new PanelPlacement(CardOptions);
        var at = Card();
        p.Decide(CardOptions.Pixels(W, H, S), at, W, H, S, false);
        var kept = at with { X = at.X + 7, Height = at.Height - 5 };              // Kiln kept it inside, ImGui rounded it
        Assert.Null(p.Decide(kept, at, W, H, S, false));
        Assert.True(p.Following);
        Assert.Equal(Card(300), p.Decide(kept, Card(300), W, H, S, false));
    }

    [Fact]
    public void A_flyout_reopen_keeps_where_the_player_put_it()
    {
        var card = Card(flyout: true);
        var p = new PanelPlacement(FlyoutOptions);
        var beside = PanelChromeLayout.Options(W, H, S, 488, 576, true).Flyout;
        Assert.Equal(beside, p.Decide(FlyoutOptions.Pixels(W, H, S), beside, W, H, S, false));
        Assert.Null(p.Decide(beside, beside, W, H, S, false));
        var player = new ShaperRect(1000, 100, 600, 700);
        Assert.Null(p.Decide(player, beside, W, H, S, playerHolds: true));
        // closed, another slot clicked, opened again (also beside a card the player moved since)
        Assert.Null(p.Decide(player, beside, W, H, S, false));
        Assert.Null(p.Decide(player, PanelChromeLayout.FlyoutBeside(card with { X = 300 }, W, H, S), W, H, S, false));
    }

    [Fact]
    public void Both_windows_are_remembered_by_Kiln_and_open_first_where_Shaper_lays_them_out()
    {
        var look = new UiPlayerLook(UiLook.Game, null, 1, 1, 1);
        var card = PanelChrome.Window(CardOptions, "kiln-shaper.card", look);
        var flyout = PanelChrome.Window(FlyoutOptions, "kiln-shaper.materials", look);
        Assert.True(card.RememberPlacement);
        Assert.True(flyout.RememberPlacement);
        Assert.Equal("kiln-shaper.card", card.PlacementId);
        Assert.Equal((CardOptions.X, CardOptions.Y), card.Position);
        Assert.Equal(CardOptions.Width, card.Width);
        Assert.Equal(CardOptions.Height, card.Height);
        var at = PanelChromeLayout.Options(1920, 1080, 1, 488, 576, false).Card;
        var first = CardOptions.Pixels(1920, 1080, 1);                   // through fractions of the screen and back
        Assert.True(MathF.Abs(at.X - first.X) + MathF.Abs(at.Y - first.Y) + MathF.Abs(at.Width - first.Width) + MathF.Abs(at.Height - first.Height) < .01f, $"{at} {first}");
    }

    [Fact]
    public void Windows_made_again_for_another_opacity_keep_their_first_place()
    {
        using var panel = new ShaperPanel(new PanelSessionTests.Session()) { Clock = () => 1000, EscapeToast = _ => { } };
        Assert.True(panel.OpenJob("fill"));
        var first = panel.FirstSpots();
        Assert.True(panel.OpenJob("blueprints"));                        // a wider card
        Assert.Equal(first, panel.FirstSpots());
    }

    [Fact]
    public void A_card_the_player_placed_whose_place_Kiln_forgot_is_Shaper_s_again()
    {
        // ui-placement.json deleted: Kiln draws the window's options, though Shaper's file still says the player placed it
        var p = new PanelPlacement(CardOptions, playerPlaced: true);
        Assert.False(p.Following);
        Assert.Equal(Card(), p.Decide(CardOptions.Pixels(W, H, S), Card(), W, H, S, false));
        Assert.True(p.Following);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Kiln_s_Clear_UI_placement_gives_the_card_back_to_Shaper(bool playerMoved)
    {
        // Kiln 0.2.0-dev.33.14: the button in Shaper's settings puts its windows back at their options, open or closed
        var p = Placed(out var at);
        if (playerMoved)
        {
            var player = new ShaperRect(140, 100, 700, 700);
            Assert.Null(p.Decide(player, Card(), W, H, S, playerHolds: true));
            Assert.Null(p.Decide(player, Card(), W, H, S, false));
            Assert.False(p.Following);
        }
        var reset = CardOptions.Pixels(W, H, S);
        Assert.Equal(at, p.Decide(reset, at, W, H, S, false));                    // laid out again, also where it was before
        Assert.True(p.Following);                                                 // and ui-windows.txt forgets it
        Assert.Null(p.Decide(at, at, W, H, S, false));
        var blueprints = PanelChromeLayout.Options(W, H, S, 900, 576, false).Card;
        Assert.Equal(blueprints, p.Decide(at, blueprints, W, H, S, false));       // the next tool gets its size
        Assert.Null(p.Decide(blueprints, blueprints, W, H, S, false));
        Assert.Null(p.Decide(blueprints, blueprints, W, H, S, false));            // once, not every frame
    }

    // ---- the card is as tall as its content: a card the player only moved keeps its place and still takes each tool's size ----

    private static PanelPlacement MovedCard(out ShaperRect at, float x = 700, float y = 200)
    {
        var p = PanelPlacement.ForCard(CardOptions, "");
        Assert.Equal(Card(300), p.Decide(CardOptions.Pixels(W, H, S), Card(300), W, H, S, false));
        Assert.Null(p.Decide(Card(300), Card(300), W, H, S, false));
        at = Card(300) with { X = x, Y = y };
        Assert.Null(p.Decide(at, Card(300), W, H, S, playerHolds: true));
        Assert.Null(p.Decide(at, Card(300), W, H, S, false));
        Assert.False(p.Following);
        Assert.True(p.Moved && p.GivesSize);
        return p;
    }

    [Fact]
    public void A_card_the_player_only_moved_stays_there_and_takes_each_tools_size()
    {
        var p = MovedCard(out var at);
        var taller = at with { Height = Card(360).Height };
        Assert.Equal(taller, p.Decide(at, Card(360), W, H, S, false));
        Assert.Null(p.Decide(taller, Card(360), W, H, S, false));
        Assert.Null(p.Decide(taller, Card(360), W, H, S, false));                 // once, not every frame
        Assert.Equal(at, p.Decide(taller, Card(300), W, H, S, false));             // and back
        Assert.Null(p.Decide(at, Card(300), W, H, S, false));
        // moved again: the new place counts
        var there = at with { X = 60 };
        Assert.Null(p.Decide(there, Card(300), W, H, S, false));
        Assert.Equal(there with { Height = Card(360).Height }, p.Decide(there, Card(360), W, H, S, false));
        Assert.False(p.Following);
    }

    [Fact]
    public void A_moved_card_near_the_bottom_goes_up_only_while_a_tall_tool_needs_it()
    {
        var p = MovedCard(out var at, y: 440);                                     // 450 pixels tall on a 900 pixel screen
        var up = p.Decide(at, Card(400), W, H, S, false)!.Value;
        Assert.Equal(H, up.Bottom);
        Assert.Equal(at.X, up.X);
        Assert.Null(p.Decide(up, Card(400), W, H, S, false));
        Assert.Equal(at, p.Decide(up, Card(300), W, H, S, false));                 // the player's place, not where the tall one was
    }

    [Fact]
    public void A_moved_card_the_player_then_resizes_keeps_their_size()
    {
        var p = MovedCard(out var at);
        var sized = at with { Height = 700 };
        Assert.Null(p.Decide(sized, Card(300), W, H, S, playerHolds: true));
        Assert.Null(p.Decide(sized, Card(300), W, H, S, false));
        Assert.False(p.Following || p.Moved || p.GivesSize);
        Assert.Null(p.Decide(sized, Card(400), W, H, S, false));
    }

    [Fact]
    public void Clear_UI_placement_also_forgets_a_moved_card()
    {
        var p = MovedCard(out _);
        Assert.Equal(Card(300), p.Decide(CardOptions.Pixels(W, H, S), Card(300), W, H, S, false));
        Assert.True(p.Following);
        Assert.False(p.Moved);
    }

    [Fact]
    public void A_game_start_knows_a_moved_card_from_a_resized_one_and_older_versions_still_read_the_file()
    {
        string file = PanelPlacedFile.Text(card: true, materials: true, cardMoved: true);
        Assert.True(PanelPlacedFile.Has(file, "card") && PanelPlacedFile.Has(file, "materials"));   // all 1.7 asks
        var at = new ShaperRect(700, 200, 488 * S, 333 * S);
        var moved = PanelPlacement.ForCard(CardOptions, file);
        Assert.True(moved.Moved);
        Assert.Equal(at with { Height = Card(300).Height }, moved.Decide(at, Card(300), W, H, S, false));
        // a file from 1.7 says only "card": one of the sizes its cards had means the player never resized it
        var old = PanelPlacement.ForCard(CardOptions, "card\n");
        Assert.Equal(at with { Height = Card(300).Height }, old.Decide(at with { Height = 560 * S }, Card(300), W, H, S, false));
        Assert.True(old.Moved);
        var sized = PanelPlacement.ForCard(CardOptions, "card\n");
        Assert.Null(sized.Decide(at, Card(300), W, H, S, false));
        Assert.False(sized.GivesSize);
        // the material picker keeps the old rule: a moved one is all the player's
        var picker = new PanelPlacement(FlyoutOptions, playerPlaced: true);
        Assert.Null(picker.Decide(at with { Y = 40, Height = 560 * S }, Card(300), W, H, S, false));
        Assert.False(picker.Moved);
    }

    [Fact]
    public void Shaper_s_file_names_the_windows_the_player_placed()
    {
        Assert.Equal("", PanelPlacedFile.Text(false, false));
        Assert.Equal("card\nmaterials\n", PanelPlacedFile.Text(true, true));
        foreach (var (card, materials) in new[] { (false, false), (true, false), (false, true), (true, true) })
        {
            string text = PanelPlacedFile.Text(card, materials);
            Assert.Equal(card, PanelPlacedFile.Has(text, PanelPlacedFile.Card));
            Assert.Equal(materials, PanelPlacedFile.Has(text, PanelPlacedFile.Materials));
        }
        Assert.True(PanelPlacedFile.Has("materials\r\ncard", PanelPlacedFile.Card));   // edited on Windows
        Assert.False(PanelPlacedFile.Has(null, PanelPlacedFile.Card));
        Assert.False(PanelPlacedFile.Has("cards\n", PanelPlacedFile.Card));
    }

    [Fact]
    public void A_click_on_the_card_that_does_not_move_it_leaves_it_Shaper_s()
    {
        var p = Placed(out var at);
        Assert.Null(p.Decide(at, at, W, H, S, playerHolds: true));                // ImGui holds it from a click on its background
        Assert.True(p.Following);
        Assert.Equal(Card(300), p.Decide(at, Card(300), W, H, S, false));        // let go where it was: the next tool's size
    }

    [Theory]
    [InlineData(1280, 720, 1f)]
    [InlineData(1920, 1080, 1f)]
    [InlineData(2560, 1440, 1.25f)]
    [InlineData(3440, 1440, 1.5f)]
    public void The_flyout_opens_beside_wherever_the_card_is(float w, float h, float s)
    {
        foreach (var card in new[]
        {
            PanelChromeLayout.Options(w, h, s, 488, 576, false).Card,          // its own place
            new ShaperRect((w - 488 * s) / 2, 40, 488 * s, 576 * s),           // in the middle
            new ShaperRect(0, 40, 488 * s, 576 * s),                           // at the left edge: the right side
            new ShaperRect(w - 488 * s, 40, 488 * s, 576 * s),                 // at the right edge: the left side
        })
        {
            var f = PanelChromeLayout.FlyoutBeside(card, w, h, s);
            Assert.True(f.X >= 0 && f.Right <= w && f.Y >= 0 && f.Bottom <= h, $"{w}x{h}@{s} {card}: {f}");
            if (card.X >= f.Width + 24 || w - card.Right >= f.Width + 24) Assert.False(f.Overlaps(card), $"{card}: {f}");
        }
    }
}

/// <summary>PanelPlacement over Kiln's own placement code (Kiln.TestKit's UiPlacement: the options, the remembered placement,
/// MoveTo / Resize, ui-placement.json across a game start), with the frames ShaperPanel's draw callbacks play.</summary>
public sealed class PanelPlacementKilnTests
{
    private sealed class PlacementMod : Mod;

    private static readonly UiPlayerLook Look = new(UiLook.Game, null, 1, 1, 1);

    private static UiWindow Card(KilnHarness kiln, ModHandle mod, PanelSpot spot) =>
        kiln.As(mod, () => Ui.Window("Kiln Shaper", _ => { }, PanelChrome.Window(spot, "kiln-shaper.card", Look)));

    /// <summary>One overlay frame of the card as ShaperPanel plays it: Kiln draws it, PlaceCard decides from where it was drawn
    /// and gives it the rect it chose. Returns where it was drawn (pixels).</summary>
    private static ShaperRect? Frame(KilnHarness kiln, UiWindow window, PanelPlacement place, ShaperRect wanted, bool holds = false)
    {
        var ui = kiln.UiPlacement;
        float w = ui.ViewportWidth, h = ui.ViewportHeight, s = ui.Scale;
        if (ui.Frame(window) is null || PanelPlacement.Drawn(window.Placement, w, h, s) is not { } drawn) return null;
        if (place.Decide(drawn, wanted, w, h, s, holds) is { } r) PanelPlacement.Give(window, r, w, h, s);
        return drawn;
    }

    private static void Near(ShaperRect expected, ShaperRect? actual)
    {
        Assert.NotNull(actual);
        var a = actual.Value;
        Assert.True(MathF.Abs(a.X - expected.X) < .5f && MathF.Abs(a.Y - expected.Y) < .5f &&
                    MathF.Abs(a.Width - expected.Width) < .5f && MathF.Abs(a.Height - expected.Height) < .5f, $"{expected} != {a}");
    }

    private static ShaperRect Layout(KilnHarness kiln, int width, int height) =>
        PanelChromeLayout.Options(kiln.UiPlacement.ViewportWidth, kiln.UiPlacement.ViewportHeight, kiln.UiPlacement.Scale, width, height, false).Card;

    [Fact]
    public void An_untouched_card_is_laid_out_again_at_the_next_game_start_whatever_tool_it_showed_last()
    {
        using var kiln = new KilnHarness();
        var mod = kiln.Load<PlacementMod>(new ModManifest("shaper-placement"));
        kiln.Step();
        kiln.UiPlacement.ViewportWidth = 1600; kiln.UiPlacement.ViewportHeight = 900; kiln.UiPlacement.Scale = 1.5f;
        var spot = PanelChrome.CardSpot(488, 576);
        var card = Card(kiln, mod, spot);
        var place = new PanelPlacement(spot);
        card.Open = true;
        var blueprints = Layout(kiln, 900, 576);
        for (int frame = 0; frame < 3; frame++) Frame(kiln, card, place, blueprints);
        Near(blueprints, Frame(kiln, card, place, blueprints));                   // the game quits with Blueprints open
        Assert.True(place.Following);
        card.Dispose();

        // a game start: Kiln shows the card where it was last (Blueprints' layout); the player never touched it, so the
        // welcome card gets its own size and place again
        kiln.UiPlacement.Restart();
        var welcomeSpot = PanelChrome.CardSpot(488, 440);
        var again = Card(kiln, mod, welcomeSpot);
        var next = new PanelPlacement(welcomeSpot);
        again.Open = true;
        var welcome = Layout(kiln, 488, 440);
        Near(blueprints, Frame(kiln, again, next, welcome));
        Assert.True(next.Following);
        Frame(kiln, again, next, welcome);
        Near(welcome, Frame(kiln, again, next, welcome));
        again.Dispose();
    }

    [Fact]
    public void A_card_the_player_moved_and_sized_stays_there_at_the_next_game_start()
    {
        using var kiln = new KilnHarness();
        var mod = kiln.Load<PlacementMod>(new ModManifest("shaper-placement"));
        kiln.Step();
        var spot = PanelChrome.CardSpot(488, 576);
        var card = Card(kiln, mod, spot);
        var place = new PanelPlacement(spot);
        card.Open = true;
        for (int frame = 0; frame < 3; frame++) Frame(kiln, card, place, Layout(kiln, 488, 576));
        kiln.UiPlacement.PlayerPlaces(card, 0.2f, 0.4f, 600, 500);
        Frame(kiln, card, place, Layout(kiln, 488, 576), holds: true);
        var player = Frame(kiln, card, place, Layout(kiln, 488, 576))!.Value;
        Assert.False(place.Following);
        Near(player, Frame(kiln, card, place, Layout(kiln, 900, 576)));          // Blueprints: the player's size stays
        string file = PanelPlacedFile.Text(!place.Following, false);
        card.Dispose();

        kiln.UiPlacement.Restart();
        var welcomeSpot = PanelChrome.CardSpot(488, 440);
        var again = Card(kiln, mod, welcomeSpot);
        var next = new PanelPlacement(welcomeSpot, PanelPlacedFile.Has(file, PanelPlacedFile.Card));
        again.Open = true;
        for (int frame = 0; frame < 3; frame++) Near(player, Frame(kiln, again, next, Layout(kiln, 488, 440)));
        Assert.False(next.Following);
        again.Dispose();
    }

    [Fact]
    public void An_untouched_card_reopened_on_another_display_is_laid_out_for_it()
    {
        using var kiln = new KilnHarness();
        var mod = kiln.Load<PlacementMod>(new ModManifest("shaper-placement"));
        kiln.Step();
        kiln.UiPlacement.ViewportWidth = 1600; kiln.UiPlacement.ViewportHeight = 900; kiln.UiPlacement.Scale = 1.5f;
        var spot = PanelChrome.CardSpot(488, 576);
        var card = Card(kiln, mod, spot);
        var place = new PanelPlacement(spot);
        card.Open = true;
        for (int frame = 0; frame < 3; frame++) Frame(kiln, card, place, Layout(kiln, 488, 576));
        Near(Layout(kiln, 488, 576), Frame(kiln, card, place, Layout(kiln, 488, 576)));
        card.Open = false;
        Assert.Null(Frame(kiln, card, place, Layout(kiln, 488, 576)));

        // closed, the player changes the resolution and UI size; Kiln shows the card again from what it remembers
        kiln.UiPlacement.ViewportWidth = 2560; kiln.UiPlacement.ViewportHeight = 1440; kiln.UiPlacement.Scale = 1;
        card.Open = true;
        var big = Layout(kiln, 488, 576);
        Frame(kiln, card, place, big);
        Assert.True(place.Following);
        Frame(kiln, card, place, big);
        Near(big, Frame(kiln, card, place, big));
        card.Dispose();
    }
}
