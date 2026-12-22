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
    private PlacedProp chair = Chair;
    private Kiln.PropGeometry? rock; // reaches far
    private int unmeasured, searches;
    private string open = "";
    private bool ready = true;
    private long now = 1_000;

    public RememberedBodiesTests() => bodies = new(Search,
        (min, max) => new WorldAabb(min, max).Contains(chair.Position) ? [chair] : [], id => id == chair.Entity ? chair : id == rock?.Prop.Entity ? rock.Prop : null, () => now);

    private PropOverlap Search(WorldPosition min, WorldPosition max)
    {
        searches++;
        if (!ready) return new([], false, "not every candidate could be decided");
        var box = new WorldAabb(min, max);
        string[] why = [.. open.Length > 0 ? [open] : Array.Empty<string>(), .. unmeasured > 0 ? [Unmeasured] : Array.Empty<string>(), .. loaded(box) ? [] : new[] { Ground }];
        var at = chair.Position;
        var body = new WorldAabb(new(at.X - .5, at.Y, at.Z - .5), new(at.X + .5, at.Y + 1, at.Z + .5));
        Kiln.PropGeometry[] all = [new(chair, null, null, "") { Collider = body }, .. rock is null ? [] : new[] { rock }];
        return new([.. all.Where(g => g.Collider!.Intersects(box))], why.Length == 0, string.Join("; ", why))
        {
            Scanned = 100, Undecided = unmeasured,
        };
    }

    private PropOverlap At(double x, bool ground = true) => bodies.Meeting(new(x, 0, 0), new(x + 4, 6, 6), ground);

    private int SearchesOf(Action ask)
    {
        int before = searches;
        ask();
        return searches - before;
    }

    // Kiln's own check: every column of the ground that a box touches, its borders too.
    private static Func<WorldAabb, bool> Without(params int[] columns) => area =>
    {
        for (int c = (int)Math.Floor(area.Min.X / RememberedBodies.Column); c <= (int)Math.Floor(area.Max.X / RememberedBodies.Column); c++)
            if (columns.Contains(c)) return false;
        return true;
    };

    [Fact]
    public void Ground_that_is_still_loading_is_asked_about_again_soon()
    {
        // Lab, 12-22: complete about 6 s after the player arrived, with nothing else changed.
        loaded = _ => false;
        Assert.Equal(1, SearchesOf(() => Assert.Contains("not loaded", At(0).Reason)));
        now += RememberedBodies.Loading - 1;
        Assert.Equal(0, SearchesOf(() => { Assert.False(At(0).Complete); Assert.False(At(1).Complete); })); // aiming on doesn't ask each time
        loaded = _ => true;
        now++;
        Assert.InRange(RememberedBodies.Loading, 1_000, 3_000);
        Assert.Equal(1, SearchesOf(() => Assert.True(At(0).Complete)));
        Assert.Equal(0, SearchesOf(() => Assert.True(At(2).Complete)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(123.999)]
    [InlineData(124)]   // ends on the border of the next column, so it touches it
    [InlineData(126)]
    [InlineData(-4)]
    [InlineData(-4.001)]
    public void One_search_tells_whether_the_boxs_own_ground_is_loaded(double x)
    {
        // Lab, 12-22: a Save looked twice in one tick, 0.4 s: with room round it, and the area alone. Every search reads all objects.
        foreach (int column in new[] { -1, 0, 1 })
        {
            loaded = Without(column);
            bodies.Reset();
            bool own = loaded(new(new(x, 0, 0), new(x + 4, 6, 6)));
            Assert.Equal(1, SearchesOf(() => Assert.Equal(own, At(x).Complete)));
        }
    }

    [Fact]
    public void A_preview_beside_ground_that_is_not_loaded_is_not_held_up_by_it()
    {
        loaded = Without(-1);
        Assert.True(At(0).Complete);
        Assert.Contains(Ground, At(-1).Reason);
        Assert.Equal(0, SearchesOf(() => Assert.True(At(1).Complete)));
        bodies.Reset();
        Assert.False(At(-1).Complete);
        Assert.Equal(1, SearchesOf(() => Assert.True(At(1).Complete))); // the answer for both columns says nothing about this one
    }

    [Fact]
    public void An_object_put_down_beyond_a_columns_border_is_seen_when_it_reaches_over_it()
    {
        Assert.Empty(At(RememberedBodies.Column).Matches);
        chair = Chair with { Position = new(RememberedBodies.Column - .2, 2, 3) };
        Assert.Equal(1, SearchesOf(() => Assert.Single(At(RememberedBodies.Column).Matches)));
    }

    [Fact]
    public void The_top_of_the_world_does_not_spoil_the_answer_for_a_box_below_it()
    {
        loaded = area => area.Max.Y < 2560;
        Assert.True(bodies.Meeting(new(0, 2550, 0), new(4, 2556, 6)).Complete);
        Assert.False(bodies.Meeting(new(0, 2550, 0), new(4, 2560, 6)).Complete);
    }

    [Fact]
    public void What_an_area_holds_is_looked_up_again_when_objects_were_still_loading()
    {
        unmeasured = 1;
        Assert.False(At(0, ground: false).Complete);
        Assert.Equal(0, SearchesOf(() => At(0, ground: false)));
        unmeasured = 0;
        now += RememberedBodies.Loading;
        Assert.Equal(1, SearchesOf(() => Assert.True(At(0, ground: false).Complete)));
    }

    [Fact]
    public void What_an_area_holds_is_not_looked_up_again_for_ground_that_is_not_loaded()
    {
        loaded = _ => false;
        Assert.Single(At(0, ground: false).Matches);
        now += 50_000;
        Assert.Equal(0, SearchesOf(() => Assert.Single(At(1, ground: false).Matches)));
        chair = PropsFixture.Chair(new(11), new(2, 2, 3)); // loaded meanwhile
        Assert.Equal(1, SearchesOf(() => Assert.Equal(new(11), At(0, ground: false).Matches[0].Prop.Entity)));
    }

    [Fact]
    public void An_undo_brings_back_what_was_known_before_the_change()
    {
        Assert.Single(At(0).Matches);
        chair = Chair with { Position = new(3, 2, 3) };
        Assert.Equal(1, SearchesOf(() => Assert.Equal(3, At(0).Matches[0].Prop.Position.X)));
        chair = Chair;
        Assert.Equal(0, SearchesOf(() => Assert.Equal(1, At(0).Matches[0].Prop.Position.X)));
        now += 60_000; // nothing is kept for ever
        Assert.Equal(1, SearchesOf(() => At(0)));
    }

    [Fact]
    public void An_undo_does_not_bring_back_an_answer_without_an_object_that_came_since()
    {
        Assert.Single(At(0).Matches);
        chair = Chair with { Position = new(3, 2, 3) };
        rock = new(PropsFixture.Chair(new(11), new(-20, 2, 3)), null, null, "") { Collider = new(new(-30, 0, 0), new(2, 6, 6)) };
        Assert.Equal(2, At(0).Matches.Count);
        chair = Chair;
        Assert.Equal(2, At(0).Matches.Count);
    }

    [Fact]
    public void Answers_that_are_no_longer_right_make_room_first()
    {
        At(100);
        for (int x = 1; x <= 4; x++)
        {
            chair = Chair with { Position = new(x, 2, 3) };
            At(0);
        }
        Assert.Equal(0, SearchesOf(() => At(100))); // another player's preview
    }

    [Fact]
    public void An_object_that_can_not_be_measured_is_first_taken_for_one_that_is_still_loading()
    {
        // Lab, 12-22: for a second a player who had just arrived read that nothing could be fitted there.
        unmeasured = 1;
        Assert.Contains("not loaded", At(0).Reason);
        now += RememberedBodies.Loading;
        unmeasured = 0;
        Assert.True(At(0).Complete);

        unmeasured = 1;
        chair = PropsFixture.Chair(new(11), new(2, 2, 3));
        long began = now;
        for (; now - began < RememberedBodies.Appearing; now += RememberedBodies.Loading) Assert.Contains("not loaded", At(0).Reason);
        Assert.Equal(Unmeasured, At(0).Reason); // that one never can be
        now += 30_000; // it is the same for every box: remembered as long as any answer
        Assert.Equal(0, SearchesOf(() => Assert.Equal(Unmeasured, At(0).Reason)));
        Assert.Equal(1, SearchesOf(() => Assert.Equal(Unmeasured, At(100).Reason)));
        loaded = Without(-1);
        Assert.Contains(Ground, At(-1).Reason);

        loaded = _ => true;
        now += 600_000; // nobody asked: that can be another one, for a player who has just arrived
        Assert.Contains("not loaded", At(0).Reason);
    }

    [Theory]
    [InlineData("a prop's parts could not be followed")]
    [InlineData("not every candidate could be decided")]
    public void Whatever_Kiln_can_not_tell_yet_is_first_taken_for_something_that_is_still_loading(string why)
    {
        // Lab, 12-22: the second teleport to a place told to turn off "Fit it to the ground" 2.6 s after the player got there.
        open = why;
        long began = now;
        for (; now - began < RememberedBodies.Appearing; now += RememberedBodies.Loading) Assert.Contains("not loaded", At(0).Reason);
        Assert.Equal(why, At(0).Reason);
        now += RememberedBodies.Loading;
        open = "";
        Assert.True(At(0).Complete);
        now += 60_000;
        open = why;
        Assert.Contains("not loaded", At(0).Reason);
    }

    [Fact]
    public void Ground_outside_the_world_is_never_said_to_be_loading()
    {
        const string Outside = "cell residency could not be checked", Parts = "a prop's parts could not be followed";
        open = Outside;
        Assert.Equal(Outside, At(0).Reason);
        now += RememberedBodies.Appearing;
        Assert.Equal(Outside, At(0).Reason);
        open = Parts; // back in the world, where objects are just being loaded
        now += RememberedBodies.Loading;
        Assert.StartsWith(Parts + ";", At(0).Reason);
        Assert.Contains("not loaded", At(0).Reason);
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
