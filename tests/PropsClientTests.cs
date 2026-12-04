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

    internal sealed class Session : IShaperSession
    {
        public bool Connected => true;
        public ShaperGrant Grant => ShaperGrant.None with { CanUse = true, Admin = true, Props = true, Tabs = ShaperTabs.All };
        public ShaperSelectionState Selection => new(0, null, null, null, 0);
        public bool Temporary { get; set; }
        public List<(string Op, ShaperArgs Args)> Sent { get; } = [];
        public uint Send(string op, ShaperArgs? args = null, RequestFlags flags = RequestFlags.None, SelectionWire? selection = null, long seed = 0)
        { Sent.Add((op, args ?? new())); return (uint)Sent.Count; }
        public void Cancel(uint id) { }
#pragma warning disable CS0067
        public event Action<ShaperGrant>? GrantChanged;
        public event Action<ShaperSelectionState>? SelectionChanged;
        public event Action<ShaperProgress>? Progress;
        public event Action<ShaperResult>? Result;
        public event Action<ShaperRefusal>? Refusal;
        public event Action<ShaperPreview>? Preview;
#pragma warning restore CS0067
        public void Answer(uint id, string op, ShaperArgs data) => Result?.Invoke(new(id, op, true, 0, 0, "Ready", data));
    }
}
