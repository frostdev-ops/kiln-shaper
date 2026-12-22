using Kiln;
using KilnShaper.Operations;
using Xunit;

namespace KilnShaper.Tests;

public sealed class RemovalOrderTests
{
    private static PlacedProp At(uint id, double y) => PropsFixture.Chair(new(id), new(id, y, 0));

    private static (uint[] Order, bool[] WithPrevious) Of(PlacedProp[] objects, params (uint From, uint To)[] attached)
    {
        var (order, together) = RemovalOrder.Of(objects,
            objects.Select(p => (EntityId?)new EntityId(attached.FirstOrDefault(a => a.From == p.Entity.Value).To)).ToArray());
        Assert.Equal(Enumerable.Range(0, objects.Length), order.Order());
        return (order.Select(i => objects[i].Entity.Value).ToArray(), together);
    }

    [Fact]
    public void What_is_attached_goes_before_what_carries_it_whatever_hangs_or_stands()
    {
        // a lamp (4) hanging under a beam (1), a candle (3) on a plate (2) on that beam
        var (order, together) = Of([At(1, 5), At(2, 6), At(3, 6), At(4, 4)], (4, 1), (3, 2), (2, 1));
        Assert.True(Array.IndexOf(order, 3u) < Array.IndexOf(order, 2u));
        Assert.Equal(1u, order[^1]);
        Assert.DoesNotContain(true, together);
    }

    [Fact]
    public void Objects_attached_to_each_other_share_a_tick()
    {
        var (order, together) = Of([At(1, 0), At(2, 0), At(3, 0), At(4, 0), At(5, 0)], (1, 2), (2, 3), (3, 1), (4, 1), (5, 5));
        Assert.True(Array.IndexOf(order, 4u) < Array.IndexOf(order, 1u));
        int first = new[] { 1u, 2u, 3u }.Min(e => Array.IndexOf(order, e));
        Assert.Equal(new[] { 1u, 2u, 3u }, order[first..(first + 3)].Order());
        Assert.Equal(new[] { first + 1, first + 2 }, Enumerable.Range(0, 5).Where(i => together[i]));
    }

    [Fact]
    public void A_long_chain_goes_from_its_end_one_by_one_and_only_a_ring_shares_a_tick()
    {
        const int count = 16_384;
        var objects = Enumerable.Range(1, count).Select(i => At((uint)i, 0)).ToArray();
        // each hangs on the one before it; the first two on each other
        var (order, together) = RemovalOrder.Of(objects, Enumerable.Range(0, count).Select(i => (EntityId?)objects[i == 0 ? 1 : i - 1].Entity).ToArray());
        Assert.Equal(Enumerable.Range(2, count - 2).Reverse(), order[..^2]);
        Assert.Equal(new[] { 0, 1 }, order[^2..].Order());
        Assert.Equal(count - 1, Assert.Single(Enumerable.Range(0, count), i => together[i]));
    }

    [Fact]
    public void Without_a_known_carrier_it_goes_from_the_top_down()
    {
        PlacedProp[] objects = [At(1, 0), At(2, 3), At(3, 1), At(4, 3)];
        Assert.Equal(new[] { 1, 3, 2, 0 }, RemovalOrder.Of(objects, new EntityId?[4]).Order);
        Assert.Equal(new uint[] { 2, 4, 3, 1 }, Of(objects, (3, 99)).Order); // attached to an object that stays
        Assert.Equal(new[] { 2, 0, 1, 3 }, RemovalOrder.Of(objects, [null, new(99), null, new(99)]).Order); // it may hang on any of them
        Assert.Empty(RemovalOrder.Of([], []).Order);
    }
}
