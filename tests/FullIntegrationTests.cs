using Kiln;
using Kiln.TestKit;
using KilnShaper.Zones;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>Checks added while integrating the full build (branch full).</summary>
public sealed class FullIntegrationTests
{
    [Fact]
    public void Altar_room_asks_kiln_and_shows_unknown_where_the_host_has_no_game()
    {
        // KILN_ALTAR_ROOM is defined (32.16 SDK has AltarClasses.Room()); the host has no game, so Kiln says "not available".
        using var kiln = new KilnHarness();
        var mod = kiln.Load<KilnShaperMod>();
        kiln.Step();
        Assert.True(mod.IsLoaded, mod.Error ?? kiln.DumpLogs());
        var room = new KilnAltarRoomSource();
        Assert.Null(room.RemainingRoom);
        Assert.Null(room.RoomReason);
        Assert.Equal("unknown", ZonesCatalog.Build(new ZoneFake(), 0, room).GetString("zones.room"));
    }

    [Theory]
    [InlineData("schem")]
    [InlineData("blueprint")]
    [InlineData("bp")]
    public void Typed_schem_completes_server_library_names_without_any_hook_set_by_hand(string command)
    {
        // ShaperCommandTree.SchematicNames is SchemNames.For: the server library's names complete in //schem load|paste|pull.
        using var kiln = new KilnHarness();
        string shelf = Path.Combine(kiln.DataDirectory, "kiln-shaper", "schematics");
        Directory.CreateDirectory(shelf);
        File.WriteAllBytes(Path.Combine(shelf, "castle.kschem"), ShareTests.FileBytes());
        var mod = kiln.Load<KilnShaperMod>();
        kiln.Step();
        Assert.True(mod.IsLoaded, mod.Error ?? kiln.DumpLogs());
        kiln.WritePermissions("""{ "players": { "7656119": { "name": "Ada", "nodes": ["shaper.use"] } } }""");
        var ada = kiln.Players.Join("Ada", 7656119);
        kiln.Step(); kiln.Step();
        IReadOnlyList<string> Complete(string line) =>
            kiln.Run(() => Commands.Complete(CommandSource.ForPlayer(ada.Entity, ada.Name), line, 50).Suggestions);
        Assert.Contains("castle", Complete($"//{command} load c"));
        Assert.Contains("castle", Complete($"//{command} paste c"));
        Assert.Contains("castle", Complete($"//{command} pull c"));
        Assert.DoesNotContain("castle", Complete($"//{command} save c"));
        Assert.True(kiln.RunCommand(ada, $"//{command} list").Ok);
    }

    [Fact]
    public void Real_help_pages_for_every_group_fit_in_chat()
    {
        using var kiln = new KilnHarness();
        var mod = kiln.Load<KilnShaperMod>();
        kiln.Step();
        Assert.True(mod.IsLoaded, mod.Error ?? kiln.DumpLogs());
        kiln.WritePermissions("""{ "players": { "7656119": { "name": "Ada", "nodes": ["shaper.admin"] } } }""");
        var ada = kiln.Players.Join("Ada", 7656119);
        kiln.Step();
        var overview = kiln.RunCommand(ada, "/sh help");
        Assert.True(overview.Ok, overview.Text);
        Assert.InRange(System.Text.Encoding.UTF8.GetByteCount(overview.Text), 1, 600);
        foreach (string group in new[] { "select", "fill", "brushes", "clipboard", "schematics", "props", "zones", "history", "chests", "tuning", "settings" })
            for (int page = 1; page < 10; page++)
            {
                var r = kiln.RunCommand(ada, $"/sh help {group} {page}");
                Assert.True(r.Ok, group + " " + page + ": " + r.Text);
                Assert.InRange(System.Text.Encoding.UTF8.GetByteCount(r.Text), 1, 900);
                if (!r.Text.Contains($"/sh help {group} {page + 1}", StringComparison.Ordinal)) break;
            }
    }
}
