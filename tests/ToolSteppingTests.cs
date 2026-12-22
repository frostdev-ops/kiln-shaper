using Kiln;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>ux-cards: stepping through a job's tools (Ctrl+wheel in the world, LB and RB in the card) only moves the choice. Copy,
/// Undo and Redo work the moment they are chosen, and stepping past Copy replaced the player's copy; an area shape turned the
/// marked area into itself.</summary>
public sealed class ToolSteppingTests
{
    private static ShaperPanel Panel(PanelSessionTests.Session session, long[] now, List<string>? said = null)
    {
        var p = new ShaperPanel(session) { Clock = () => now[0], EscapeToast = t => said?.Add(t) };
        p.SetGrid(.5, default);
        p.SetMaterials([new MaterialChoice(9, "Stone Block", "Blocks", new(77), new(1, 2, 3, 4))]);
        return p;
    }

    private static void Later(ShaperPanel p, long[] now)
    {
        now[0] += 5000;
        p.Tick();
    }

    public static IEnumerable<object[]> ToolsThatActAtOnce() =>
        from j in ShaperJobs.Ring.Concat(ShaperJobs.Pills)
        from v in j.Variants
        where v.Kind == JobKind.Action && v.Op != "sel"
        select new object[] { j.Id, v.Id, v.Op };

    [Fact]
    public void The_tools_that_act_at_once_are_Copy_Undo_and_Redo()
    {
        // a new one is checked below too; it is named here so nobody adds one without seeing this rule
        Assert.Equal(["copy.copy", "history.undo", "history.redo"], ToolsThatActAtOnce().Select(t => t[1]));
        foreach (var v in ShaperJobs.Ring.Concat(ShaperJobs.Pills).SelectMany(j => j.Variants))
            Assert.Equal(ToolsThatActAtOnce().Any(t => (string)t[1] == v.Id), ShaperPanel.ActsAtOnce(v));
    }

    [Theory, MemberData(nameof(ToolsThatActAtOnce))]
    public void Stepping_past_a_tool_that_acts_at_once_never_runs_it(string jobId, string id, string op)
    {
        var job = ShaperJobs.ById(jobId)!;
        foreach (var from in job.Variants)
            foreach (int step in new[] { 1, -1, 2, -3, 7 })
            {
                var session = new PanelSessionTests.Session();
                long[] now = [1000];
                using var p = Panel(session, now);
                Assert.True(p.OpenJob(jobId));                               // opens the card without running anything
                if (!ShaperPanel.ActsAtOnce(from)) Assert.True(p.Choose(jobId, from.Id));
                p.Close();
                Later(p, now);
                session.Sent.Clear();
                for (int i = 0; i < 2 * job.Variants.Count + 1; i++)
                {
                    p.Wheel(step, KeyMods.Ctrl);
                    Later(p, now);
                    if (job.Variants.Any(v => !ShaperPanel.ActsAtOnce(v))) Assert.NotEqual(id, p.CurrentVariant?.Id);
                }
                Assert.DoesNotContain(session.Sent, s => s.Op == op);
            }
    }

    [Fact]
    public void Stepping_through_Copy_and_Paste_visits_every_tool_but_Copy()
    {
        var session = new PanelSessionTests.Session();
        long[] now = [1000];
        using var p = Panel(session, now);
        var stops = ShaperJobs.ById("copy")!.Variants.Where(v => v.Id != "copy.copy").Select(v => v.Id).ToList();
        Assert.True(p.Choose("copy", stops[0]));
        p.Close();
        foreach (int way in new[] { 1, -1 })
        {
            var seen = new List<string>();
            foreach (var _ in stops) { Assert.True(p.Wheel(way, KeyMods.Ctrl)); seen.Add(p.CurrentVariant!.Id); }
            Assert.Equal(way > 0 ? [.. stops.Skip(1), stops[0]] : [.. Enumerable.Reverse(stops)], seen);
        }
        // the player chose Copy itself: the wheel goes on from there
        Assert.True(p.Choose("copy", "copy.copy"));
        Assert.True(p.Wheel(1, KeyMods.Ctrl));
        Assert.Equal(stops[0], p.CurrentVariant!.Id);
    }

    [Fact]
    public void History_has_nothing_to_step_to()
    {
        var session = new PanelSessionTests.Session();
        long[] now = [1000];
        using var p = Panel(session, now);
        Assert.True(p.OpenJob("history"));
        Later(p, now);
        session.Sent.Clear();
        Assert.False(p.Wheel(1, KeyMods.Ctrl));
        Assert.False(p.Wheel(-1, KeyMods.Ctrl));
        Assert.True(p.IsOpen);
        Assert.Empty(session.Sent);
    }

    [Theory]
    [InlineData("cuboid")]
    [InlineData("sphere")]
    [InlineData("ellipsoid")]
    [InlineData("cylinder")]
    [InlineData("polygon")]
    [InlineData("curve")]
    public void Stepping_to_an_area_shape_leaves_the_marked_area_and_a_tile_still_turns_it_into_the_shape(string shape)
    {
        var session = new PanelSessionTests.Session();
        long[] now = [1000];
        var said = new List<string>();
        using var p = Panel(session, now, said);
        var shapes = ShaperJobs.ById("area")!.Variants;
        int at = shapes.ToList().FindIndex(v => v.Value == shape);
        Assert.True(p.Choose("area", shapes[(at + shapes.Count - 1) % shapes.Count].Id));
        p.Close();
        Later(p, now);
        session.Sent.Clear(); said.Clear();
        Assert.True(p.Wheel(1, KeyMods.Ctrl));
        Later(p, now);
        var sent = Assert.Single(session.Sent, s => s.Op == "sel");
        Assert.Equal(shape, sent.Args.GetString("shape"));
        Assert.True(sent.Args.GetBool("keep"));                              // only the next areas take the shape
        Assert.Single(said);                                                 // and its clicks are said, as before
        // chosen on purpose: the marked area becomes the shape, as before
        Assert.True(p.Choose("area", shapes[at].Id));
        Later(p, now);
        Assert.False(session.Sent.Last(s => s.Op == "sel").Args.GetBool("keep"));
    }

    [Fact]
    public void Stepping_leaves_the_card_open_or_closed_as_it_was()
    {
        foreach (string id in new[] { "shapes", "ground", "copy", "area", "fill" })
        {
            var session = new PanelSessionTests.Session();
            long[] now = [1000];
            using var p = Panel(session, now);
            Assert.True(p.OpenJob(id));
            var first = p.CurrentVariant;
            Assert.True(p.Wheel(1, KeyMods.Ctrl));                           // RB in the card
            Assert.True(p.IsOpen, id);
            Assert.NotEqual(first, p.CurrentVariant);
            p.Close();
            Assert.True(p.Wheel(-1, KeyMods.Ctrl));                          // the wheel in the world
            Assert.False(p.IsOpen, id);
        }
    }
}
