using System.Numerics;
using Kiln;
using KilnShaper.Props;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>What a preview may take from an earlier search for objects' bodies, and for how long, when Kiln couldn't look at everything.
/// The reasons are Kiln's own words.</summary>
public sealed class RememberedBodiesTests
{
    private const string Ground = "a streaming cell of the box is not loaded", Unmeasured = "some props' collider extents are unknown";
    private static readonly PlacedProp Chair = PropsFixture.Chair(new(10), new(1, 2, 3));
    private readonly RememberedBodies bodies;
    private Func<WorldAabb, bool> loaded = _ => true;
    private int unmeasured, searches;
    private bool ready = true;
    private long now = 1_000;

    public RememberedBodiesTests() => bodies = new(Search,
        (min, max) => new WorldAabb(min, max).Contains(Chair.Position) ? [Chair] : [], id => id == Chair.Entity ? Chair : null, () => now);

    private PropOverlap Search(WorldPosition min, WorldPosition max)
    {
        searches++;
        if (!ready) return new([], false, "not every candidate could be decided");
        var box = new WorldAabb(min, max);
        string[] why = [.. unmeasured > 0 ? [Unmeasured] : Array.Empty<string>(), .. loaded(box) ? [] : new[] { Ground }];
        var body = new WorldAabb(new(.5, 2, 2.5), new(1.5, 3, 3.5));
        return new(body.Intersects(box) ? [new Kiln.PropGeometry(Chair, null, null, "") { Collider = body }] : [], why.Length == 0, string.Join("; ", why))
        {
            Scanned = 100, Undecided = unmeasured,
        };
    }

    private PropOverlap At(double x) => bodies.Meeting(new(x, 0, 0), new(x + 4, 6, 6));

    private int SearchesOf(Action ask)
    {
        int before = searches;
        ask();
        return searches - before;
    }

    [Fact]
    public void Ground_that_is_still_loading_is_asked_about_again_soon()
    {
        // Lab, 12-22: complete about 6 s after the player arrived, with nothing else changed.
        loaded = _ => false;
        Assert.Contains("not loaded", At(0).Reason);
        now += RememberedBodies.Loading - 1;
        Assert.Equal(0, SearchesOf(() => Assert.False(At(0).Complete))); // aiming on doesn't ask each time
        Assert.Equal(1, SearchesOf(() => Assert.False(At(1).Complete))); // the box alone
        loaded = _ => true;
        now += RememberedBodies.Loading;
        Assert.InRange(RememberedBodies.Loading, 1_000, 3_000);
        Assert.Equal(1, SearchesOf(() => Assert.True(At(0).Complete)));
        Assert.Equal(0, SearchesOf(() => Assert.True(At(2).Complete))); // with room round it again
    }

    [Fact]
    public void The_edge_of_the_loaded_ground_makes_only_previews_there_ask_for_each_step()
    {
        loaded = area => area.Min.X >= 0;
        Assert.True(At(0).Complete);
        Assert.Equal(1, SearchesOf(() => Assert.True(At(1).Complete)));
        Assert.Equal(1, SearchesOf(() => At(100)));
        Assert.Equal(0, SearchesOf(() => { At(101); At(102); }));
    }

    [Fact]
    public void An_answer_names_the_ground_only_when_it_is_the_boxs_own()
    {
        unmeasured = 1;
        loaded = area => area.Min.X >= 0;
        Assert.Equal(Unmeasured, At(0).Reason);
        now += 30_000; // that object is the same for every box: remembered as long as any answer
        Assert.Equal(0, SearchesOf(() => At(0)));
        Assert.Contains(Ground, At(-1).Reason);
    }

    [Fact]
    public void Kiln_is_asked_once_when_it_cannot_look_at_all_and_again_the_next_time()
    {
        ready = false;
        Assert.Equal(1, SearchesOf(() => Assert.False(At(0).Complete)));
        ready = true;
        Assert.Equal(1, SearchesOf(() => Assert.Single(At(0).Matches)));
        Assert.Equal(0, SearchesOf(() => At(1)));
    }
}
