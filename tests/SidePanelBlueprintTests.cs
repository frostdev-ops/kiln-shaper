using System.Reflection;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Core.Schematics;
using KilnShaper.Operations;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>The side panel's Blueprints tab and the words it keeps between frames, on the real panel without Kiln's UI: a
/// click places the tile the player sees, a tile never shows another blueprint's name, and what goes wrong is said.</summary>
public sealed class SidePanelBlueprintTests : IDisposable
{
    private readonly string root = Path.Combine(AppContext.BaseDirectory, "side-bp-" + Guid.NewGuid().ToString("N"));
    private long now = 1_000;

    public SidePanelBlueprintTests() => Directory.CreateDirectory(root);
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }

    /// <summary>A share bridge that takes a load at once.</summary>
    private sealed class Bridge : ISchematicPanelActions
    {
        public List<string> Loaded = [];
        public bool Available => true;
        public string Status { get; set; } = "Ready";
        public void Load(SchematicLibraryEntry e) => Loaded.Add(e.Name);
        public void Share(SchematicLibraryEntry e) { }
        public void ImportCode(string code) { }
        public void Export(SchematicLibraryEntry e) { }
        public void DrawGallery(PanelTabContainer c) { }
    }

    private void Save(string file, string name) =>
        File.WriteAllBytes(Path.Combine(root, file + ".kschem"), new Schematic(1, 1, 1, [Voxel.Of(5)]) { Name = name }.ToBytes());

    private ShaperPanel Panel(PanelSessionTests.Session session, Bridge bridge, List<string>? said = null)
    {
        var panel = new ShaperPanel(session)
        {
            Clock = () => now, SideMenuOpen = () => false, MenuOpen = () => false, BlueprintActionsOverride = bridge,
            Say = text => said?.Add(text),
        };
        panel.SetLibraryDirectory(root);
        panel.ModeChanged(true);
        Step(panel);
        return panel;
    }

    /// <summary>A second passes: the panel's tick, then the side panel's (what one tick in a world does).</summary>
    private void Step(ShaperPanel panel) { now += 1_000; panel.Tick(); panel.TickSidePanel(); }

    private async Task StepUntil(ShaperPanel panel, Func<bool> done)
    {
        for (int i = 0; i < 800 && !done(); i++) { Step(panel); await Task.Delay(5, TestContext.Current.CancellationToken); }
        Assert.True(done(), "the panel never got there");
    }

    private static T Field<T>(ShaperPanel panel, string name) =>
        (T)typeof(ShaperPanel).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(panel)!;
    private static void Set(ShaperPanel panel, string name, object? value) =>
        typeof(ShaperPanel).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(panel, value);
    private static string[] Names(ShaperPanel panel) => Field<string[]>(panel, "sideBlueprintNames");

    /// <summary>The panel as it is after a frame: a layout kept for the next one.</summary>
    private static void LaidOut(ShaperPanel panel) => Set(panel, "sideLayout", SidePanelLayout.Build(
        new SideLayoutInput(1920, 1080, 1, 1, SideDock.Right, false, SideTab.Blueprints, SideTool.None, true, 0, Names(panel).Length, 1),
        SideWords.Read("F2"), Names(panel), null, (t, s) => RingTextFont.Measure(t, s)));
    private static bool Kept(ShaperPanel panel) => Field<SidePanelLayout?>(panel, "sideLayout") is not null;

    [Fact]
    public async Task A_click_places_the_tile_whatever_tab_or_search_the_Blueprints_card_was_left_on()
    {
        Save("a", "Mill"); Save("b", "Barn");
        var bridge = new Bridge();
        using var panel = Panel(new PanelSessionTests.Session(), bridge);
        panel.SetSideTab(SideTab.Blueprints);
        await StepUntil(panel, () => Names(panel).Length == 2);
        int barn = Array.IndexOf(Names(panel), "Barn");

        panel.Blueprints.Tab = BlueprintTab.ThisServer; // the card shows none of the player's own
        Assert.True(panel.SidePlace(barn));
        Assert.Equal(["Barn"], bridge.Loaded);
        Step(panel);
        Assert.Contains("Barn", panel.ArmedTool!.Name);

        panel.Blueprints.Tab = BlueprintTab.All;
        panel.SetBlueprintSearch("nothing has this name");
        Assert.True(panel.SidePlace(1 - barn));
        Assert.Equal(["Barn", "Mill"], bridge.Loaded);
    }

    [Fact]
    public async Task A_tile_never_keeps_the_name_of_a_blueprint_that_is_no_longer_there()
    {
        Save("a", "Mill");
        using var panel = Panel(new PanelSessionTests.Session(), new Bridge());
        panel.SetSideTab(SideTab.Blueprints);
        await StepUntil(panel, () => Names(panel).Length == 1);
        LaidOut(panel);
        Step(panel);
        Assert.True(Kept(panel)); // nothing changed: the layout stays

        File.Delete(Path.Combine(root, "a.kschem")); Save("b", "Barn"); // still one blueprint
        panel.SetSideTab(SideTab.Terrain); panel.SetSideTab(SideTab.Blueprints);
        await StepUntil(panel, () => Names(panel) is ["Barn"]);
        Assert.False(Kept(panel)); // its words are laid out again
    }

    [Fact]
    public async Task More_blueprints_than_tiles_do_not_lay_the_panel_out_again_every_second()
    {
        for (int i = 0; i < 14; i++) Save("bp" + i, "Build " + i);
        using var panel = Panel(new PanelSessionTests.Session(), new Bridge());
        panel.SetSideTab(SideTab.Blueprints);
        await StepUntil(panel, () => Names(panel).Length == 12);
        LaidOut(panel);
        for (int i = 0; i < 5; i++) Step(panel);
        Assert.True(Kept(panel));
    }

    [Fact]
    public void The_line_about_another_tool_is_laid_out_again_when_that_tool_changes()
    {
        using var panel = Panel(new PanelSessionTests.Session(), new Bridge());
        var fill = ShaperJobs.ById("shapes")!;
        Assert.True(panel.Choose("shapes", fill.Variants[0].Id));
        Step(panel);
        string first = panel.SideOtherLine!;
        LaidOut(panel);
        Assert.True(panel.Choose("shapes", fill.Variants[1].Id));
        Step(panel);
        Assert.NotEqual(first, panel.SideOtherLine);
        Assert.False(Kept(panel));
    }

    [Fact]
    public void Any_rebound_Shaper_key_reads_the_panel_s_hints_again()
    {
        using var panel = Panel(new PanelSessionTests.Session(), new Bridge());
        Step(panel);
        int version = Field<int>(panel, "sideWordsVersion");
        Step(panel);
        Assert.Equal(version, Field<int>(panel, "sideWordsVersion"));
        // Kiln's Keys page makes a new map on any change (ShaperShortcuts.Refresh): the words were read with an older one
        Set(panel, "sideWordsKeys", new ShortcutMap(ShaperShortcuts.Definitions.Select(d => d.Original).ToArray()));
        Step(panel);
        Assert.Equal(version + 1, Field<int>(panel, "sideWordsVersion"));
    }

    [Fact]
    public async Task Placing_from_the_panel_puts_the_ground_brush_away_and_its_numbers_never_take_the_blueprint_back()
    {
        Save("a", "Mill");
        using var panel = Panel(new PanelSessionTests.Session(), new Bridge());
        Assert.True(panel.Choose("ground", "ground.add"));
        panel.SetSideTab(SideTab.Blueprints);
        await StepUntil(panel, () => Names(panel).Length == 1);
        Assert.True(panel.SidePlace(0));
        Assert.False(panel.SidePlace(0)); // a second click while it loads: the first goes on
        Step(panel);
        var paste = panel.ArmedTool!;
        Assert.Contains("Mill", paste.Name);
        Assert.False(panel.SideTool.Picked);           // Raise is no longer shown as picked
        Assert.Contains("Mill", panel.SideOtherLine);
        panel.SideNumber("size", 15);
        panel.SetMaterial(3);
        Assert.Same(paste, panel.ArmedTool);
    }

    [Fact]
    public async Task A_place_that_fails_later_is_said_when_no_card_shows_it()
    {
        Save("a", "Mill");
        var said = new List<string>();
        var session = new PanelSessionTests.Session();
        using var panel = Panel(session, new Bridge(), said);
        panel.SetSideTab(SideTab.Blueprints);
        await StepUntil(panel, () => Names(panel).Length == 1);
        Assert.True(panel.SidePlace(0));
        said.Clear();
        session.Grant = session.Grant with { Tabs = ShaperTabs.All & ~ShaperTabs.Clipboard }; // taken while the file was on its way
        Step(panel);
        Assert.Null(panel.ArmedTool);
        Assert.Contains(ShaperLocale.Get("panel.blueprints.why.no_place"), said);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_file_replaced_or_deleted_since_the_panel_read_it_is_not_placed_under_its_old_name(bool replaced)
    {
        Save("a", "Mill"); Save("b", "Barn");
        var said = new List<string>(); var bridge = new Bridge();
        using var panel = Panel(new PanelSessionTests.Session(), bridge, said);
        panel.SetSideTab(SideTab.Blueprints);
        await StepUntil(panel, () => Names(panel).Length == 2);
        int mill = Array.IndexOf(Names(panel), "Mill");
        if (replaced) Save("a", "A whole castle"); else File.Delete(Path.Combine(root, "a.kschem"));

        Assert.False(panel.SidePlace(mill));
        Assert.Empty(bridge.Loaded);
        Assert.Equal([ShaperLocale.Get("panel.blueprints.file_changed", "Mill")], said);
        await StepUntil(panel, () => !Names(panel).Contains("Mill")); // the folder was read again by itself
        Assert.Equal(replaced ? ["A whole castle", "Barn"] : ["Barn"], Names(panel).Order());
        Assert.True(panel.SidePlace(0));
        Assert.Equal([Names(panel)[0]], bridge.Loaded);
    }

    /// <summary>A click begins on a tile and ends on it: with the place in its id, one that began on Barn ended on Mill when a new
    /// blueprint moved them on in between.</summary>
    [Fact]
    public async Task A_tile_s_id_goes_with_its_blueprint_when_the_tiles_move()
    {
        Save("a", "Mill"); Save("b", "Barn");
        using var panel = Panel(new PanelSessionTests.Session(), new Bridge());
        panel.SetSideTab(SideTab.Blueprints);
        await StepUntil(panel, () => Names(panel).Length == 2);
        Dictionary<string, string> Ids() => Names(panel).Zip(Field<string[]>(panel, "sideBlueprintIds")).ToDictionary(x => x.First, x => x.Second);
        var before = Ids();
        Save("c", "Tower"); File.SetLastWriteTimeUtc(Path.Combine(root, "c.kschem"), DateTime.UtcNow.AddHours(1));
        panel.OpenJob("blueprints"); panel.Close();
        await StepUntil(panel, () => Names(panel).Length == 3);
        Assert.Equal("Tower", Names(panel)[0]);
        var after = Ids();
        Assert.Equal(before["Mill"], after["Mill"]);
        Assert.Equal(before["Barn"], after["Barn"]);
        Assert.Equal(3, after.Values.Distinct().Count());
    }

    private static void ServerCopies(PanelSessionTests.Session session, string name)
    {
        var ask = session.Sent.Last(s => s.Op == "share.transfer" && s.Args.GetString("phase") == "list");
        session.Answer(ask.Id, data: new ShaperArgs().Set("count", 1).Set("total", 1).Set("row.0.name", name).Set("row.0.author", "Mina"));
    }

    [Fact]
    public void A_server_copy_whose_load_is_never_answered_says_so_and_can_be_placed_again()
    {
        var said = new List<string>();
        var session = new PanelSessionTests.Session();
        using var panel = Panel(session, new Bridge(), said);
        panel.SetSideTab(SideTab.Blueprints);
        Step(panel); // asks the server
        ServerCopies(session, "old_mill");
        Step(panel);
        Assert.Equal(["old mill"], Names(panel));
        Assert.True(panel.SidePlace(0));
        Assert.False(panel.SidePlace(0)); // still loading
        said.Clear();
        now += 40_000;
        Step(panel);
        Assert.Contains(ShaperLocale.Get("share.panel.server_slow"), said);
        Assert.True(panel.SidePlace(0));
    }

    [Fact]
    public void A_server_copy_on_the_panel_gets_its_picture_without_the_Blueprints_card()
    {
        var session = new PanelSessionTests.Session();
        using var panel = Panel(session, new Bridge());
        panel.SetSideTab(SideTab.Blueprints);
        Step(panel); // asks the server
        ServerCopies(session, "old_mill");
        Step(panel);
        Step(panel);
        Assert.False(panel.State.Open);
        var ask = Assert.Single(session.Sent, s => s.Op == "share.transfer" && s.Args.GetString("phase") == "picture");
        Assert.Equal("old_mill", ask.Args.GetString("name"));
    }

    [Fact]
    public void Back_in_a_world_the_Blueprints_tab_asks_for_the_player_s_server_copies_again()
    {
        var session = new PanelSessionTests.Session();
        using var panel = Panel(session, new Bridge());
        panel.SetSideTab(SideTab.Blueprints);
        Step(panel); // asks the server
        ServerCopies(session, "old_mill");
        Step(panel);
        Assert.Single(Names(panel));

        session.Connected = false;
        session.GrantChange(); // the world is gone: its lists are forgotten
        Step(panel);
        Assert.Empty(Names(panel));
        session.Connected = true;
        session.GrantChange();
        panel.ModeChanged(true);
        int before = session.Sent.Count;
        Step(panel);
        Assert.Contains(session.Sent.Skip(before), s => s.Op == "share.transfer" && s.Args.GetString("phase") == "list");
        ServerCopies(session, "old_mill");
        Step(panel);
        Assert.Equal(["old mill"], Names(panel));
        for (int i = 0; i < 5; i++) Step(panel);
        Assert.Single(session.Sent.Skip(before), s => s.Op == "share.transfer" && s.Args.GetString("phase") == "list"); // once
    }

    [Fact]
    public void The_library_is_read_and_hashed_off_the_game_s_threads()
    {
        Save("a", "Mill"); Save("b", "Barn");
        var held = new List<Action>();
        using var panel = new ShaperPanel(new PanelSessionTests.Session())
        {
            Clock = () => now, SideMenuOpen = () => false, MenuOpen = () => false, BlueprintActionsOverride = new Bridge(),
            LibraryWork = work => { held.Add(work); return Task.CompletedTask; },
        };
        panel.SetLibraryDirectory(root);
        panel.OpenJob("blueprints");
        for (int i = 0; i < 3; i++) panel.Tick();
        Assert.Empty(panel.Blueprints.Items);     // nothing was read on the tick
        Assert.True(panel.LibraryReading);        // and the card can say it is still looking
        while (held.Count > 0) { var work = held[0]; held.RemoveAt(0); work(); panel.Tick(); }
        Assert.Equal(2, panel.Blueprints.Items.Count);
        Assert.False(panel.LibraryReading);
    }

    [Fact]
    public void A_read_that_began_before_the_folder_changed_does_not_undo_a_newer_list()
    {
        Save("a", "Mill");
        var held = new Queue<Action>();
        using var panel = new ShaperPanel(new PanelSessionTests.Session())
        {
            Clock = () => now, SideMenuOpen = () => false, MenuOpen = () => false, BlueprintActionsOverride = new Bridge(),
            LibraryWork = work => { held.Enqueue(work); return Task.CompletedTask; },
        };
        panel.SetLibraryDirectory(root);
        panel.OpenJob("blueprints");
        while (held.TryDequeue(out var first)) { first(); panel.Tick(); }
        string shown = Assert.Single(panel.Blueprints.Items).Sha256!;

        panel.OpenJob("blueprints"); // reads the folder; meanwhile an import puts a newer file there and has read it (TickBlueprints)
        held.Dequeue()();
        Save("a", "Mill, one floor more");
        var newer = new Dictionary<string, KilnShaper.Share.BlueprintLocalFileInfo?>
        { [Path.Combine(root, "a.kschem")] = new KilnShaper.Share.BlueprintLocalIndex().InspectPath(Path.Combine(root, "a.kschem")) };
        Set(panel, "libraryFiles", newer); Set(panel, "libraryReadAgain", true);
        panel.Tick();
        Assert.Same(newer, Field<object>(panel, "libraryFiles"));
        Assert.True(panel.LibraryReading); // and the folder is read once more
        while (held.TryDequeue(out var again)) { again(); panel.Tick(); }
        Assert.NotEqual(shown, Assert.Single(panel.Blueprints.Items).Sha256);
        Assert.False(panel.LibraryReading);
    }
}
