using Kiln;
using KilnShaper.Panel;
using Xunit;
namespace KilnShaper.Tests;
public sealed class PanelPictureCacheTests
{
    private sealed class Picture : IDisposable { public bool Disposed; public void Dispose() => Disposed = true; }
    [Fact] public void Picture_budget_evicts_only_the_oldest_unused_image_not_the_entire_grid()
    {
        using var cache = new PanelPictureCache<Picture>(2);
        var a = cache.Get("a", () => new Picture())!; var b = cache.Get("b", () => new Picture())!;
        Assert.Same(a, cache.Get("a", () => throw new Exception("cached")));
        cache.Get("c", () => new Picture()); Assert.False(a.Disposed); Assert.True(b.Disposed);
        cache.Dispose(); Assert.True(a.Disposed);
    }
    [Fact] public void A_picture_that_does_not_load_is_tried_once_a_second_not_in_every_frame()
    {
        long now = 0; int tries = 0; Picture? loads = null;
        using var cache = new PanelPictureCache<Picture>(2, () => now);
        Picture? Frame() => cache.Get("damaged", () => { tries++; return loads; });
        for (; now < 1_000; now += 16) Assert.Null(Frame());
        Assert.Equal(1, tries);
        Assert.Null(Frame()); Assert.Equal(2, tries);
        Assert.NotNull(cache.Get("whole", () => new Picture())); // others load meanwhile
        loads = new Picture(); now += 1_000;
        Assert.Same(loads, Frame()); Assert.Same(loads, Frame()); Assert.Equal(3, tries);
    }
    [Fact] public void Long_localized_asset_names_round_trip_the_catalogue()
    {
        var row = new MaterialChoice(1, new string('漢', 160), "Ground", new(1), Color.White);
        Assert.NotNull(MaterialCatalogue.TryDecode(MaterialCatalogue.Encode(row)));
    }
}
