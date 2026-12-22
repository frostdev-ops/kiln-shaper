using Kiln;
using KilnShaper.WaterOps;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>KILN-5: what <see cref="KilnWater"/> tells Kiln, and what it makes of Kiln's answers. The calls themselves need a
/// server; these decisions don't.</summary>
public sealed class KilnWaterTests
{
    private static WaterEditSettings Settings(bool temporary = false, bool inBases = false, bool zones = false, Func<CellBox, bool>? may = null) =>
        new(new EntityId(7), "Water: 4 columns", temporary, inBases, zones, may) { ColumnsPerStep = 12 };

    [Theory]
    [InlineData(false, false, false, BuildFlags.None)]
    [InlineData(true, false, false, BuildFlags.Transient)]
    [InlineData(false, true, false, BuildFlags.InBases)]
    [InlineData(false, false, true, BuildFlags.RespectZones)]
    [InlineData(true, true, true, BuildFlags.Transient | BuildFlags.InBases | BuildFlags.RespectZones)]
    public void Every_water_call_carries_the_checks_this_edit_needs(bool temporary, bool inBases, bool zones, BuildFlags flags)
    {
        var o = KilnWater.OptionsOf(Settings(temporary, inBases, zones), null);
        Assert.Equal(flags, o.Flags);
        Assert.Equal((new EntityId(7), "Water: 4 columns", 12, true), (o.Actor, o.Label, o.ColumnsPerStep, o.Journal));
        // The transaction is opened with the same ones; zones belong to the calls.
        Assert.Equal(flags & ~BuildFlags.RespectZones, KilnWater.FlagsOf(Settings(temporary, inBases, zones)));
    }

    [Fact]
    public void A_base_is_asked_about_when_the_edit_has_to_ask()
    {
        Assert.Null(KilnWater.OptionsOf(Settings(inBases: true), null).BasePermission);
        Assert.NotNull(KilnWater.OptionsOf(Settings(inBases: true, may: _ => false), null).BasePermission);
    }

    [Fact]
    public void A_column_that_cant_be_read_is_unknown_never_dry()
    {
        var box = new CellBox(1, 0, 2, 1, 3, 1);
        Assert.Null(KilnWater.Wet(new WaterColumn(false, "chunk not loaded", box, [])));
        Assert.False(KilnWater.Wet(new WaterColumn(true, "", box, [0, 0, 0])));
        Assert.True(KilnWater.Wet(new WaterColumn(true, "", box, [0, 0, 1])));
        Assert.Null(KilnWater.Amount(new WaterColumn(false, "chunk not loaded", box, [])));
        Assert.Equal(1.5, KilnWater.Amount(new WaterColumn(true, "", box, [256, 128, 0])));
    }

    [Fact]
    public void Refused_columns_and_Kilns_reason_reach_the_player()
    {
        Assert.Equal(new WaterCall(false, "zone", 2.5, 1.5, 9, 3), KilnWater.Of(new WaterResult(false, "zone", 2.5, 1.5, 9, 3, 0)));
        Assert.True(KilnWater.Of(new WaterResult(true, "", 1, 0, 1, 0, 5)).Ok);
        Assert.Equal(new WaterCall(false, "gone", 0, 0, 0, 1), KilnWater.Failed(new InvalidOperationException("gone")));
    }
}
