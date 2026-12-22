using System.Diagnostics;
using System.Security.Cryptography;
using KilnShaper.Client;
using KilnShaper.Core.Schematics;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Share;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>A save never replaces another Blueprint unless the player said so, and the card says what it takes.</summary>
public sealed class SaveBlueprintTests : IDisposable
{
    private readonly string root = Path.Combine(AppContext.BaseDirectory, "save-names-" + Guid.NewGuid().ToString("N"));
    public SaveBlueprintTests() => Directory.CreateDirectory(root);
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }

    private sealed class Desktop : IShareDesktop
    {
        public Task OpenUrlAsync(string url) => throw new InvalidOperationException();
        public void Copy(string text) { }
    }

    private sealed class Bridge : ISchematicPanelActions
    {
        public List<(string Name, bool Area, bool Replace)> Saves = [];
        public bool Available => false;
        public bool CanSave => true;
        public string Status => "";
        public void Load(SchematicLibraryEntry entry) { }
        public void Share(SchematicLibraryEntry entry) { }
        public void ImportCode(string canonicalCode) { }
        public void Export(SchematicLibraryEntry entry) { }
        public void DrawGallery(PanelTabContainer container) { }
        public void SaveBlueprintAs(string name, bool fromSelection, bool includeTerrain, bool includeProps, bool replace) => Saves.Add((name, fromSelection, replace));
    }

    private SharePanelActions Actions(PanelSessionTests.Session session) =>
        new(session, new(new HttpClient(new ShareTests.FakeHttp(_ => throw new InvalidOperationException("Saving needs no website.")))), root, Path.Combine(root, "exports"), new Desktop());

    /// <summary>A server that keeps <paramref name="copies"/> and answers a save and a pull of <paramref name="file"/>.</summary>
    private static async Task Serve(SharePanelActions actions, PanelSessionTests.Session session, byte[] file, params string[] copies)
    {
        int seen = 0; var watch = Stopwatch.StartNew();
        while (!actions.Completion.IsCompleted && watch.Elapsed < TimeSpan.FromSeconds(10))
        {
            actions.Tick();
            for (; seen < session.Sent.Count; seen++)
            {
                var sent = session.Sent[seen];
                if (sent.Op == "schem") { session.Answer(sent.Id, data: new ShaperArgs().Set("saved.name", sent.Args.GetString("name").Replace('_', ' '))); continue; }
                switch (sent.Args.GetString("phase"))
                {
                    case "list":
                        var rows = new ShaperArgs().Set("count", copies.Length).Set("total", copies.Length);
                        for (int i = 0; i < copies.Length; i++) rows.Set($"row.{i}.name", copies[i]);
                        session.Answer(sent.Id, data: rows); break;
                    case "begin": session.Answer(sent.Id, data: new ShaperArgs().Set("length", file.Length).Set("sha256", Convert.ToHexString(SHA256.HashData(file)))); break;
                    case "drop": break;
                    default: int offset = sent.Args.GetInt("offset"); session.Answer(sent.Id, data: ShareTransferPages.Encode(new(offset, file[offset..]))); break;
                }
            }
            await Task.Delay(1, TestContext.Current.CancellationToken);
        }
        await actions.Completion;
        actions.Tick();
    }

    [Theory]
    [InlineData("my_build", "", "my_build")]
    [InlineData("my_build", "my_build", "my_build_2")]
    [InlineData("my_build", "my_build,my_build_2,my_build_3", "my_build_4")]
    [InlineData("castle_7", "castle_7", "castle_8")]
    [InlineData("castle_0", "castle_0", "castle_2")]
    public void The_next_free_name_counts_up(string wanted, string taken, string next) =>
        Assert.Equal(next, BlueprintNames.Next(wanted, taken.Split(',').Contains));

    [Fact]
    public void The_next_free_name_of_a_very_long_one_is_still_a_name_that_can_be_saved()
    {
        string longest = new('a', 64);
        string next = BlueprintNames.Next(longest, n => n == longest);
        Assert.Equal(64, next.Length); Assert.EndsWith("_2", next); Assert.True(ShareServerLibrary.SafeName(next));
    }

    [Fact]
    public void A_file_of_that_name_is_never_overwritten_by_a_new_one()
    {
        byte[] mine = ShareTests.FileBytes(8), other = ShareTests.FileBytes(9);
        SharePersonalFiles.Save(root, "tower", mine, default);
        string path = SharePersonalFiles.SaveNew(root, "tower", other, default);
        Assert.Equal("tower_2.kschem", Path.GetFileName(path));
        Assert.Equal(mine, File.ReadAllBytes(Path.Combine(root, "tower.kschem"))); Assert.Equal(other, File.ReadAllBytes(path));
        Assert.Throws<IOException>(() => SharePersonalFiles.Save(root, "tower", other, default, replace: false));
    }

    [Fact]
    public async Task Save_asks_before_it_replaces_a_Blueprint_of_this_PC_and_replaces_it_at_the_second_press()
    {
        byte[] old = ShareTests.FileBytes(8), made = ShareTests.FileBytes(9);
        SharePersonalFiles.Save(root, "castle", old, default);
        var session = new PanelSessionTests.Session(); using var actions = Actions(session);
        long now = 1000;
        using var panel = new ShaperPanel(session) { BlueprintActionsOverride = actions, Clock = () => now };
        panel.BlueprintSaveName = "Castle";
        Assert.False(panel.PressSaveBlueprint());
        Assert.Equal("castle", panel.BlueprintSaveAsks);
        Assert.Empty(session.Sent); // asking changes nothing
        Assert.Contains("castle", panel.BlueprintStatus);

        panel.BlueprintSaveName = "castle2"; Assert.Null(panel.BlueprintSaveAsks); // another name: nothing to replace
        Assert.Equal("", panel.BlueprintStatus);
        panel.BlueprintSaveName = "Castle"; Assert.False(panel.PressSaveBlueprint());
        Assert.False(panel.PressSaveBlueprint()); // the second half of a double click on Save is no "Replace castle"
        Assert.Equal("castle", panel.BlueprintSaveAsks); Assert.Empty(session.Sent);
        now += ShaperPanel.SeenMs;
        Assert.True(panel.PressSaveBlueprint());
        await Serve(actions, session, made, "castle");
        Assert.Equal(made, File.ReadAllBytes(Path.Combine(root, "castle.kschem")));
        Assert.Single(session.Sent, s => s.Op == "schem");
    }

    [Fact]
    public async Task A_copy_only_the_server_still_has_asks_too_and_nothing_is_sent_to_save()
    {
        var session = new PanelSessionTests.Session(); using var actions = Actions(session);
        long now = 1000;
        using var panel = new ShaperPanel(session) { BlueprintActionsOverride = actions, Clock = () => now };
        panel.BlueprintSaveName = "castle";
        Assert.True(panel.PressSaveBlueprint()); // the panel hasn't read the server's list yet
        await Serve(actions, session, ShareTests.FileBytes(8), "Castle");
        Assert.DoesNotContain(session.Sent, s => s.Op == "schem");
        Assert.Equal("castle", actions.TakenName); Assert.Null(actions.SavedName);
        await TickUntil(panel, () => panel.BlueprintSaveAsks is not null);
        Assert.Equal("castle", panel.BlueprintSaveAsks);
        now += ShaperPanel.SeenMs;
        Assert.True(panel.PressSaveBlueprint());
        await Serve(actions, session, ShareTests.FileBytes(8), "Castle");
        Assert.True(File.Exists(Path.Combine(root, "castle.kschem")));
    }

    /// <summary>The server reads "_" as a space and drops spaces at the ends: "_castle" was sent as a new name and replaced
    /// "castle" without a word.</summary>
    [Theory]
    [InlineData("_castle", "Castle")]
    [InlineData("my__ build ", "my build")]
    [InlineData("MY BUILD_", "my build")]
    public async Task A_name_the_server_reads_as_a_taken_one_asks_too(string typed, string there)
    {
        var session = new PanelSessionTests.Session(); using var actions = Actions(session);
        using var panel = new ShaperPanel(session) { BlueprintActionsOverride = actions };
        panel.BlueprintSaveName = typed;
        Assert.True(panel.PressSaveBlueprint());
        await Serve(actions, session, ShareTests.FileBytes(8), there);
        Assert.DoesNotContain(session.Sent, s => s.Op == "schem");
        await TickUntil(panel, () => panel.BlueprintSaveAsks is not null);
        Assert.Equal(there.ToLowerInvariant().Replace(' ', '_'), panel.BlueprintSaveAsks);
    }

    [Fact]
    public async Task A_name_typed_while_the_last_one_is_saved_stays_and_is_never_asked_about()
    {
        var session = new PanelSessionTests.Session(); using var actions = Actions(session);
        using var panel = new ShaperPanel(session) { BlueprintActionsOverride = actions };
        panel.BlueprintSaveName = "castle"; Assert.True(panel.PressSaveBlueprint());
        panel.BlueprintSaveName = "tower";
        await Serve(actions, session, ShareTests.FileBytes(8));
        await TickUntil(panel, () => panel.BlueprintStatus.Contains("castle", StringComparison.Ordinal));
        Assert.Equal("tower", panel.BlueprintSaveName);

        panel.BlueprintSaveName = "keep"; Assert.True(panel.PressSaveBlueprint());
        panel.BlueprintSaveName = "tower";
        await Serve(actions, session, ShareTests.FileBytes(8), "Keep");
        Assert.Equal("keep", actions.TakenName);
        await TickUntil(panel, () => panel.BlueprintStatus.Length == 0);
        Assert.Null(panel.BlueprintSaveAsks);
    }

    [Fact]
    public async Task After_a_save_the_name_field_holds_the_next_free_name()
    {
        var session = new PanelSessionTests.Session(); using var actions = Actions(session);
        using var panel = new ShaperPanel(session) { BlueprintActionsOverride = actions };
        Assert.Equal("my_build", panel.BlueprintSaveName);
        Assert.True(panel.PressSaveBlueprint());
        await Serve(actions, session, ShareTests.FileBytes(8));
        await TickUntil(panel, () => panel.BlueprintSaveName != "my_build");
        Assert.Equal("my_build_2", panel.BlueprintSaveName);
        Assert.Contains("my_build", panel.Message);
        Assert.Null(panel.BlueprintSaveAsks);
    }

    [Fact]
    public async Task A_server_blueprint_saved_to_this_PC_keeps_the_one_there_and_the_same_one_is_not_saved_twice()
    {
        byte[] mine = ShareTests.FileBytes(8), theirs = ShareTests.FileBytes(9);
        SharePersonalFiles.Save(root, "tower", mine, default);
        var session = new PanelSessionTests.Session(); using var actions = Actions(session);
        actions.Pull("tower", library: true);
        await Serve(actions, session, theirs);
        Assert.Equal(mine, File.ReadAllBytes(Path.Combine(root, "tower.kschem")));
        Assert.Equal(theirs, File.ReadAllBytes(Path.Combine(root, "tower_2.kschem")));
        Assert.Contains("tower_2", actions.Status);

        actions.Pull("tower_2", library: true);
        await Serve(actions, session, theirs);
        Assert.Equal(2, Directory.GetFiles(root, "*.kschem").Length);
        Assert.Contains("tower_2", actions.Status);
    }

    /// <summary>UXB-19: after "Your copy" was chosen once, a newly marked area was ignored and the old copy saved again.</summary>
    [Fact]
    public void Save_takes_the_area_again_once_a_new_one_is_marked()
    {
        var session = new PanelSessionTests.Session(); var bridge = new Bridge();
        using var panel = new ShaperPanel(session) { BlueprintActionsOverride = bridge };
        Assert.True(panel.SavesMarkedArea);
        panel.SaveFromCopy(true); Assert.False(panel.SavesMarkedArea);
        panel.BlueprintSaveName = "one"; Assert.True(panel.PressSaveBlueprint()); Assert.False(bridge.Saves[^1].Area);
        session.Selection = session.Selection with { Selection = new(SelectionShape.Cuboid, new(4, 0, 0, 3, 3, 3), 1, []) };
        Assert.True(panel.SavesMarkedArea);
        panel.BlueprintSaveName = "two"; Assert.True(panel.PressSaveBlueprint()); Assert.True(bridge.Saves[^1].Area);
        session.Selection = session.Selection with { Selection = null };
        Assert.False(panel.SavesMarkedArea);
    }

    /// <summary>With nothing marked and nothing copied the gold button could be pressed, and only the server's refusal said why not.</summary>
    [Fact]
    public void Save_says_what_it_waits_for_while_there_is_nothing_to_save()
    {
        var session = new PanelSessionTests.Session();
        using var panel = new ShaperPanel(session) { BlueprintActionsOverride = new Bridge() };
        Assert.Null(panel.NothingToSave); // the marked area
        panel.SaveFromCopy(true);
        Assert.Equal("Nothing copied yet. Mark an area and copy it.", panel.NothingToSave);
        session.Selection = session.Selection with { Selection = null };
        Assert.Equal("Mark an area first.", panel.NothingToSave);
        session.Copy = new(0, 0, 0, 3, 3, 3);
        Assert.Null(panel.NothingToSave);
        session.Copy = null; session.ServerCan = ServerCan.None; // 1.7.2 never says whether there is a copy
        Assert.Null(panel.NothingToSave);
    }

    private static async Task TickUntil(ShaperPanel panel, Func<bool> done)
    {
        var watch = Stopwatch.StartNew();
        while (!done() && watch.Elapsed < TimeSpan.FromSeconds(10)) { panel.Tick(); await Task.Delay(5, TestContext.Current.CancellationToken); }
        Assert.True(done());
    }
}
