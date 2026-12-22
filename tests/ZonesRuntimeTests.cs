using System.Numerics;
using Kiln;
using Kiln.TestKit;
using KilnShaper.Client;
using KilnShaper.Operations;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using KilnShaper.Zones;
using Xunit;
using FakeWorld = KilnShaper.Tests.Fakes.FakeWorld;

namespace KilnShaper.Tests;

public sealed class ZonesRuntimeTests
{
    [Fact] public void Catalog_round_trip_preserves_real_Kiln_positions_and_entity_ids()
    {
        var world = new ZoneFake();
        var zone = new RuleZone { Shape = ZoneShape.Sphere, Center = new(12.5, -7.25, 99), Radius = 3.5,
            Min = new(9, -10.75, 95.5), Max = new(16, -3.75, 102.5), Altar = new(123456),
            Rules = ZoneRules.NoRespawn, RespawnFallback = new(-21, 42.5, 63), Name = "hub",
            Exempt = new() { Groups = ["builders"] } };
        var entry = new ZoneEntry("hub", "kiln-shaper", zone, 17, true, zone.Rules, "",
            new(8, -11, 95), new(17, -3, 103), 179.5);
        world.Entries.Add(entry);
        var restored = Assert.Single(ZonesCatalog.Read(ZonesCatalog.Build(world, 0)).Zones);
        Assert.Equal(entry.Min, restored.Min); Assert.Equal(entry.Max, restored.Max);
        Assert.Equal(zone.Center, restored.Zone.Center); Assert.Equal(zone.Min, restored.Zone.Min);
        Assert.Equal(zone.Max, restored.Zone.Max); Assert.Equal(zone.RespawnFallback, restored.Zone.RespawnFallback);
        Assert.Equal(zone.Altar, restored.Zone.Altar); Assert.Equal(zone.Radius, restored.Zone.Radius);
        Assert.Equal(entry.Key, restored.Key); Assert.Equal(entry.Owner, restored.Owner); Assert.Equal(entry.Order, restored.Order);
        Assert.Equal(entry.Volume, restored.Volume); Assert.Equal(zone.Exempt.Groups, restored.Zone.Exempt.Groups);
    }
    [Fact] public void Notice_codec_is_bounded_and_round_trips()
    {
        var n = new ZoneNotice("You can't build here."); var w = new NetWriter(); n.Encode(w); var r = new NetReader(w.ToArray());
        Assert.Equal(n, ZoneNotice.Decode(ref r));
    }
    [Fact] public void Refusal_throttle_is_per_player_and_is_cleared_when_the_player_leaves()
    {
        var throttle = new ZoneNoticeThrottle(); var p = new EntityId(3);
        Assert.True(throttle.Take(p, 1000)); Assert.False(throttle.Take(p, 1001));
        Assert.True(throttle.Take(new(4), 1001)); Assert.True(throttle.Take(p, 3000));
        throttle.Forget(p); Assert.True(throttle.Take(p, 3001)); throttle.Clear(); Assert.True(throttle.Take(p, 3002));
    }
    [Fact] public void Admin_draw_plan_uses_shapes_and_colours_and_is_capped()
    {
        var sphere = new RuleZone { Shape = ZoneShape.Sphere, Center = new(1, 2, 3), Radius = 4, Rules = ZoneRules.NoGlider };
        var entry = ZoneGeometry.Entry("ball", "kiln-shaper", sphere, 1, true, sphere.Rules, "");
        Assert.NotEqual(ZonesText.Colour(ZoneRules.NoGlider), ZonesText.Colour(ZoneRules.NoBuilding));
        Assert.Empty(ZonesDrawing.Plan([entry], false, true, default));
        Assert.Empty(ZonesDrawing.Plan([entry], true, false, default));
        Assert.Empty(ZonesDrawing.Plan([entry with { Active = false }], true, true, default));
        Assert.Equal(ZoneShape.Sphere, Assert.Single(ZonesDrawing.Plan([entry], true, true, default)).Zone.Shape);
        Assert.Equal(ZonesDrawing.Maximum, ZonesDrawing.Plan(Enumerable.Repeat(entry, 100), true, true, default).Count);
    }
    [Fact] public void The_server_aim_picker_does_not_choose_altars_behind_far_away_abandoned_or_off_ray()
    {
        PlayerBase B(uint id, double x, double z, bool abandoned = false) => new(new(id), new(x, 0, z), new(5), abandoned);
        var bases = new[] { B(1, 0, -3), B(2, 0, 65), B(3, 3, 1), B(4, 0, 2, true), B(5, 0, 8), B(6, 0, 4) };
        Assert.Equal(new EntityId(6), ZoneGeometry.AimedAltar(bases, default, Vector3.UnitZ)!.Altar);
        Assert.Null(ZoneGeometry.AimedAltar(bases, default, new(float.NaN, 0, 0)));
    }
    [Fact] public void Catalog_paging_drives_client_model_and_edit_drafts_preserve_chosen_groups_and_fallback()
    {
        var s = new PanelSessionTests.Session(); var model = new ZonesViewModel(); var world = new ZoneFake();
        for (int i = 0; i < 18; i++) world.Entries.Add(ZoneGeometry.Entry("area" + i, "kiln-shaper",
            new() { Min = new(0, 0, 0), Max = new(2, 2, 2), Rules = ZoneRules.NoBuilding,
                Exempt = new() { Groups = ["builders"] }, RespawnFallback = new(1, 2, 3) }, i, true, ZoneRules.NoBuilding, ""));
        model.Refresh(s, 1000); Assert.Equal("zone.list", Assert.Single(s.Sent).Op);
        model.Enqueue(new ShaperResult(1, "zone.list", true, 0, 0, "", ZonesCatalog.Build(world, 0))); model.ReadReplies(s, 1001);
        Assert.Equal(2, s.Sent.Count); Assert.Equal(1, s.Sent[1].Args.GetInt("page"));
        model.Enqueue(new ShaperResult(2, "zone.list", true, 0, 0, "", ZonesCatalog.Build(world, 1))); model.ReadReplies(s, 1002);
        Assert.Equal(18, model.Zones.Count); model.Pick(model.Zones[0]);
        var draft = model.Draft(); Assert.Equal("edit", draft.Parameters!["action"]); Assert.Equal("existing", draft.Parameters["source"]);
        Assert.Equal("builders", draft.Parameters["groups"]); Assert.Equal("1,2,3", draft.Parameters["fallback"]);
        Assert.Equal("remove", model.Draft(remove: true).Parameters!["action"]);
        Assert.Equal("unknown", ZonesCatalog.Build(world, 0).Get("zones.room"));
        model.Clear(); Assert.Empty(model.Zones); Assert.Empty(model.Groups); Assert.Null(model.Fallback); Assert.False(model.Editing);
    }
    [Fact] public void Client_ignores_late_catalog_replies_after_a_world_change_or_revocation()
    {
        var s = new PanelSessionTests.Session(); var model = new ZonesViewModel(); var world = new ZoneFake();
        model.Refresh(s, 1000); model.Clear(); model.Enqueue(new ShaperResult(1, "zone.list", true, 0, 0, "", ZonesCatalog.Build(world, 0)));
        model.ReadReplies(s, 1001); Assert.Empty(model.Groups);
        s.Grant = ShaperGrant.None; model.Refresh(s, 1002); Assert.Empty(model.Zones); Assert.Single(s.Sent);
    }
    [Fact] public void Zone_runtime_features_and_operations_load_in_the_real_mod_loader()
    {
        using var kiln = new KilnHarness(); var mod = kiln.Load<KilnShaperMod>(); kiln.Step();
        Assert.True(mod.IsLoaded, mod.Error ?? kiln.DumpLogs());
        Assert.DoesNotContain("ZonesServerRuntime failed", kiln.DumpLogs());
        var registry = new OperationRegistry(); registry.Discover(new ShaperServices(new FakeWorld(), new FakeGuard(), new FakeLocator(), () => new(), registry));
        Assert.IsType<ZoneOperation>(registry.All.Single(o => o.Id == "zone"));
        Assert.Contains(typeof(ZonesServerRuntime), OperationRegistry.DiscoverTypes<IShaperServerFeature>(typeof(ZoneOperation).Assembly));
        Assert.Contains(typeof(ZonesClientRuntime), OperationRegistry.DiscoverTypes<IShaperClientFeature>(typeof(ZoneOperation).Assembly));
    }
    [Fact] public async Task Edit_preview_is_read_only_and_stale_changes_cannot_be_applied()
    {
        var z = new ZoneFake(); var grid = new FakeWorld(); var state = new PlayerShaperState(new(3));
        var old = ZoneGeometry.Entry("hub", "kiln-shaper", new() { Min = new(0, 0, 0), Max = new(2, 2, 2) }, 1, true, ZoneRules.None, ""); z.Entries.Add(old);
        var args = new ShaperArgs().Set("key", "hub").Set("action", "edit").Set("noBuilding", true);
        OperationContext C(bool preview) => new(new(new(3), "Player"), new(1, "zone", null, args, preview ? RequestFlags.Preview : 0), state, grid,
            ShaperGrant.None, null, null, null, CancellationToken.None);
        var op = new ZoneOperation(z); var r = await op.RunAsync(C(true)); Assert.True(r.Ok, r.Text);
        Assert.Empty(z.Sets); Assert.Empty(z.Removes); Assert.Empty(z.AltarSets); grid.AssertUntouched(); Assert.Empty(grid.HistoryList);
        args.Set("preview.token", r.Data!.GetString("preview.token")); args.Set("noBuilding", false);
        r = await op.RunAsync(C(false)); Assert.False(r.Ok); Assert.Empty(z.Sets);
    }
    [Fact] public async Task A_zone_bound_to_a_destroyed_altar_can_still_be_previewed_and_removed()
    {
        var z = new ZoneFake(); var grid = new FakeWorld(); var state = new PlayerShaperState(new(3));
        z.Entries.Add(ZoneGeometry.Entry("gone", "kiln-shaper", new() { Altar = new(44), Min = new(0, 0, 0), Max = new(4, 4, 4) }, 1, false, ZoneRules.None, "Altar is gone"));
        var args = new ShaperArgs().Set("action", "remove").Set("key", "gone");
        OperationContext C(bool preview) => new(new(new(3), "Player"), new(1, "zone", null, args, preview ? RequestFlags.Preview : 0), state, grid,
            ShaperGrant.None, null, null, null, CancellationToken.None);
        var op = new ZoneOperation(z); var r = await op.RunAsync(C(true)); Assert.True(r.Ok, r.Text); Assert.Empty(z.Removes);
        args.Set("preview.token", r.Data!.GetString("preview.token")); r = await op.RunAsync(C(false)); Assert.True(r.Ok, r.Text); Assert.Equal("gone", Assert.Single(z.Removes));
    }
    // OBJ-I: the panel shows only its own previews' answers.
    [Theory]
    [InlineData(true, "Moved to the zone.")]
    [InlineData(false, "You couldn't be moved there.")]
    public void Where_a_jump_went_or_why_not_shows_on_the_tab(bool ok, string text)
    {
        var s = new PanelSessionTests.Session(); var model = new ZonesViewModel();
        if (ok) model.Enqueue(new ShaperResult(9, "zone.jump", true, 0, 0, text, new ShaperArgs()));
        else model.Enqueue(new ShaperRefusal(9, "zone.jump", RefusalCode.WorldRefused, text));
        model.ReadReplies(s, 1000); Assert.Equal(text, model.Note);
    }
    // OBJ-F: the list is asked for while someone looks at the zones, not by everyone in Shaper mode.
    [Fact] public void The_zone_list_is_asked_for_only_while_someone_looks_at_it()
    {
        var model = new ZonesViewModel();
        Assert.False(model.Watched(admin: false, mode: true, 10_000));
        Assert.True(model.Watched(admin: true, mode: true, 10_000));
        Assert.False(model.Watched(admin: true, mode: false, 10_000));
        model.Seen(10_000);
        Assert.True(model.Watched(admin: false, mode: true, 10_100));
        Assert.False(model.Watched(admin: false, mode: true, 10_600));
    }
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789x")]
    public async Task A_jump_without_a_real_zone_name_is_refused_in_plain_words(string? key)
    {
        var args = new ShaperArgs();
        if (key is not null) args.Set("key", key);
        var state = new PlayerShaperState(new(3));
        var result = await new ZoneJumpOperation(new ZoneFake()).RunAsync(new(new(new(3), "Player"), new(1, "zone.jump", null, args, RequestFlags.None), state, new FakeWorld(),
            ShaperGrant.None, null, null, null, CancellationToken.None));
        Assert.False(result.Ok);
        Assert.Equal("That zone isn't here. Refresh the list.", result.Text);
    }
    // OBJ-F: without ground the game puts the player exactly on the spot asked for, in rock or under the world too.
    [Theory]
    [InlineData("G", "zones.jump.done", true, "50 ground")]
    [InlineData("-G", "zones.jump.done", true, "50 ground, 0 ground")]
    [InlineData("--G", "zones.jump.done", true, "50 ground, 0 ground, 100 ground")]
    [InlineData("---B", "zones.jump.no_ground", false, "50 ground, 0 ground, 100 ground, 7 exact")]
    [InlineData("-XB", "zones.jump.no_ground", false, "50 ground, 0 ground, 7 exact")]
    [InlineData("---X", "zones.jump.no_ground_left", true, "50 ground, 0 ground, 100 ground, 7 exact")]
    [InlineData("X", "zones.jump.failed", false, "50 ground")]
    public async Task A_jump_lands_on_ground_or_brings_the_player_back(string answers, string key, bool ok, string asked)
    {
        var calls = new List<string>();
        var r = await KilnZonesWorld.Land(KilnZonesWorld.JumpSpots(new(1, 50, 2), 0, 100), new(5, 7, 9), (at, ground) =>
        {
            char answer = answers[calls.Count];
            calls.Add(at.Y + (ground ? " ground" : " exact"));
            return Task.FromResult((answer != 'X', answer == '-' ? TeleportFlags.RawTarget | TeleportFlags.OffTarget : TeleportFlags.OffTarget));
        });
        Assert.Equal((ok, ShaperLocale.In("en", key)), (r.Ok, r.TextIn("en")));
        Assert.Equal(asked, string.Join(", ", calls));
    }
    [Fact] public async Task A_low_zone_is_tried_once_and_a_player_without_a_known_place_stays()
    {
        Assert.Equal([new WorldPosition(1, 5, 2)], KilnZonesWorld.JumpSpots(new(1, 5, 2), 0, 10));
        var r = await KilnZonesWorld.Land([new(1, 5, 2)], null, (_, _) => throw new InvalidOperationException("moved"));
        Assert.Equal((false, "You couldn't be moved there."), (r.Ok, r.TextIn("en")));
    }
    [Fact] public void A_jumps_answer_stays_readable_while_the_list_loads_again()
    {
        var s = new PanelSessionTests.Session(); var model = new ZonesViewModel();
        model.Enqueue(new ShaperRefusal(9, "zone.jump", RefusalCode.WorldRefused, "Back where you were."));
        model.ReadReplies(s, 10_000);
        model.Refresh(s, 10_100);
        Assert.Equal("Back where you were.", model.Note);
        model.Refresh(s, 21_000);
        Assert.Equal(ShaperLocale.Get("zones.panel.loading"), model.Note);
    }
    // DATA-14
    [Fact] public async Task Setting_a_zone_that_exists_says_that_it_is_replaced()
    {
        var z = new ZoneFake(); var grid = new FakeWorld(); var state = new PlayerShaperState(new(3));
        var area = new CuboidSelection(new(0, 0, 0, 8, 8, 8));
        OperationContext C(string? word, RequestFlags flags = 0)
        {
            var args = new ShaperArgs().Set("#0", "set").Set("#1", "spawn").Set("noBuilding", "on");
            if (word is not null) args.Set("#2", word);
            return new(new(new(3), "Player") { FromCommand = true }, new(1, "zone", null, args, flags), state, grid, ShaperGrant.None, area, null, null, CancellationToken.None);
        }
        var op = new ZoneOperation(z);
        Assert.StartsWith("This creates spawn (No building", (await op.RunAsync(C(null))).Text);
        z.Entries.Add(ZoneGeometry.Entry("spawn", "kiln-shaper", new() { Name = "Spawn town", Min = new(0, 0, 0), Max = new(2, 2, 2),
            Rules = ZoneRules.NoGlider }, 1, true, ZoneRules.NoGlider, ""));
        var asked = await op.RunAsync(C(null));
        Assert.StartsWith("Spawn town already exists. This replaces its area and rules (No gliding) with spawn (No building", asked.Text);
        Assert.Contains("It can't be undone.", asked.Text);
        Assert.Empty(z.Sets);
        Assert.Equal("Zone preview. Spawn town already exists: this replaces its area and rules.", (await op.RunAsync(C(null, RequestFlags.Preview))).Text);
        Assert.True((await op.RunAsync(C("confirm"))).Ok);
        Assert.Equal("spawn", Assert.Single(z.Sets).Key);
    }
    [Fact] public void Clearing_a_pending_fallback_choice_rejects_its_late_reply()
    {
        var s = new PanelSessionTests.Session(); var model = new ZonesViewModel();
        model.ChoosePosition(s); model.Fallback = null;
        model.Enqueue(new ShaperResult(1, "zone.position", true, 0, 0, "", new ShaperArgs().Set("zones.fallback", "1,2,3")));
        model.ReadReplies(s, 1000); Assert.Null(model.Fallback);
    }
    [Fact] public async Task Altar_previews_name_the_exact_target_instead_of_just_saying_altar()
    {
        var z = new ZoneFake(); z.Aimed = new(44); z.Bases.Add(new(new(44), new(10, 20, 30), new(4), false));
        var grid = new FakeWorld(); var state = new PlayerShaperState(new(3));
        OperationContext C(string op, ShaperArgs args) => new(new(new(3), "Player"), new(1, op, null, args, RequestFlags.Preview), state, grid,
            ShaperGrant.None, null, null, null, CancellationToken.None);
        var r = await new ArchitectAltarOperation(z).RunAsync(C("altar", new ShaperArgs().Set("hidden", true)));
        Assert.DoesNotContain("44", r.Data!.GetString("name")); Assert.Contains("Flame Altar at 10, 20, 30", r.Data.GetString("name"));
        r = await new ZoneOperation(z).RunAsync(C("zone", new ShaperArgs().Set("key", "hub").Set("source", "altar")));
        Assert.DoesNotContain("44", r.Data!.GetString("name")); Assert.Contains("Flame Altar at 10, 20, 30", r.Data.GetString("name"));
    }
    [Fact] public async Task Zero_altar_room_shows_the_engine_reason_in_catalog_and_preview()
    {
        var z = new ZoneFake { Room = 0, RoomReason = "All of the altar room is in use." }; z.Aimed = new(44); z.Bases.Add(new(new(44), default, new(4), false));
        Assert.Equal(z.RoomReason, ZonesCatalog.Build(z, 0).Get("zones.roomReason"));
        var grid = new FakeWorld(); var c = new OperationContext(new(new(3), "Player"), new(1, "altar", null, new(), RequestFlags.Preview),
            new(new(3)), grid, ShaperGrant.None, null, null, null, CancellationToken.None);
        var r = await new ArchitectAltarOperation(z).RunAsync(c); Assert.True(r.Ok, r.Text); Assert.Contains(z.RoomReason, r.Text); Assert.Empty(z.AltarSets);
    }
    [Fact] public async Task A_huge_existing_zone_can_be_removed_without_exceeding_the_selection_cell_limit()
    {
        var z = new ZoneFake(); var grid = new FakeWorld(); var registry = new OperationRegistry(); registry.Register(new ZoneOperation(z));
        z.Entries.Add(ZoneGeometry.Entry("huge", "kiln-shaper", new() { Min = new(-500, -500, -500), Max = new(500, 500, 500) }, 1, true, ZoneRules.None, ""));
        var settings = new ShaperServerSettings(); settings.Admin.MaxSelectionCells = 10;
        var perms = new FakePermissions(); var player = new EntityId(3); perms.Grant(player, ShaperNodes.Admin);
        var services = new ShaperServices(grid, new FakeGuard(), new FakeLocator(), () => settings, registry);
        var pipe = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), new FakeReplies());
        var args = new ShaperArgs().Set("action", "remove").Set("key", "huge");
        var r = await pipe.Submit(new(player, "Player"), new(1, "zone", null, args, RequestFlags.Preview)); Assert.True(r.Ok, r.Text); Assert.Empty(z.Removes);
        args.Set("preview.token", r.Data!.GetString("preview.token"));
        r = await pipe.Submit(new(player, "Player"), new(2, "zone", null, args, RequestFlags.None)); Assert.True(r.Ok, r.Text); Assert.Single(z.Removes);
    }
    [Fact] public async Task Command_zone_changes_require_the_word_confirm_and_accept_lowercased_rule_keys()
    {
        var z = new ZoneFake(); var grid = new FakeWorld(); var state = new PlayerShaperState(new(3));
        var parsed = KilnShaper.CommandLine.ShaperCommandLine.Parse(["zone", "set", "hub", "noBuilding=on"], null, false, out var error)!; Assert.Empty(error);
        var args = parsed.Args;
        OperationContext C() => new(new(new(3), "Player", FromCommand: true), new(1, "zone", null, args, RequestFlags.None), state, grid,
            ShaperGrant.None, new KilnShaper.Selections.CuboidSelection(new(0, 0, 0, 4, 4, 4)), null, null, CancellationToken.None);
        var op = new ZoneOperation(z); var r = await op.RunAsync(C()); Assert.True(r.Ok, r.Text); Assert.Empty(z.Sets);
        Assert.Contains("can't be undone", r.Text); Assert.Contains("/sh zone set hub nobuilding=on confirm", r.Text);
        args.Set("#2", "confirm"); r = await op.RunAsync(C()); Assert.True(r.Ok, r.Text); Assert.Equal(ZoneRules.NoBuilding, Assert.Single(z.Sets).Zone.Rules);
        z.Entries.Add(ZoneGeometry.Entry("hub", "kiln-shaper", z.Sets[0].Zone, 1, true, ZoneRules.NoBuilding, "")); z.Sets.Clear();
        args.Set("#0", "remove"); args.Set("#2", "not-confirm"); r = await op.RunAsync(C()); Assert.Empty(z.Removes); Assert.Contains("/sh zone remove hub", r.Text);
        args.Set("#2", "confirm"); r = await op.RunAsync(C()); Assert.True(r.Ok, r.Text); Assert.Single(z.Removes);
    }
    [Fact] public async Task Command_altar_changes_require_confirmation_and_re_resolve_the_live_aim()
    {
        var z = new ZoneFake(); var grid = new FakeWorld(); var state = new PlayerShaperState(new(3));
        z.Bases.Add(new(new(44), new(1, 2, 3), new(4), false)); z.Bases.Add(new(new(45), new(10, 20, 30), new(4), false)); z.Aimed = new(44);
        var args = new ShaperArgs().Set("hidden", true).Set("noteleport", true);
        OperationContext C() => new(new(new(3), "Player", FromCommand: true), new(1, "altar", null, args, RequestFlags.None), state, grid,
            ShaperGrant.None, null, null, null, CancellationToken.None);
        var op = new ArchitectAltarOperation(z); var r = await op.RunAsync(C()); Assert.True(r.Ok, r.Text); Assert.Empty(z.AltarSets);
        Assert.Contains("Flame Altar at 1, 2, 3", r.Text); Assert.Contains("/sh altar", r.Text); Assert.Contains("confirm", r.Text);
        z.Aimed = new(45); args.Set("#0", "confirm"); r = await op.RunAsync(C()); Assert.True(r.Ok, r.Text);
        var set = Assert.Single(z.AltarSets); Assert.Equal(new EntityId(45), set.Altar); Assert.True(set.Class.Hidden); Assert.True(set.Class.NoTeleport);
    }
    [Fact] public void Non_admin_catalog_pages_are_paced_to_fit_the_read_budget()
    {
        var session = new PanelSessionTests.Session(); session.Grant = session.Grant with { Admin = false };
        var model = new ZonesViewModel(); var world = new ZoneFake();
        for (int i = 0; i < 20; i++) world.Entries.Add(ZoneGeometry.Entry("zone" + i, "kiln-shaper", new() { Min = default, Max = new(1, 1, 1) }, i, true, ZoneRules.None, ""));
        model.Refresh(session, 1000); model.Enqueue(new ShaperResult(1, "zone.list", true, 0, 0, "", ZonesCatalog.Build(world, 0))); model.ReadReplies(session, 1001);
        Assert.Single(session.Sent); model.Refresh(session, 1500); Assert.Single(session.Sent);
        model.Refresh(session, 2200); Assert.Equal(2, session.Sent.Count); Assert.Equal(1, session.Sent[1].Args.GetInt("page"));
        model.Enqueue(new ShaperResult(2, "zone.list", true, 0, 0, "", ZonesCatalog.Build(world, 1))); model.ReadReplies(session, 2201); Assert.Equal(20, model.Zones.Count);
    }
    [Fact] public void Catalog_and_fallback_reads_use_the_separate_read_budget()
    {
        Assert.True(new ZonesListOperation(new ZoneFake()).Traits.HasFlag(OperationTraits.Read));
        Assert.True(new ZonesPositionOperation().Traits.HasFlag(OperationTraits.Read));
    }
    [Fact] public async Task Own_base_and_size_limits_are_enforced_for_zone_metadata_even_in_preview()
    {
        var z = new ZoneFake(); var grid = new FakeWorld(); var guard = new FakeGuard(); var registry = new OperationRegistry(); registry.Register(new ZoneOperation(z));
        var perms = new FakePermissions(); var p = new EntityId(3); perms.Grant(p, ShaperNodes.Use, ShaperNodes.Zones, ShaperNodes.Bases);
        var settings = new ShaperServerSettings(); settings.Builder.Tabs = ["zones"]; settings.Builder.MaxSelectionCells = 10;
        var services = new ShaperServices(grid, guard, new FakeLocator(), () => settings, registry);
        var pipeline = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), new FakeReplies());
        var request = new ShaperRequest(1, "zone", new(KilnShaper.Selections.SelectionShape.Cuboid, new(0, 0, 0, 3, 3, 3), 1, []),
            new ShaperArgs().Set("key", "hub"), RequestFlags.Preview);
        var r = await pipeline.Submit(new(p, "Player"), request); Assert.Equal(RefusalCode.TooLarge, r.Code);
        settings.Builder.MaxSelectionCells = 1000;
        guard.Bases.Add(new("Someone else's base", new(0, 0, 0, 8, 8, 8), false, "You can't build in that base."));
        r = await pipeline.Submit(new(p, "Player"), request); Assert.Equal(RefusalCode.Base, r.Code); Assert.Empty(z.Sets);
    }
}
