using Kiln;
using KilnShaper.Client;
using KilnShaper.Panel;
using KilnShaper.Props;
using KilnShaper.Selections;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>The pictures on the Props card and the world tools' cards, and what the Props card starts with.</summary>
public sealed class PropsCardTests
{
    // a stand-in for the game's face: a letter is a little over half as wide as it is tall
    private static (float Width, float Height) M(string text, float size) => (text.Length * size * .52f, size * 1.2f);

    /// <summary>One page of props at 1920 × 1080: two rows of eight, so the pictures are on the card when it opens.</summary>
    [Fact]
    public void A_page_of_props_takes_two_rows_and_never_scrolls_the_card()
    {
        float room = ShaperJobs.ById("props")!.Width - 68;
        var grid = CardTileGrid.Of(room, 1);
        Assert.Equal(8, grid.Columns);
        Assert.InRange(grid.Height(PropChoiceWire.PageSize), 150, 230);
        Assert.InRange(CardTileGrid.Of(room, 1.4f).Height(PropChoiceWire.PageSize), 200, 380);
    }

    [Theory]
    [InlineData(652, 1f)]
    [InlineData(652, 1.4f)]
    [InlineData(400, 1.4f)]
    [InlineData(40, 1f)]
    public void Pictures_stay_inside_the_card_and_never_touch(float room, float text)
    {
        var grid = CardTileGrid.Of(room, text);
        Assert.True(grid.Columns * (grid.Place + CardTileGrid.GapUnits) - CardTileGrid.GapUnits <= room + .01f);
        Assert.True(grid.Side <= grid.Place);
        Assert.True(grid.Row >= grid.Side + grid.NameHeight);
    }

    /// <summary>A name under a picture was cut to the picture's width ("Medieval w…").</summary>
    [Theory]
    [InlineData(1f)]
    [InlineData(1.2f)]
    [InlineData(1.4f)]
    public void Names_under_pictures_are_whole(float text)
    {
        var grid = CardTileGrid.Of(ShaperJobs.ById("props")!.Width - 68, text);
        foreach (string name in new[] { "Medieval wooden chair", "Decorative candelabra", "Lumberjack's table", "Flower pot (big)", "Weathered stone pillar", "보이지 않는 벽 (큰 것)",
            "Invisible floor", "보이지 않는 바닥", "Game's wall 32 × 12 m", "Game's block 2 m", "게임의 벽 32 × 12 m", "게임의 블록 2 m" })
        {
            var fitted = BlueprintText.Fit(name, CardTileGrid.NameUnits * text, CardTileGrid.NameLeast, grid.Place, grid.NameHeight, CardTileGrid.NameLines, 1, M);
            Assert.False(fitted.Cut, $"{name} at {text}: {string.Join(" / ", fitted.Lines)}");
        }
    }

    [Fact]
    public void Every_way_to_place_a_prop_has_its_button_and_a_surface_is_the_first()
    {
        Assert.Equal(PropSnap.Surface, PropsPanelTab.Snaps[0]);
        Assert.Equal(Enum.GetValues<PropSnap>().Order(), PropsPanelTab.Snaps.Order());
    }

    /// <summary>A prop in hand stands on what the player aims at from the start; with nothing under the pointer it hangs there.</summary>
    [Fact]
    public void A_prop_starts_on_a_surface_and_hangs_where_there_is_none()
    {
        var tool = new PropsToolSettings();
        Assert.Equal(PropSnap.Surface, tool.Snap);
        var at = new WorldPosition(3.25, 51.125, 8.75);
        Assert.Equal(at, PropsClientRuntime.Pointed(tool, default, .5, at, inAir: false));
        Assert.Equal(at, PropsClientRuntime.Pointed(tool, default, .5, at, inAir: true));
    }

    /// <summary>Big letters make fewer pictures in a row: the card shows two rows and its next page begins after them.</summary>
    [Fact]
    public void The_list_of_props_is_no_answer_on_the_move_page_but_a_choice_made_there_is()
    {
        var answer = new PropsAnswer();
        var state = new PropsClientSnapshot([], [], [], [], null, default) { Status = "Loading props." };
        answer.Quiet(state); answer.See(state);
        Assert.Equal("", answer.To(state));
        state = state with { Choices = new PropTemplate[1], Status = "Props ready." }; // arrives while the page is open
        answer.See(state);
        Assert.Equal("", answer.To(state));
        state = state with { Selected = 3, Status = "3 props selected." };
        answer.See(state);
        Assert.Equal("3 props selected.", answer.To(state));
        answer.Quiet(state); // another page and back
        Assert.Equal("", answer.To(state));
    }

    /// <summary>Move, Turn, Copy and Remove work on the object the player aims at when nothing is chosen; a choice or a marked area
    /// comes first.</summary>
    [Fact]
    public void A_change_is_for_the_object_aimed_at_when_nothing_is_selected_or_marked()
    {
        var look = new PropLook(10, "Wooden chair", PropsCatalogueTests.Chair, new(5, 2, 3), System.Numerics.Quaternion.Identity, 1, 123);
        var state = new PropsClientSnapshot([], [], [], [], null, default) { Look = look };
        Assert.Same(look, PropsPages.Aimed(state, marked: false));
        Assert.Null(PropsPages.Aimed(state, marked: true));
        Assert.Null(PropsPages.Aimed(state with { Selected = 2 }, marked: false));
        Assert.Null(PropsPages.Aimed(state with { Look = null }, marked: false));
        Assert.Null(PropsPages.Aimed(state with { Look = look with { Template = null } }, marked: false)); // one Shaper leaves alone
        Assert.Null(PropsPages.Aimed(state, marked: false, inHand: true)); // the card names the object in the hand
    }

    /// <summary>The grey button says what helps: it asked to aim at an object while the player did, or had one in the hand.</summary>
    [Fact]
    public void A_grey_change_button_says_what_helps()
    {
        var look = new PropLook(10, "Wooden chair", PropsCatalogueTests.Chair, new(5, 2, 3), System.Numerics.Quaternion.Identity, 1, 123);
        var none = new PropsClientSnapshot([], [], [], [], null, default);
        var aimed = none with { Look = look };
        Assert.Null(PropsPages.Missing(aimed, marked: false, busy: null));
        Assert.Null(PropsPages.Missing(none, marked: true, busy: "Put it down first."));
        Assert.Null(PropsPages.Missing(none with { Selected = 1 }, marked: false, busy: null));
        Assert.Equal(ShaperLocale.Get("props.panel.select_first"), PropsPages.Missing(none, marked: false, busy: null));
        Assert.Equal("Put it down first.", PropsPages.Missing(aimed, marked: false, busy: "Put it down first."));
        var left = aimed with { Look = look with { Template = null, Move = "Flame Altars stay." } };
        Assert.Equal("Flame Altars stay.", PropsPages.Missing(left, marked: false, busy: null));
        Assert.Equal(ShaperLocale.Get("props.refusals.not_a_prop"), PropsPages.Missing(left with { Look = left.Look! with { Move = null } }, marked: false, busy: null));
    }

    /// <summary>The game's longest names would take a second line with big letters, and the card would jump as the aim moves.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("ko")]
    public void The_line_that_names_the_aimed_object_stays_one_line(string language)
    {
        Assert.Equal("Wooden chair", PropsPages.Brief("Wooden chair"));
        string name = PropsPages.Brief("Scatter Loot Wetland Above Coconutpalm 01 e Fruits Harvest PlayerPlanted Refill");
        Assert.EndsWith("…", name);
        string line = ShaperLocale.In(language, "props.panel.affects_aimed", name);
        Assert.Equal(1, CardFooterTests.Font.Lines(line, CardFooterLayout.TextUnits * 1.4f, ShaperJobs.ById("props")!.Width - 68));
    }

    [Fact]
    public void The_next_page_of_props_begins_after_the_pictures_shown()
    {
        Assert.Equal(16, PropsPanelTab.NextPage(0, next: 16, sent: 16, page: 16));
        Assert.Equal(12, PropsPanelTab.NextPage(0, next: 16, sent: 16, page: 12));
        Assert.Equal(24, PropsPanelTab.NextPage(12, next: 28, sent: 16, page: 12));
        Assert.Equal(36, PropsPanelTab.NextPage(24, next: -1, sent: 14, page: 12)); // two are left
        Assert.Equal(-1, PropsPanelTab.NextPage(24, next: -1, sent: 8, page: 12));
        var grid = CardTileGrid.Of(ShaperJobs.ById("props")!.Width - 68, 1.4f);
        // 223 is what the 720p card has left for them beside its rows; more, and the page scrolls by a pixel or two
        Assert.InRange(grid.Height(PropsPanelTab.PictureRows * grid.Columns), 150, 222);
    }

    /// <summary>The hammer's materials came as one list, however long: a page of them fits the card now.</summary>
    [Fact]
    public void A_page_of_hammer_materials_fits_a_card()
    {
        float room = ShaperJobs.ById("props")!.Width - 68;
        Assert.InRange(CardTileGrid.Of(room, 1).Height(PropsPanelTab.MaterialsOnPage), 200, 330);
    }

    /// <summary>The explanations of the Settings card are longer than the line under the title: they have lines of their own.</summary>
    [Fact]
    public void Every_row_of_the_display_settings_that_needs_words_has_them()
    {
        using var kiln = new Kiln.TestKit.KilnHarness();
        kiln.Run(() =>
        {
            using var panel = new ShaperPanel(new PanelSessionTests.Session());
            string[] notes = panel.SettingNotes();
            Assert.Equal(6, notes.Length);
            Assert.All(notes, n => Assert.NotEmpty(n));
            Assert.Contains(ShaperLocale.Get("props.panel.walls_note"), notes);
            Assert.Same(notes, panel.SettingNotes());
        });
    }

    /// <summary>Moving chosen objects speaks of left, right and away, as the Copy & Paste card does. Turning around changes the words
    /// for the way, never the way itself.</summary>
    [Fact]
    public void The_way_objects_move_is_said_as_the_player_sees_it()
    {
        // looking north (the player is on the south side), east is to the right
        Assert.Equal((2f, 0f), SideChoice.InWorld(2, 0, ShaperFace.South));
        Assert.Equal((0f, 3f), SideChoice.InWorld(0, 3, ShaperFace.South));
        Assert.Equal((2f, 0f), SideChoice.InWorld(2, 0, null)); // no camera: as if looking north
        // looking south, the same way goes to the left and towards the player
        Assert.Equal((-2f, -3f), SideChoice.Seen(2, 3, ShaperFace.North));
        foreach (var from in new[] { ShaperFace.North, ShaperFace.East, ShaperFace.South, ShaperFace.West })
        {
            var (east, north) = SideChoice.InWorld(1.5f, -4, from);
            Assert.Equal((1.5f, -4f), SideChoice.Seen(east, north, from));
            // one step along each slider goes where the Copy & Paste card's button goes
            var right = SideChoice.Side("right", from).Step();
            Assert.Equal((right.X, right.Z), SideChoice.InWorld(1, 0, from));
            var away = SideChoice.Side("away", from).Step();
            Assert.Equal((away.X, away.Z), SideChoice.InWorld(0, 1, from));
            var still = SideChoice.Seen(0, 0, from);
            Assert.False(float.IsNegative(still.Right) || float.IsNegative(still.Away)); // "0.0", not "-0.0"
        }
    }

    private static PanelDraft Asked(string operation, bool held = false) =>
        new(operation, Parameters: held ? new Dictionary<string, string> { ["held"] = "1" } : new Dictionary<string, string>());

    /// <summary>A prop was set down and Move &amp; copy, Remove was opened: "Place it" stood there and a click made another prop.</summary>
    [Fact]
    public void Going_to_the_change_page_or_from_it_ends_the_other_page_s_preview()
    {
        Assert.True(PropsPages.Left(PropsPages.Choose, PropsPages.Change));
        Assert.True(PropsPages.Left(PropsPages.Position, PropsPages.Change));
        Assert.True(PropsPages.Left(PropsPages.Change, PropsPages.Choose));
        Assert.True(PropsPages.Left(PropsPages.Change, PropsPages.Hammer));
        Assert.False(PropsPages.Left(PropsPages.Choose, PropsPages.Position)); // the prop is the same one on both
        Assert.False(PropsPages.Left(PropsPages.Position, PropsPages.Hammer)); // that page has no button of its own
        Assert.False(PropsPages.Left(PropsPages.Change, PropsPages.Change));
    }

    /// <summary>The card remembers its page: opened again with a preview from the world, it shows the page that one belongs to.</summary>
    [Fact]
    public void An_opened_card_shows_the_page_of_the_preview_that_has_its_foot()
    {
        foreach (var change in Enum.GetValues<PropChange>())
        {
            // a new prop, and what was picked up or copied by hand, is never one of the changes
            foreach (var placed in new[] { Asked("prop-place"), Asked("prop-move", held: true), Asked("prop-duplicate", held: true) })
            {
                Assert.Equal((PropsPages.Position, change), PropsPages.With(placed, PropsPages.Change, change));
                foreach (int page in new[] { PropsPages.Choose, PropsPages.Position, PropsPages.Hammer })
                    Assert.Equal((page, change), PropsPages.With(placed, page, change));
            }
            string operation = PropsPages.Operation(change);
            Assert.Equal(change, PropsPages.ChangeOf(Asked(operation)));
            foreach (int page in new[] { PropsPages.Choose, PropsPages.Position, PropsPages.Change, PropsPages.Hammer })
                Assert.Equal((PropsPages.Change, change), PropsPages.With(Asked(operation), page, PropChange.Move));
            Assert.Equal((PropsPages.Change, change), PropsPages.With(null, PropsPages.Change, change));
            Assert.Equal((PropsPages.Change, change), PropsPages.With(Asked("undo"), PropsPages.Change, change));
        }
    }

    /// <summary>Clockwise on the card and R do the same to a prop that is set down: it stays there and is shown turned.</summary>
    [Fact]
    public void Turning_on_the_card_keeps_a_prop_where_it_was_set_down()
    {
        var tool = new PropsToolSettings();
        var turned = PropTurn.By(tool, 0, 15);
        Assert.NotEqual(tool, turned);
        Assert.False(PropsPanelTab.TurnEndsPreview(ofChosen: false, tool, turned));
        Assert.True(PropsPanelTab.TurnEndsPreview(ofChosen: true, tool, turned)); // the chosen objects: made with the old angle
        Assert.False(PropsPanelTab.TurnEndsPreview(ofChosen: true, tool, tool));
    }
}
