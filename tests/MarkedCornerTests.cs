using KilnShaper.Client;
using KilnShaper.Core.Schematics;
using KilnShaper.Operations;
using KilnShaper.Panel;
using KilnShaper.Preview;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Share;
using Kiln;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>"Put it on the marked corner": a copy or blueprint is set down with its lowest corner on the mark, then looked at and
/// made with Enter.</summary>
public sealed class MarkedCornerTests : IDisposable
{
    private readonly string root = Path.Combine(AppContext.BaseDirectory, "marked-corner-" + Guid.NewGuid().ToString("N"));
    public MarkedCornerTests() => Directory.CreateDirectory(root);
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }

    private static readonly CellPos Corner = new(100, 7, 200);

    /// <summary>Corner 1 alone.</summary>
    private static ShaperSelectionState One(CellPos corner) => new(2, null, corner, null, 0);

    /// <summary>A whole box marked, corner 1 the one given (any of its corners).</summary>
    private static ShaperSelectionState Area(CellPos first, CellPos second)
    {
        var box = CellBox.FromCorners(first, second);
        return new(3, new(SelectionShape.Cuboid, box, 1, []), first, second, box.Count);
    }

    private static ShaperSelectionState Nothing => new(4, null, null, null, 0);

    /// <summary>A panel with a copy, a clock of its own and what it says outside the card.</summary>
    private sealed class Rig : IDisposable
    {
        public readonly PanelSessionTests.Session Session;
        public readonly ShaperPanel Panel;
        public readonly List<string> Said = [], Refused = [];
        public long Now = 1_000;
        public ShaperFace Look = ShaperFace.South;
        public Rig(CellBox? copy, ShaperSelectionState? marked = null, bool lineUp = false, ISchematicPanelActions? bridge = null, string? library = null,
            PanelSessionTests.Session? session = null)
        {
            Session = session ?? new() { Copy = copy, LineUpPieces = lineUp };
            Session.Copy = copy;
            Session.Selection = marked ?? One(Corner);
            Panel = new(Session)
            {
                Clock = () => Now, EscapeToast = Said.Add, WedgeLook = () => Look, SideMenuOpen = () => false, MenuOpen = () => false,
                BlueprintActionsOverride = bridge, Say = Refused.Add,
            };
            Panel.SetGrid(.5, default);
            if (library is not null) Panel.SetLibraryDirectory(library);
        }
        public void Dispose() => Panel.Dispose();

        /// <summary>The Paste page of the card, open with its tool in the hand.</summary>
        public void OpenPaste()
        {
            Assert.True(Panel.Choose("copy", "copy.paste"));
            Panel.OpenJob("copy");
        }
        public IShaperTool Tool => Panel.ArmedTool!;
        public (uint Id, string Op, ShaperArgs Args, RequestFlags Flags, SelectionWire? Selection, long Seed) Last => Session.Sent[^1];
        public CellPos SentAt => ShaperArgs.TryParseCell(Last.Args.GetString("at"), out var at) ? at : throw new InvalidOperationException("no at=");
        public CellBox? Standing => Panel.PreviewInHand is { OfHand: true, Box: { } box } ? box : null;
        /// <summary>The preview's answer, looked at for as long as a click on it needs.</summary>
        public void Answer()
        {
            uint id = Last.Id;
            Session.Surface(id, 1);
            Session.AnswerWith(id, Last.Op, "Ready", new ShaperArgs().Set("preview.token", "plan-" + id));
            Panel.Tick();
            Assert.True(Panel.State.Phase == PreviewPhase.Ready, $"{Panel.State.Phase} preview {Panel.State.PreviewId} answered {id}: {string.Join(", ", Session.Sent.Select(x => x.Op + ":" + x.Id + ":" + x.Flags))}");
            Now += ShaperPanel.SeenMs;
        }
        public void Done(long journal) { Session.AnswerAs(Last.Id, "paste", journal, "Done."); Panel.Tick(); }
        public void Lift(int cells) => Assert.True(Tool.TryWheel(cells, KeyMods.None, vertical: true));
        /// <summary>R or M: the server turned the copy and said its new size.</summary>
        public void Turned(CellBox size)
        {
            Now += 1_000;
            Session.Copy = size;
            Assert.True(Panel.ClipboardTurned());
        }
    }

    /// <summary>Set down on the mark: the preview asked for there, its lowest corner on it, Enter not needing the crosshair.</summary>
    private static void OnTheMark(Rig rig, CellPos mark, CellBox copy)
    {
        Assert.Equal("paste", rig.Last.Op);
        Assert.True(rig.Last.Flags.HasFlag(RequestFlags.Preview));
        Assert.Equal(mark, rig.SentAt);
        Assert.Equal(copy with { X = mark.X, Y = mark.Y, Z = mark.Z }, rig.Standing);
    }

    // ---- the Paste page ----

    [Theory]
    [InlineData(ShaperFace.North)]
    [InlineData(ShaperFace.South)]
    [InlineData(ShaperFace.East)]
    [InlineData(ShaperFace.West)]
    public void With_one_corner_set_the_lowest_corner_of_the_copy_goes_on_it(ShaperFace look)
    {
        var copy = new CellBox(0, 0, 0, 10, 8, 6);
        using var rig = new Rig(copy) { Look = look };
        rig.OpenPaste();
        Assert.True(rig.Panel.PasteOnMark());
        OnTheMark(rig, Corner, copy);
        Assert.False(rig.Panel.State.Open); // the card closed
        Assert.Contains(ShaperText.Cell(Corner), Assert.Single(rig.Said));
        Assert.Empty(rig.Refused); // it worked: not in the refusals' red
    }

    [Fact]
    public void With_an_area_marked_the_lowest_corner_of_the_area_is_the_mark_not_corner_1()
    {
        var copy = new CellBox(0, 0, 0, 10, 8, 6);
        using var rig = new Rig(copy, Area(new(30, 9, 50), new(20, 4, 70)));
        rig.OpenPaste();
        Assert.True(rig.Panel.PasteOnMark());
        OnTheMark(rig, new(20, 4, 50), copy);
    }

    [Fact]
    public void Enter_makes_it_without_the_crosshair_on_it()
    {
        using var rig = new Rig(new(0, 0, 0, 100, 100, 100));
        rig.OpenPaste();
        Assert.True(rig.Panel.PasteOnMark());
        rig.Answer();
        Assert.True(rig.Panel.Apply());
        Assert.False(rig.Last.Flags.HasFlag(RequestFlags.Preview));
        Assert.Equal(Corner, rig.SentAt);
    }

    [Theory]
    [InlineData(6, 8, 10)]  // turned 90 degrees
    [InlineData(10, 8, 6)]  // turned 180 degrees
    [InlineData(7, 8, 5)]   // an odd size
    public void After_a_turn_the_lowest_corner_is_on_the_mark_again(int sx, int sy, int sz)
    {
        using var rig = new Rig(new(0, 0, 0, 10, 8, 6));
        rig.OpenPaste();
        Assert.True(rig.Panel.PasteOnMark());
        rig.Answer();
        var turned = new CellBox(0, 0, 0, sx, sy, sz);
        rig.Turned(turned);
        OnTheMark(rig, Corner, turned);
    }

    [Fact]
    public void Q_and_the_wheel_lift_it_from_the_mark_and_a_turn_keeps_the_lift()
    {
        using var rig = new Rig(new(0, 0, 0, 10, 8, 6));
        rig.OpenPaste();
        Assert.True(rig.Panel.PasteOnMark());
        rig.Answer();
        rig.Now += 1_000;
        rig.Lift(3);
        OnTheMark(rig, Corner with { Y = Corner.Y + 3 }, new(0, 0, 0, 10, 8, 6));
        rig.Answer();
        rig.Turned(new(0, 0, 0, 6, 8, 10));
        OnTheMark(rig, Corner with { Y = Corner.Y + 3 }, new(0, 0, 0, 6, 8, 10));
    }

    [Fact]
    public void Line_up_with_the_last_piece_does_not_pull_it_off_the_mark()
    {
        var copy = new CellBox(0, 0, 0, 10, 8, 6);
        using var rig = new Rig(copy, lineUp: true);
        rig.OpenPaste();
        Assert.True(rig.Panel.PasteOnMark());
        rig.Answer();
        Assert.True(rig.Panel.Apply());
        rig.Done(1);
        // the next piece: the mark a few cells beside the one just placed, where a click would line up
        var near = new CellPos(Corner.X + 11, Corner.Y, Corner.Z + 2);
        rig.Session.Selection = One(near);
        rig.OpenPaste();
        Assert.True(rig.Panel.PasteOnMark());
        OnTheMark(rig, near, copy);
        rig.Answer();
        rig.Turned(new(0, 0, 0, 6, 8, 10));
        OnTheMark(rig, near, new(0, 0, 0, 6, 8, 10));
    }

    [Fact]
    public void Fitted_to_the_ground_the_corner_is_still_asked_for_on_the_mark()
    {
        using var rig = new Rig(new(0, 0, 0, 10, 8, 6));
        rig.Panel.SetSiteFit(true);
        rig.OpenPaste();
        Assert.True(rig.Panel.PasteOnMark());
        Assert.Equal("1", rig.Last.Args.GetString("site"));
        Assert.Equal(Corner, rig.SentAt);
    }

    [Fact]
    public void A_server_that_says_no_size_gets_the_mark_itself()
    {
        using var rig = new Rig(null);
        rig.Session.ServerCan = ServerCan.None;
        rig.OpenPaste();
        Assert.True(rig.Panel.PasteOnMark());
        Assert.Equal(Corner, rig.SentAt);
    }

    [Fact]
    public void A_click_elsewhere_puts_it_there_and_it_stays_off_the_mark()
    {
        var copy = new CellBox(0, 0, 0, 10, 8, 6);
        using var rig = new Rig(copy);
        rig.OpenPaste();
        Assert.True(rig.Panel.PasteOnMark());
        rig.Answer();
        var aim = new CellPos(400, 7, 400);
        rig.Tool.Primary(new(aim, false, KeyMods.None, false));
        var there = rig.SentAt;
        Assert.NotEqual(Corner, there);
        rig.Answer();
        rig.Turned(new(0, 0, 0, 6, 8, 10));
        // held by the middle of its near side, as any clicked piece is, not on the old mark
        Assert.NotEqual(Corner, rig.SentAt);
        Assert.InRange(rig.SentAt.X, 390, 400);
    }

    [Fact]
    public void Right_click_picks_it_up_and_the_next_click_places_it_as_usual()
    {
        using var rig = new Rig(new(0, 0, 0, 10, 8, 6));
        rig.OpenPaste();
        Assert.True(rig.Panel.PasteOnMark());
        rig.Answer();
        Assert.True(rig.Tool.Secondary(new(Corner, false, KeyMods.None, false)));
        Assert.Null(rig.Standing);
        rig.Tool.Primary(new(new(400, 7, 400), false, KeyMods.None, false));
        Assert.NotEqual(Corner, rig.SentAt);
    }

    [Fact]
    public void Pushed_off_the_mark_with_the_wheel_a_turn_leaves_it_where_it_was_pushed()
    {
        using var rig = new Rig(new(0, 0, 0, 10, 8, 6));
        rig.OpenPaste();
        Assert.True(rig.Panel.PasteOnMark());
        rig.Answer();
        rig.Now += 1_000;
        rig.Tool.Push(new(0, 0, 0), new(0, 0, 3));
        var pushed = rig.SentAt;
        Assert.Equal(Corner.Z + 3, rig.Standing!.Value.Z);
        rig.Answer();
        rig.Turned(new(0, 0, 0, 10, 8, 6));
        Assert.Equal(pushed, rig.SentAt);
    }

    [Fact]
    public void A_refused_preview_says_why_and_nothing_sticks()
    {
        using var rig = new Rig(new(0, 0, 0, 10, 8, 6));
        rig.OpenPaste();
        Assert.True(rig.Panel.PasteOnMark());
        rig.Session.Refuse(rig.Last.Id);
        rig.Panel.Tick();
        Assert.Null(rig.Standing);
        Assert.Equal("You cannot build here.", rig.Panel.Message);
        // a click places as usual, and a turn of it is not pulled back to the mark
        rig.Now += 1_000;
        rig.Tool.Primary(new(new(400, 7, 400), false, KeyMods.None, false));
        Assert.NotEqual(Corner, rig.SentAt);
    }

    [Fact]
    public void Placing_twice_and_after_an_undo_it_goes_on_the_mark_again()
    {
        var copy = new CellBox(0, 0, 0, 10, 8, 6);
        using var rig = new Rig(copy);
        for (int i = 1; i <= 2; i++)
        {
            rig.OpenPaste();
            Assert.True(rig.Panel.PasteOnMark());
            OnTheMark(rig, Corner, copy);
            rig.Answer();
            Assert.True(rig.Panel.Apply());
            rig.Done(i);
        }
        rig.Session.AnswerAs(9_000, "undo", 2, "Undone.");
        rig.Panel.Tick();
        rig.OpenPaste();
        Assert.True(rig.Panel.PasteOnMark());
        OnTheMark(rig, Corner, copy);
        // placing never marked or cleared anything
        Assert.DoesNotContain(rig.Session.Sent, s => s.Op is "pos1" or "pos2" or "sel");
    }

    [Theory]
    [InlineData("nothing")]
    [InlineData("permission")]
    [InlineData("offline")]
    [InlineData("working")]
    public void Where_it_cannot_be_it_asks_for_nothing(string why)
    {
        using var rig = new Rig(new(0, 0, 0, 10, 8, 6));
        rig.OpenPaste();
        if (why == "nothing") rig.Session.Selection = Nothing;
        if (why == "permission") { rig.Session.Grant = rig.Session.Grant with { Tabs = ShaperTabs.All & ~ShaperTabs.Clipboard }; rig.Session.GrantChange(); rig.Panel.Tick(); }
        if (why == "offline") rig.Session.Connected = false;
        if (why == "working") Working(rig);
        int sent = rig.Session.Sent.Count;
        Assert.False(rig.Panel.PasteOnMark());
        Assert.Equal(sent, rig.Session.Sent.Count);
    }

    /// <summary>A change of the marked area under way (its preview needs one).</summary>
    private static void Working(Rig rig)
    {
        rig.Session.Selection = Area(new(0, 0, 0), new(1, 1, 1));
        Assert.True(rig.Panel.Stage(new("set")));
        rig.Answer();
        Assert.True(rig.Panel.Apply());
    }

    // ---- the Blueprints card ----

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

    private void Save(string name) =>
        File.WriteAllBytes(Path.Combine(root, name + ".kschem"), new Schematic(1, 1, 1, [Voxel.Of(5)]) { Name = name }.ToBytes());

    /// <summary>The card open with that blueprint of this PC chosen, once the folder is read.</summary>
    private static async Task Choose(Rig rig, string name)
    {
        rig.Panel.OpenJob("blueprints");
        for (int i = 0; i < 800 && !rig.Panel.Blueprints.Items.Any(c => c.Name == name); i++)
        {
            rig.Now += 1_000; rig.Panel.Tick();
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }
        rig.Panel.Blueprints.Select(rig.Panel.Blueprints.Items.Single(c => c.Name == name).Key);
    }

    [Fact]
    public async Task A_blueprint_of_this_PC_is_loaded_and_set_down_on_the_mark_of_the_click()
    {
        Save("Mill"); Save("Barn");
        var copy = new CellBox(0, 0, 0, 12, 5, 9);
        var bridge = new Bridge();
        using var rig = new Rig(copy, bridge: bridge, library: root);
        await Choose(rig, "Mill");
        Assert.True(rig.Panel.PlaceOnMark());
        Assert.Equal(["Mill"], bridge.Loaded);
        rig.Panel.Tick();
        OnTheMark(rig, Corner, copy);
        Assert.False(rig.Panel.State.Open);
        Assert.Contains("Mill", rig.Tool.Name);
        Assert.Contains("Mill", Assert.Single(rig.Said));
        // It stays in the hand after Enter, and the next one goes on the mark the same way.
        rig.Answer();
        Assert.True(rig.Panel.Apply());
        rig.Done(1);
        Assert.Contains("Mill", rig.Tool.Name);
        await Choose(rig, "Barn");
        Assert.True(rig.Panel.PlaceOnMark());
        rig.Panel.Tick();
        OnTheMark(rig, Corner, copy);
        Assert.Contains("Barn", rig.Tool.Name);
    }

    [Fact]
    public async Task The_mark_is_the_one_of_the_click_however_long_the_load_takes()
    {
        Save("Mill");
        var session = new PanelSessionTests.Session();
        using var actions = new SharePanelActions(session, new(new HttpClient(new ShareTests.FakeHttp(_ => throw new InvalidOperationException()))), root,
            Path.Combine(root, "exports"), new NoDesktop());
        var copy = new CellBox(0, 0, 0, 1, 1, 1);
        using var rig = new Rig(copy, bridge: actions, library: root, session: session);
        await Choose(rig, "Mill");
        Assert.True(rig.Panel.PlaceOnMark());
        rig.Session.Selection = Nothing; // the mark is removed while the file is on its way
        rig.Panel.Tick();
        Assert.DoesNotContain(rig.Session.Sent, s => s.Op == "paste");
        await Serve(actions, rig, refuse: false);
        OnTheMark(rig, Corner, copy);
    }

    [Fact]
    public async Task A_load_that_fails_says_so_and_the_next_place_follows_the_crosshair()
    {
        Save("Mill");
        var session = new PanelSessionTests.Session();
        using var actions = new SharePanelActions(session, new(new HttpClient(new ShareTests.FakeHttp(_ => throw new InvalidOperationException()))), root,
            Path.Combine(root, "exports"), new NoDesktop());
        var copy = new CellBox(0, 0, 0, 1, 1, 1);
        using var rig = new Rig(copy, bridge: actions, library: root, session: session);
        await Choose(rig, "Mill");
        Assert.True(rig.Panel.PlaceOnMark());
        await Serve(actions, rig, refuse: true);
        Assert.Null(rig.Panel.ArmedTool);
        Assert.DoesNotContain(rig.Session.Sent, s => s.Op == "paste");
        Assert.Equal("The server said no.", rig.Panel.BlueprintStatus);

        await Choose(rig, "Mill");
        Assert.True(rig.Panel.RunBlueprintAction(BlueprintAction.Place));
        await Serve(actions, rig, refuse: false);
        Assert.NotNull(rig.Panel.ArmedTool);
        Assert.DoesNotContain(rig.Session.Sent, s => s.Op == "paste");
    }

    /// <summary>The server answers the share bridge until it is done, and the panel ticks.</summary>
    private static async Task Serve(SharePanelActions actions, Rig rig, bool refuse)
    {
        var session = rig.Session;
        var answered = new HashSet<uint>();
        for (int i = 0; i < 4_000 && !actions.Completion.IsCompleted; i++)
        {
            actions.Tick();
            foreach (var sent in session.Sent.ToArray())
                if (sent.Op is "share.transfer" or "schem" && answered.Add(sent.Id))
                    if (refuse) session.Refuse(sent.Id, RefusalCode.Failed, "The server said no."); else session.Answer(sent.Id);
            await Task.Delay(1, TestContext.Current.CancellationToken);
        }
        await actions.Completion;
        actions.Tick();
        rig.Panel.Tick();
    }

    private sealed class NoDesktop : IShareDesktop
    {
        public Task OpenUrlAsync(string url) => Task.CompletedTask;
        public void Copy(string text) { }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_server_copy_is_set_down_on_the_mark_when_the_server_has_loaded_it(bool loads)
    {
        var copy = new CellBox(0, 0, 0, 3, 3, 3);
        using var rig = new Rig(copy, bridge: new Bridge());
        rig.Panel.OpenJob("blueprints");
        rig.Panel.Blueprints.SetServer(false, [new("hill_fort", "Me", 10, 1)]);
        rig.Panel.Blueprints.Select(rig.Panel.Blueprints.Items.Single().Key);
        Assert.True(rig.Panel.PlaceOnMark());
        var load = rig.Last;
        Assert.Equal("schem", load.Op);
        rig.Session.Selection = Nothing;
        if (loads) rig.Session.AnswerAs(load.Id, "schem", 0, "Loaded.");
        else rig.Session.Refuse(load.Id);
        rig.Panel.Tick();
        if (loads) OnTheMark(rig, Corner, copy);
        else
        {
            Assert.Null(rig.Panel.ArmedTool);
            Assert.DoesNotContain(rig.Session.Sent, s => s.Op == "paste");
        }
    }

    [Theory]
    [InlineData("nothing")]
    [InlineData("permission")]
    [InlineData("offline")]
    [InlineData("working")]
    public async Task Where_a_blueprint_cannot_go_on_the_mark_nothing_is_loaded_and_the_card_says_why(string why)
    {
        Save("Mill");
        var bridge = new Bridge();
        using var rig = new Rig(new(0, 0, 0, 4, 4, 4), bridge: bridge, library: root);
        await Choose(rig, "Mill");
        if (why == "nothing") rig.Session.Selection = Nothing;
        if (why == "permission") { rig.Session.Grant = rig.Session.Grant with { Tabs = ShaperTabs.All & ~ShaperTabs.Clipboard }; rig.Session.GrantChange(); rig.Panel.Tick(); }
        if (why == "offline") rig.Session.Connected = false;
        if (why == "working") Working(rig);
        Assert.False(rig.Panel.PlaceOnMark());
        rig.Panel.Tick();
        Assert.Empty(bridge.Loaded);
        Assert.NotEqual("", rig.Panel.BlueprintStatus);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void The_small_button_beside_Place_it_takes_nothing_from_the_picture(int actions)
    {
        // the card's right side at 1920x1080 with 100 % text and at 1280x720 with 140 %
        foreach (var (width, height, unit, text) in new[] { (420f, 620f, 1f, 1f), (242f, 300f, 2f / 3, 1.4f) })
        {
            var area = new ShaperRect(10, 10, width, height);
            var plain = new BlueprintDetailLayout(area, unit, actions, text, fit: true);
            var split = new BlueprintDetailLayout(area, unit, actions, text, fit: true, mark: true);
            Assert.Equal(plain.Picture, split.Picture);
            Assert.Equal(plain.Unit, split.Unit);
            var place = split.Action(0);
            var mark = split.OnMark;
            Assert.False(place.Overlaps(mark));
            Assert.Equal(plain.Action(0).Right, mark.Right, 2);
            Assert.Equal(place.Y, mark.Y);
            Assert.Equal(place.Height, mark.Height);
            Assert.Equal(mark.Height, mark.Width, 2);
            Assert.True(place.Width > 2 * mark.Width, $"Place it keeps the room: {place.Width} beside {mark.Width}");
            for (int i = 1; i < actions; i++) Assert.Equal(plain.Action(i), split.Action(i));
        }
    }
}
