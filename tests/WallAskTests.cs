using Kiln;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Server;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>PERF-5: when the client asks the server about the objects around the player, and how much the server looks at.</summary>
public sealed class WallAskTests
{
    private static readonly WorldPosition Here = new(100, 20, 100);
    private readonly WallAsk ask = new();
    private readonly List<(long At, WallAskKind Kind)> sent = [];

    private void Play(long from, long to, bool want, Func<long, WorldPosition>? at = null, Func<long, (WorldPosition, uint)?>? aimed = null, long editedAt = -1)
    {
        for (long now = from; now < to; now += 50)
            if (ask.Due(now, want, at?.Invoke(now) ?? Here, aimed?.Invoke(now), now == editedAt) is var kind && kind != WallAskKind.None)
                sent.Add((now, kind));
    }

    [Fact]
    public void Nothing_is_asked_while_no_props_tool_is_out()
    {
        Play(10_000, 15_000, want: false, at: now => new(now / 100.0, 20, 0), aimed: now => (new(now, 2, 3), 5));
        Assert.Empty(sent);
    }

    [Fact]
    public void The_props_tool_asks_at_once_and_then_seldom_while_nothing_moves()
    {
        Play(10_000, 20_000, want: true, aimed: _ => (new(101, 20, 100), 5));
        Assert.Equal([(10_000, WallAskKind.Walls), (15_000, WallAskKind.Walls)], sent);
        Play(20_000, 21_000, want: false);
        Play(21_000, 21_100, want: true);
        Assert.Equal((21_000, WallAskKind.Walls), sent[^1]);
    }

    [Fact]
    public void Another_aimed_object_is_asked_about_within_a_second_without_looking_for_walls()
    {
        Play(10_000, 14_000, want: true, aimed: now => now < 10_300 ? (new(101, 20, 100), 5) : (new(101, 20, 100), 6));
        Assert.Equal([(10_000, WallAskKind.Walls), (11_000, WallAskKind.Look)], sent);
    }

    [Fact]
    public void A_crosshair_without_an_object_id_goes_by_the_point_it_hits()
    {
        Play(10_000, 14_000, want: true, aimed: now => (new(101 + (now < 12_000 ? .1 : 2), 20, 100), 0));
        Assert.Equal([(10_000, WallAskKind.Walls), (12_000, WallAskKind.Look)], sent);
    }

    [Fact]
    public void Walking_and_the_players_own_edits_look_for_walls_again()
    {
        Play(10_000, 13_000, want: true, at: now => now < 11_500 ? Here : new(110, 20, 100));
        Assert.Equal([(10_000, WallAskKind.Walls), (11_500, WallAskKind.Walls)], sent);
        sent.Clear();
        Play(13_000, 16_000, want: true, at: _ => new(110, 20, 100), editedAt: 13_100);
        Assert.Equal((13_100, WallAskKind.Walls), Assert.Single(sent));
    }

    [Fact]
    public void An_edit_right_after_a_request_is_not_forgotten()
    {
        Play(10_000, 13_000, want: true, editedAt: 10_050);
        Assert.Equal([(10_000, WallAskKind.Walls), (11_000, WallAskKind.Walls)], sent);
    }

    [Fact]
    public void A_glance_away_and_back_within_a_second_asks_about_the_same_object_again()
    {
        Play(10_000, 10_500, want: true, aimed: _ => (new(101, 20, 100), 5));
        ask.Forget(); // the crosshair was on something else: the client dropped the answer
        Play(10_500, 13_000, want: true, aimed: _ => (new(101, 20, 100), 5));
        Assert.Equal([(10_000, WallAskKind.Walls), (11_000, WallAskKind.Look)], sent);
    }

    [Fact]
    public void Taking_the_tool_out_and_putting_it_away_quickly_never_asks_more_than_once_a_second()
    {
        for (long now = 10_000; now < 12_000; now += 100) Play(now, now + 50, want: now % 200 == 0);
        Assert.Equal([(10_000, WallAskKind.Walls), (11_000, WallAskKind.Walls)], sent);
    }

    [Fact]
    public async Task The_server_looks_around_the_player_only_when_the_walls_are_asked_for()
    {
        var f = new PropsFixture();
        var chair = PropsFixture.Chair(new(10), new(5, 2, 3));
        f.Props.Live[chair.Entity] = chair;
        var op = new NearbyWallsOperation(f.Props, new Where());
        var both = await op.RunAsync(f.Context("props-walls", new ShaperArgs().Set(PropLook.X, 4.8).Set(PropLook.Y, 2.2).Set(PropLook.Z, 3)));
        Assert.True(both.Ok);
        Assert.False(both.Data!.Has(NearbyWallsOperation.LookOnly));
        Assert.Contains(f.Props.Queries, b => b.SizeX > 100);
        f.Props.Queries.Clear();
        var look = await op.RunAsync(f.Context("props-walls", new ShaperArgs().Set(PropLook.X, 4.8).Set(PropLook.Y, 2.2).Set(PropLook.Z, 3).Set(NearbyWallsOperation.LookOnly, true)));
        Assert.True(look.Data!.GetBool(NearbyWallsOperation.LookOnly));
        Assert.NotNull(PropLook.Decode(look.Data.Get(PropLook.Key)));
        Assert.All(f.Props.Queries, b => Assert.True(b.SizeX < 20, b.ToString()));
    }

    private sealed class Where : IPlayerLocator
    {
        public bool TryGetPosition(EntityId player, out WorldPosition position) { position = new(0, 2, 3); return true; }
        public bool TryGetAim(EntityId player, out WorldPosition eye, out System.Numerics.Vector3 direction)
        { eye = new(0, 2.2, 3); direction = System.Numerics.Vector3.UnitX; return true; }
    }
}
