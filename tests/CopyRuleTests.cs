using Kiln;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>Copying a build and saving it as a Blueprint keep out of bases as their own previews do (SEC-12).</summary>
public sealed class CopyRuleTests
{
    private static readonly EntityId Builder = new(40);
    private readonly ClipboardFixture f = new();

    public CopyRuleTests()
    {
        f.Permissions.Grant(Builder, ShaperNodes.Use);
        f.Locator.Positions[Builder.Value] = default;
        f.World.Cells[new CellPos(2, 2, 2)] = Voxel.Of(140, 255);
    }

    private void Base(int x, bool mayBuild) => f.Guard.Bases.Add(new("Bo's base", new CellBox(x, 0, 0, 10, 10, 10), mayBuild, ""));

    /// <summary>What copy, its preview and schem save answer: one code for all three.</summary>
    private async Task<OperationOutcome> Copy(EntityId player)
    {
        Assert.True((await f.RunAs(player, "pos1", "0,0,0")).Ok);
        Assert.True((await f.RunAs(player, "pos2", "3,3,3")).Ok);
        var p = new ShaperRequest(900, "copy", null, new ShaperArgs(), RequestFlags.Preview);
        var preview = await f.Pipe.Submit(new(player, "Builder"), p);
        var copied = await f.RunAs(player, "copy");
        var saved = await f.RunAs(player, "schem", "save", "hut");
        Assert.Equal((preview.Ok, preview.Code), (copied.Ok, copied.Code));
        Assert.Equal((preview.Ok, preview.Code), (saved.Ok, saved.Code));
        if (!preview.Ok) Assert.Equal((preview.Text, preview.Text), (copied.Text, saved.Text));
        Assert.Equal(preview.Ok, f.Pipe.StateOf(player).Clipboard is not null);
        Assert.Equal(preview.Ok, f.Services.Schematics.Names(player).Count > 0);
        return copied;
    }

    [Fact]
    public async Task A_base_the_player_may_not_change_is_not_copied()
    {
        Base(0, mayBuild: false);
        Assert.Equal(RefusalCode.Base, (await Copy(Builder)).Code);
        f.Permissions.Grant(Builder, ShaperNodes.Bases);
        Assert.Equal(RefusalCode.Base, (await Copy(Builder)).Code);
        Assert.True((await Copy(ClipboardFixture.Player)).Ok); // an admin
    }

    [Fact]
    public async Task Open_land_and_the_players_own_base_are_copied_as_before()
    {
        Base(20, mayBuild: false); // next door
        Assert.True((await Copy(Builder)).Ok);
        Base(0, mayBuild: true);
        f.Permissions.Grant(Builder, ShaperNodes.Bases);
        Assert.True((await Copy(Builder)).Ok);
    }

    [Fact]
    public async Task A_tier_held_to_its_own_bases_copies_only_there()
    {
        f.Settings.Builder.OwnBasesOnly = true;
        f.Permissions.Grant(Builder, ShaperNodes.Bases);
        Assert.Equal(RefusalCode.OutsideOwnBases, (await Copy(Builder)).Code);
        Base(0, mayBuild: true);
        Assert.True((await Copy(Builder)).Ok);
    }
}
