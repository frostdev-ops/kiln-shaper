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
    private int saves;

    public CopyRuleTests()
    {
        f.Permissions.Grant(Builder, ShaperNodes.Use);
        f.Locator.Positions[Builder.Value] = default;
        f.World.Cells[new CellPos(2, 2, 2)] = Voxel.Of(140, 255);
    }

    private void Base(int x, bool mayBuild, string name = "Bo's base") => f.Guard.Bases.Add(new(name, new CellBox(x, 0, 0, 10, 10, 10), mayBuild, ""));

    /// <summary>What copy, its preview and schem save answer at <paramref name="x"/>: one code for all three.</summary>
    private async Task<OperationOutcome> Copy(EntityId player, int x = 0)
    {
        f.Pipe.StateOf(player).Clipboard = null;
        string name = "hut" + ++saves;
        Assert.True((await f.RunAs(player, "pos1", $"{x},0,0")).Ok);
        Assert.True((await f.RunAs(player, "pos2", $"{x + 3},3,3")).Ok);
        var p = new ShaperRequest(900, "copy", null, new ShaperArgs(), RequestFlags.Preview);
        var preview = await f.Pipe.Submit(new(player, "Builder"), p);
        var copied = await f.RunAs(player, "copy");
        var saved = await f.RunAs(player, "schem", "save", name);
        Assert.Equal((preview.Ok, preview.Code), (copied.Ok, copied.Code));
        Assert.Equal((preview.Ok, preview.Code), (saved.Ok, saved.Code));
        if (!preview.Ok) Assert.Equal((preview.Text, preview.Text), (copied.Text, saved.Text));
        Assert.Equal(preview.Ok, f.Pipe.StateOf(player).Clipboard is not null);
        Assert.Equal(preview.Ok, f.Services.Schematics.Names(player).Contains(name));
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
    public async Task The_row_beside_a_base_is_copied_but_not_a_cell_of_it()
    {
        // the base holds x 4..13; the row at x 3 only touches it
        f.Guard.Bases.Add(new("Bo's base", new CellBox(3, -1, -1, 12, 12, 12), false, "") { Inside = new CellBox(4, 0, 0, 10, 10, 10) });
        Assert.True((await Copy(Builder)).Ok);
        Assert.Equal(RefusalCode.Base, (await Copy(Builder, 1)).Code);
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

    [Fact]
    public async Task A_player_who_may_edit_in_bases_copies_their_own_and_one_they_may_build_in()
    {
        f.Permissions.Grant(Builder, ShaperNodes.Bases);
        Base(0, mayBuild: true, "Ada's base");
        Base(20, mayBuild: true, "Bo's base");
        Base(40, mayBuild: false, "Cy's base");
        Assert.True((await Copy(Builder)).Ok);
        Assert.True((await Copy(Builder, 20)).Ok);
        var refused = await Copy(Builder, 40);
        Assert.Equal((RefusalCode.Base, "You can't build in Cy's base."), (refused.Code, refused.Text));
        Assert.Equal(RefusalCode.Base, (await Copy(Builder, 38)).Code); // half in, half out
        Assert.True((await Copy(ClipboardFixture.Player, 40)).Ok); // an admin
    }

    [Fact]
    public async Task A_tier_held_to_its_own_bases_copies_all_of_its_own_base_and_nothing_past_its_edge()
    {
        f.Settings.Builder.OwnBasesOnly = true;
        f.Permissions.Grant(Builder, ShaperNodes.Bases);
        Base(0, mayBuild: true, "Ada's base");
        Assert.True((await Copy(Builder)).Ok);
        Assert.True((await Copy(Builder, 6)).Ok); // up to its last cell
        var refused = await Copy(Builder, 7);
        Assert.Equal((RefusalCode.OutsideOwnBases, "Keep the change inside a base you may build in."), (refused.Code, refused.Text));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_player_who_may_not_edit_in_bases_copies_outside_them_only(bool mayBuild)
    {
        Base(20, mayBuild);
        Assert.True((await Copy(Builder)).Ok);
        Assert.True((await Copy(Builder, 16)).Ok); // right up to its wall
        var refused = await Copy(Builder, 20);
        Assert.Equal((RefusalCode.Base, "That reaches into Bo's base. You can't use Kiln Shaper inside bases."), (refused.Code, refused.Text));
    }
}
