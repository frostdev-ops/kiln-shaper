using Kiln;
using KilnShaper.Client;
using KilnShaper.Props;
using KilnShaper.Protocol;
using Xunit;

namespace KilnShaper.Tests;

public sealed class PropsClientTests
{
    [Fact]
    public void Old_picker_results_do_not_replace_a_new_search_and_dispose_unsubscribes()
    {
        var session = new Session();
        var model = new PropsClientModel(session, action => action());
        model.Load("chair");
        model.Load("table");
        session.Answer(1, "props-list", new ShaperArgs().Set("p0", PropChoiceWire.Encode(PropsCatalogueTests.Chair)).Set("categories", "[]"));
        Assert.Empty(model.Snapshot.Choices);
        session.Answer(2, "props-list", new ShaperArgs().Set("p0", PropChoiceWire.Encode(PropsCatalogueTests.Chair)).Set("categories", "[\"Furniture\"]"));
        Assert.Single(model.Snapshot.Choices);
        model.Dispose();
        session.Answer(2, "props-list", new ShaperArgs().Set("categories", "[]"));
        Assert.Single(model.Snapshot.Choices);
        model.Load();
        Assert.Equal(2, session.Sent.Count);
    }

    [Fact]
    public void New_world_clears_material_and_stale_wall_results_cannot_repopulate_it()
    {
        var session = new Session();
        using var model = new PropsClientModel(session, action => action());
        model.Tool = new(Template: PropsCatalogueTests.Chair, FreeHammer: true, Material: 5);
        model.Send("props-walls");
        model.ClearWorld();
        Assert.Null(model.Tool.Template);
        Assert.False(model.Tool.FreeHammer);
        Assert.Equal(0, model.Tool.Material);
        var outline = new PropWallOutline(new(10), new(1, 2, 3), System.Numerics.Quaternion.Identity, System.Numerics.Vector3.One);
        session.Answer(1, "props-walls", new ShaperArgs().Set("w0", outline.Encode()));
        Assert.Empty(model.Snapshot.Walls);
    }

    [Fact]
    public void Choosing_another_edit_tool_releases_the_prop_wheel_and_hammer_mode()
    {
        var session = new Session();
        using var model = new PropsClientModel(session, action => action());
        model.Tool = new(Template: PropsCatalogueTests.Chair, FreeHammer: true);
        session.Answer(1, "set", new ShaperArgs());
        Assert.Null(model.Tool.Template);
        Assert.False(model.Tool.FreeHammer);
    }

    [Fact]
    public void Requests_are_client_intent_only_and_materials_page_until_the_server_is_done()
    {
        var session = new Session();
        using var model = new PropsClientModel(session, action => action());
        model.LoadMaterials();
        session.Answer(1, "props-materials", new ShaperArgs().Set("m0", "{\"Material\":5,\"DisplayName\":\"Stone\",\"Icon\":12}").Set("next", 16));
        Assert.Equal(2, session.Sent.Count);
        Assert.Equal(16, session.Sent[1].Args.GetInt("offset"));
        Assert.Equal("Stone", Assert.Single(model.Snapshot.Materials).DisplayName);
    }

    // UXB-11
    [Fact]
    public void The_number_of_chosen_props_follows_the_server_and_a_new_area_ends_it()
    {
        var session = new Session();
        using var model = new PropsClientModel(session, action => action());
        void Choose(int count) { model.Send("props-select"); session.Answer((uint)session.Sent.Count, "props-select", new ShaperArgs().Set("count", count)); }
        Choose(3);
        Assert.Equal(3, model.Snapshot.Selected);
        session.Answer(9, "prop-delete", new ShaperArgs().Set("selected", 0), journal: 40);
        Assert.Equal(0, model.Snapshot.Selected);

        Choose(2);
        session.Mark(new(0, null, null, null, 0)); // the same area again (a reconnect, a repeated message)
        Assert.Equal(2, model.Snapshot.Selected);
        session.Mark(new(5, null, new(1, 2, 3), null, 0));
        Assert.Equal(0, model.Snapshot.Selected);

        Choose(2);
        session.Answer(10, "undo", new ShaperArgs(), journal: 41); // a later change that wasn't about props
        Assert.Equal(2, model.Snapshot.Selected);
        session.Answer(11, "undo", new ShaperArgs(), journal: 40); // the removal: its props came back as new ones
        Assert.Equal(0, model.Snapshot.Selected);
    }

    // OBJ-B
    [Fact]
    public void Another_tools_refusal_neither_shows_on_the_props_tab_nor_stops_it_from_loading()
    {
        var session = new Session();
        using var model = new PropsClientModel(session, action => action());
        session.Refuse(77, "set", "Pick a material first.");
        session.Answer(78, "prop-place", new ShaperArgs());
        Assert.True(model.Snapshot.Fresh);
        model.Load();
        Assert.False(model.Snapshot.Fresh);
        string loading = model.Snapshot.Status;
        session.Refuse(79, "brush", "Too far away.");
        model.SendWalls();
        session.Refuse((uint)session.Sent.Count, "props-walls", "Slow down.");
        Assert.Equal(loading, model.Snapshot.Status);
        session.Refuse(80, "prop-move", "Nothing to change.");
        Assert.Equal("Nothing to change.", model.Snapshot.Status);
        session.Refuse(1, "props-list", "Too many requests.");
        Assert.Equal("Too many requests.", model.Snapshot.Status);
    }

    // OBJ-D
    [Fact]
    public void Selecting_the_aimed_prop_with_nothing_there_says_what_to_do()
    {
        var session = new Session();
        using var model = new PropsClientModel(session, action => action());
        model.NothingAimed();
        Assert.Equal("Aim at a prop first.", model.Snapshot.Shown);
        Assert.Empty(session.Sent);
    }

    // PERF-5
    [Fact]
    public void An_answer_about_the_aimed_object_alone_keeps_the_walls_already_known()
    {
        var session = new Session();
        using var model = new PropsClientModel(session, action => action());
        var outline = new PropWallOutline(new(10), new(1, 2, 3), System.Numerics.Quaternion.Identity, System.Numerics.Vector3.One);
        model.SendWalls();
        Assert.False(session.Sent[0].Args.Has(NearbyWallsOperation.LookOnly));
        session.Answer(1, "props-walls", new ShaperArgs().Set("w0", outline.Encode()));
        model.SendWalls(new(1, 2, 3), 5, walls: false);
        Assert.True(session.Sent[1].Args.GetBool(NearbyWallsOperation.LookOnly));
        session.Answer(2, "props-walls", new ShaperArgs().Set(NearbyWallsOperation.LookOnly, true));
        Assert.Single(model.Snapshot.Walls);
        model.SendWalls();
        session.Answer(3, "props-walls", new ShaperArgs());
        Assert.Empty(model.Snapshot.Walls);
    }

    [Fact]
    public void An_edit_of_the_players_own_asks_for_the_walls_again_once()
    {
        var session = new Session();
        using var model = new PropsClientModel(session, action => action());
        session.Answer(1, "props-list", new ShaperArgs());
        Assert.False(model.TakeEdited());
        session.Answer(2, "prop-place", new ShaperArgs(), journal: 7);
        Assert.True(model.TakeEdited());
        Assert.False(model.TakeEdited());
    }

    [Theory]
    [InlineData("refused")]
    [InlineData("failed")]
    [InlineData("not sent")]
    public void A_walls_request_without_an_answer_is_asked_again(string how)
    {
        var session = new Session { Full = how == "not sent" };
        using var model = new PropsClientModel(session, action => action());
        model.SendWalls(new(1, 2, 3), 5, walls: false);
        if (how == "refused") session.Refuse(1, "props-walls", "Slow down.");
        if (how == "failed") session.Fail(1, "props-walls", "Not now.");
        Assert.True(model.TakeEdited());
        Assert.False(model.TakeEdited());
    }

    [Fact]
    public void A_slow_answer_with_the_walls_counts_after_the_aimed_object_was_asked_about()
    {
        var session = new Session();
        using var model = new PropsClientModel(session, action => action());
        var outline = new PropWallOutline(new(10), new(1, 2, 3), System.Numerics.Quaternion.Identity, System.Numerics.Vector3.One);
        model.SendWalls(new(1, 2, 3), 5);
        model.SendWalls(new(4, 2, 3), 6, walls: false);
        session.Answer(1, "props-walls", new ShaperArgs().Set("w0", outline.Encode())
            .Set(PropLook.Key, new PropLook(10, "Chair", PropsCatalogueTests.Chair, new(1, 2, 3), System.Numerics.Quaternion.Identity, 1, 0).Encode()));
        Assert.Single(model.Snapshot.Walls);
        Assert.Null(model.Snapshot.Look); // it is about the object aimed at before
    }

    internal sealed class Session : IShaperSession
    {
        /// <summary>The next requests can't go out.</summary>
        public bool Full { get; set; }
        public bool Connected => true;
        public ShaperGrant Grant => ShaperGrant.None with { CanUse = true, Admin = true, Props = true, Tabs = ShaperTabs.All };
        public ShaperSelectionState Selection { get; set; } = new(0, null, null, null, 0);
        public bool Temporary { get; set; }
        public bool LineInFront { get; set; }
        public List<(string Op, ShaperArgs Args)> Sent { get; } = [];
        public uint Send(string op, ShaperArgs? args = null, RequestFlags flags = RequestFlags.None, SelectionWire? selection = null, long seed = 0)
        { if (Full) return 0; Sent.Add((op, args ?? new())); return (uint)Sent.Count; }
        public void Cancel(uint id) { }
#pragma warning disable CS0067
        public event Action<ShaperGrant>? GrantChanged;
        public event Action<ShaperSelectionState>? SelectionChanged;
        public event Action<ShaperProgress>? Progress;
        public event Action<ShaperResult>? Result;
        public event Action<ShaperRefusal>? Refusal;
        public event Action<ShaperPreview>? Preview;
#pragma warning restore CS0067
        public void Answer(uint id, string op, ShaperArgs data) => Answer(id, op, data, 0);
        public void Answer(uint id, string op, ShaperArgs data, long journal) => Result?.Invoke(new(id, op, true, 0, journal, "Ready", data));
        public void Fail(uint id, string op, string text) => Result?.Invoke(new(id, op, false, 0, 0, text, new ShaperArgs()));
        public void Refuse(uint id, string op, string text) => Refusal?.Invoke(new(id, op, RefusalCode.WorldRefused, text));
        public void Mark(ShaperSelectionState marked) => SelectionChanged?.Invoke(marked);
    }
}
