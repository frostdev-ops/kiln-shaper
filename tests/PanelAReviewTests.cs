using System.Diagnostics;
using KilnShaper.Client;
using KilnShaper.Core.Schematics;
using KilnShaper.Operations;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using KilnShaper.Share;
using Xunit;
namespace KilnShaper.Tests;

/// <summary>panel-a review: every tab and feature the old tab strip reached still has a way in from the ring, the pills
/// or a card; Shaper mode ending puts the ring and card away; Place it recognises a finished load by its result.</summary>
[Collection("PanelBrushFactory")]
public sealed class PanelAReviewTests
{
    private static readonly System.Reflection.Assembly Mod = typeof(ShaperPanel).Assembly;
    private static IEnumerable<ShaperJob> Jobs => ShaperJobs.Ring.Concat(ShaperJobs.Pills);
    private static readonly ShaperGrant Builder = new(true, false, "builder", ShaperTabs.Builder, 4_000_000, 100, 10, false, true, true, true, true, false, 64, "Ready");

    private static IShaperPanelTab[] RegisteredTabs() => OperationRegistry.DiscoverTypes<IShaperPanelTab>(Mod)
        .Select(t => OperationRegistry.Create<IShaperPanelTab>(t, null)).OfType<IShaperPanelTab>().ToArray();

    [Fact] public void Every_registered_tab_is_hosted_by_a_job_and_a_features_own_tab_beats_the_placeholder()
    {
        var tabs = RegisteredTabs();
        Assert.Contains(tabs, t => t is KilnShaper.Props.PropsPanelTab);
        foreach (var tab in tabs)
        {
            var job = Jobs.FirstOrDefault(j => j.Tab == tab.Tab);
            Assert.True(job is not null, $"{tab.GetType().Name} ({tab.Tab}) has no ring sector or pill.");
            Assert.False(ShaperPanel.DrawsItself(job!.Id), $"{job.Id} draws its own card, so {tab.GetType().Name} would never show.");
            Assert.True(ShaperJobs.Allowed(job, new PanelSessionTests.Session().Grant), $"an admin can't open {job.Id}.");
            if (tab is not EmptyPanelSlot)
                Assert.Same(tab, ShaperPanel.HostedTab(tabs, tab.Tab));
        }
        // The feature lanes' tabs (M5 props, M6 chests, M7 zones, M8 tuning) are all real, not "not ready" slots.
        foreach (var t in new[] { ShaperTabs.Props, ShaperTabs.Chests, ShaperTabs.Zones, ShaperTabs.Tuning })
            Assert.IsNotAssignableFrom<EmptyPanelSlot>(ShaperPanel.HostedTab(tabs, t));
    }

    [Fact] public void Every_tab_flag_has_a_way_in_and_admin_areas_show_only_to_groups_that_have_them()
    {
        foreach (var flag in Enum.GetValues<ShaperTabs>().Where(f => f != 0 && (f & (f - 1)) == 0))
            Assert.True(Jobs.Any(j => j.Tab == flag || j.Variants.Any(v => v.Tab == flag)), $"{flag} has no way in.");
        var builderPills = ShaperJobs.VisiblePills(Builder).Select(p => p.Id).ToArray();
        Assert.Equal(["settings"], builderPills);
        Assert.Equal(["chests", "zones", "tuning", "settings"], ShaperJobs.VisiblePills(new PanelSessionTests.Session().Grant).Select(p => p.Id));
        Assert.All(ShaperJobs.Ring, j => Assert.True(ShaperJobs.Allowed(j, Builder), $"a builder can't use {j.Id}."));
    }

    [Fact] public void Every_client_feature_has_a_job_that_reaches_it()
    {
        var reach = new Dictionary<string, string>
        {
            ["ShareClientRuntime"] = "blueprints", ["PropsClientRuntime"] = "props", ["TuningClientRuntime"] = "tuning",
            ["BrushClientRuntime"] = "ground", ["ZonesClientRuntime"] = "zones", ["BrushHologram"] = "ground", ["CurveClientFeature"] = "area",
            ["PlanViewClientFeature"] = "settings", ["AreaShapeClientFeature"] = "area",
        };
        var features = OperationRegistry.DiscoverTypes<IShaperClientFeature>(Mod).Select(t => t.Name).ToArray();
        Assert.NotEmpty(features);
        foreach (var name in features)
        {
            Assert.True(reach.TryGetValue(name, out var id), $"{name} is new: add its way in to this table.");
            Assert.NotNull(ShaperJobs.ById(id!));
        }
    }

    [Fact] public void Every_function_of_the_old_tabs_is_a_variant_somewhere()
    {
        var ops = Jobs.SelectMany(j => j.Variants).Select(v => v.Op).ToHashSet();
        string[] fills = ["set", "replace", "walls", "outline", "floor", "ceiling", "hollow", "overlay", "excavate", "smooth", "flatten", "raise", "lower", "tapestry"];
        foreach (var op in fills.Concat(["copy", "cut", "paste", "stack", "move", "undo", "redo", "sel", "brush"])) Assert.Contains(op, ops);
        var brushes = Jobs.SelectMany(j => j.Variants).Where(v => v.Op == "brush").Select(v => v.Value).ToHashSet();
        foreach (var kind in new[] { "add", "dig", "smooth", "paint", "flatten", "replace" }) Assert.Contains(kind, brushes);
        var areas = Jobs.SelectMany(j => j.Variants).Where(v => v.Op == "sel").Select(v => v.Value).ToHashSet();
        foreach (var shape in new[] { "cuboid", "sphere", "ellipsoid", "cylinder", "polygon" }) Assert.Contains(shape, areas);
        var shapes = ShaperJobs.ById("shapes")!.Variants;
        Assert.Equal(ShapeChoices.All.Count, shapes.Count);
        Assert.All(ShapeChoices.All, s => Assert.Contains(shapes, v => v.Op == s.Id));
        // Cards the panel draws itself: Blueprints (save to PC, pull, server library, gallery), History, Settings (kept areas).
        foreach (var id in new[] { "blueprints", "history", "settings", "area", "copy" }) Assert.True(ShaperPanel.DrawsItself(id));
    }

    // ---- input safety ----

    [Fact] public void Leaving_Shaper_mode_puts_the_ring_and_the_card_away()
    {
        var session = new PanelSessionTests.Session(); using var p = new ShaperPanel(session) { Clock = () => 1000 };
        p.ModeChanged(true);
        p.TabDown();
        Assert.True(p.IsOpen); Assert.Equal(PaletteMode.Held, p.Palette.Mode);
        p.ModeChanged(false);                                   // death, a game menu, a world change: the Tab release is lost
        Assert.False(p.IsOpen); Assert.Equal(PaletteMode.Closed, p.Palette.Mode);
        p.TabUp();                                              // a late release picks nothing
        Assert.False(p.IsOpen); Assert.Null(p.ArmedTool);

        p.ModeChanged(true); Assert.True(p.OpenJob("fill")); Assert.True(p.IsOpen);
        p.ModeChanged(false);
        Assert.False(p.IsOpen);
        Assert.Equal("fill", p.CurrentJob?.Id);                 // the choice is kept for next time
    }

    // ---- Place it ----

    private sealed class Desktop : IShareDesktop
    {
        public Task OpenUrlAsync(string url) => Task.CompletedTask;
        public void Copy(string text) { }
    }

    private static async Task Drive(SharePanelActions actions, PanelSessionTests.Session session, Func<(uint Id, string Op, ShaperArgs Args), bool> ok)
    {
        int seen = 0; var watch = Stopwatch.StartNew();
        while (!actions.Completion.IsCompleted && watch.Elapsed < TimeSpan.FromSeconds(5))
        {
            actions.Tick();
            while (seen < session.Sent.Count)
            {
                var r = session.Sent[seen++];
                if (r.Args.GetString("action") == "drop") continue;
                if (ok((r.Id, r.Op, r.Args))) session.Answer(r.Id); else session.Refuse(r.Id);
            }
            await Task.Delay(1, TestContext.Current.CancellationToken);
        }
        Assert.True(actions.Completion.IsCompleted, "The load did not finish.");
        await actions.Completion; actions.Tick();
    }

    [Theory] [InlineData(true)] [InlineData(false)]
    public async Task Place_it_arms_paste_only_when_the_load_really_finished(bool serverLoads)
    {
        string root = Path.Combine(Environment.GetEnvironmentVariable("SHAPER_TEST_TEMP") ?? AppContext.BaseDirectory, "panel-place-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root); string path = Path.Combine(root, "hut.kschem"); File.WriteAllBytes(path, ShareTests.FileBytes());
            var session = new PanelSessionTests.Session();
            using var http = new HttpClient(new ShareTests.FakeHttp(_ => throw new InvalidOperationException("No HTTP calls are allowed.")));
            using var actions = new SharePanelActions(session, new(http), root, Path.Combine(root, "exports"), new Desktop());
            int before = actions.LoadsDone;
            Assert.False(ShaperPanel.LoadedForPlace(actions, before));
            actions.Load(new SchematicLibraryEntry(path, "Hut", new(2, 1, 1), 2, 0, "", [], null, null, 1, DateTime.UtcNow));
            await Drive(actions, session, r => serverLoads || r.Op != "schem");
            Assert.Equal(serverLoads, ShaperPanel.LoadedForPlace(actions, before));
            Assert.False(ShaperPanel.LoadedForPlace(actions, actions.LoadsDone));   // an old load never counts for the next one
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

}
