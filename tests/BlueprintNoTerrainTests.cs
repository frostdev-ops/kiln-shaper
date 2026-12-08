using System.Diagnostics;
using System.Numerics;
using System.Security.Cryptography;
using Kiln;
using Kiln.TestKit;
using KilnShaper.CommandLine;
using KilnShaper.Core.Schematics;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Panel;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Share;
using Xunit;

namespace KilnShaper.Tests;

public sealed class BlueprintNoTerrainTests
{
    private static ClipboardFixture FixtureWithProps(out PropsBackendFake props)
    {
        props = new PropsBackendFake();
        var f = new ClipboardFixture();
        foreach (var op in new ClipboardOperation[]
        {
            new CopyOperation(props), new CutOperation(props), new PasteOperation(props),
            new RotateClipboardOperation(props), new FlipClipboardOperation(props),
            new StackOperation(props), new MoveOperation(props), new SchemOperation(props),
        })
            f.Services.Registry.Register(op);
        return f;
    }

    [Fact]
    public async Task Save_with_terrain_no_omits_terrain_keeps_blocks_paint_and_props_with_cropped_bounds_and_offset()
    {
        var f = FixtureWithProps(out var props);
        f.Locator.Positions[ClipboardFixture.Player.Value] = new(5, 0, 5); // cell (10, 0, 10)
        await f.Select(10, 0, 10, 14, 4, 14);
        // Terrain voxels (mat < 128) and an empty terrain hint around the building
        f.World.Cells[new(10, 0, 10)] = Voxel.Of(1, 255);
        f.World.Cells[new(10, 1, 10)] = Voxel.Of(1, 0);
        f.World.Cells[new(14, 4, 14)] = Voxel.Of(5, 120);
        // Painted building block, unpainted occupied building block, and unoccupied stale block
        f.World.Cells[new(11, 2, 12)] = Voxel.Of(140, 200);
        f.World.Cells[new(12, 3, 13)] = Voxel.Of(200, 0);
        f.World.Cells[new(13, 2, 12)] = Voxel.Of(201, 0);
        f.World.Blocks[new(13, 2, 12)] = false;
        var q = Quaternion.CreateFromYawPitchRoll(.7f, -.4f, .2f);
        props.Live[new(31)] = PropsFixture.Chair(new(31), new(6.25, 1.75, 6.25)) with { Rotation = q, Scale = new(2f) };

        var saved = await f.Run("schem", "save", "house", "terrain=no");
        Assert.True(saved.Ok, saved.Text);
        Assert.True(f.Services.Schematics.TryGet(ClipboardFixture.Player, "house", out var bytes));

        using var input = new MemoryStream(bytes);
        var header = SchematicHeaders.Read(input);
        Assert.Equal(new SchematicSize(2, 2, 2), header.Size);
        Assert.Equal(8, header.Shaper?.CellCount);
        Assert.Equal(1, header.PropCount);
        Assert.Equal(2f, header.Shaper?.PropScales?[0]);
        Assert.NotNull(header.Shaper?.ThumbnailPng);

        input.Position = 0;
        var schem = Schematic.Read(input);
        Assert.Equal(new CellPos(-1, -2, -2), schem.Anchor);
        Assert.DoesNotContain(schem.Cells.ToArray(), c => !c.IsAir && !c.IsBuilding);
        Assert.Equal(Voxel.Of(140, 200), schem.Cells[0]); // (11,2,12) -> local (0,0,0)
        Assert.Equal(Voxel.Of(200, 0), schem.Cells[7]);   // (12,3,13) -> local (1,1,1)
        Assert.Equal(Voxel.Air, schem.Cells[1]);

        // Load and paste over existing terrain: existing terrain stays intact, blocks and scaled prop paste cleanly
        Assert.True((await f.Run("schem", "load", "house")).Ok);
        f.World.Cells[new(30, 1, 30)] = Voxel.Of(2, 255);
        var pasted = await f.Run("paste", "at=30,0,30");
        Assert.True(pasted.Ok, pasted.Text);
        Assert.Equal(Voxel.Of(140, 200), f.World.Cells[new(30, 0, 30)]);
        Assert.Equal(Voxel.Of(2, 255), f.World.Cells[new(30, 1, 30)]);
        Assert.Equal(Voxel.Of(200, 0), f.World.Cells[new(31, 1, 31)]);
        Assert.Single(props.Placements);
        Assert.Equal(new WorldPosition(15.75, .75, 15.25), props.Placements[0].Position);
        Assert.Equal(2f, props.Scales[0]);
        Assert.True(Math.Abs(Quaternion.Dot(q, props.Placements[0].Rotation)) > .99999f);

        // Bare paste at a moved player position preserves the original relative offset
        f.Locator.Positions[ClipboardFixture.Player.Value] = new(10, 0, 10); // cell (20, 0, 20)
        Assert.True((await f.Run("schem", "paste", "house")).Ok);
        Assert.Equal(Voxel.Of(140, 200), f.World.Cells[new(21, 2, 22)]);
        Assert.Equal(Voxel.Of(200, 0), f.World.Cells[new(22, 3, 23)]);
    }

    [Fact]
    public async Task Save_with_terrain_no_and_props_no_omits_both_and_crops_to_blocks_only()
    {
        var f = FixtureWithProps(out var props);
        await f.Select(0, 0, 0, 4, 4, 4);
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(1, 255);
        f.World.Cells[new(2, 1, 2)] = Voxel.Of(140, 255);
        props.Live[new(31)] = PropsFixture.Chair(new(31), new(2.25, 2.25, 2.25)); // cell (4,4,4) outside block

        var saved = await f.Run("bp", "save", "blocks_only", "terrain=no", "props=no");
        Assert.True(saved.Ok, saved.Text);
        Assert.True(f.Services.Schematics.TryGet(ClipboardFixture.Player, "blocks only", out var bytes));

        using var input = new MemoryStream(bytes);
        var header = SchematicHeaders.Read(input);
        Assert.Equal(new SchematicSize(1, 1, 1), header.Size);
        Assert.Equal(0, header.PropCount);
        input.Position = 0;
        var schem = Schematic.Read(input);
        Assert.Equal([Voxel.Of(140, 255)], schem.Cells.ToArray());
    }

    [Theory]
    [InlineData("with_default", null)]
    [InlineData("with_yes", "terrain=yes")]
    public async Task Save_with_terrain_yes_or_default_preserves_terrain_and_full_bounds(string name, string? extra)
    {
        var f = new ClipboardFixture();
        await f.Select(0, 0, 0, 2, 2, 2);
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(1, 255);
        f.World.Cells[new(2, 2, 2)] = Voxel.Of(140, 255);

        string[] words = extra is null ? ["save", name] : ["save", name, extra];
        var saved = await f.Run("schem", words);
        Assert.True(saved.Ok, saved.Text);
        Assert.True(f.Services.Schematics.TryGet(ClipboardFixture.Player, name.Replace('_', ' '), out var bytes));

        using var input = new MemoryStream(bytes);
        var schem = Schematic.Read(input);
        Assert.Equal((3, 3, 3), (schem.SizeX, schem.SizeY, schem.SizeZ));
        Assert.Equal(Voxel.Of(1, 255), schem.Cells[0]);
        Assert.Equal(Voxel.Of(140, 255), schem.Cells[^1]);
    }

    [Fact]
    public async Task Save_with_terrain_no_on_terrain_only_selection_refuses_cleanly_without_overwriting()
    {
        var f = FixtureWithProps(out var props);
        await f.Select(0, 0, 0, 1, 1, 1);
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(140, 255);
        Assert.True((await f.Run("schem", "save", "existing")).Ok);
        Assert.True(f.Services.Schematics.TryGet(ClipboardFixture.Player, "existing", out var original));

        f.World.Cells[new(0, 0, 0)] = Voxel.Of(1, 255); // replace block with terrain only
        var refused = await f.Run("schem", "save", "existing", "terrain=no");
        Assert.False(refused.Ok);
        Assert.Equal(RefusalCode.Nothing, refused.Code);
        Assert.Contains("terrain", refused.Text, StringComparison.OrdinalIgnoreCase);
        Assert.True(f.Services.Schematics.TryGet(ClipboardFixture.Player, "existing", out var kept));
        Assert.Equal(original, kept);

        // If a prop is present and props=yes, prop-only saves cleanly; with props=no it refuses
        props.Live[new(31)] = PropsFixture.Chair(new(31), new(.75, .75, .75));
        var propOnly = await f.Run("schem", "save", "prop_only", "terrain=no");
        Assert.True(propOnly.Ok, propOnly.Text);
        Assert.True(f.Services.Schematics.TryGet(ClipboardFixture.Player, "prop only", out var propBytes));
        using (var ms = new MemoryStream(propBytes))
        {
            var h = SchematicHeaders.Read(ms);
            Assert.Equal(new SchematicSize(1, 1, 1), h.Size);
            Assert.Equal(1, h.PropCount);
        }
        var neither = await f.Run("schem", "save", "neither", "terrain=no", "props=no");
        Assert.False(neither.Ok);
        Assert.Equal(RefusalCode.Nothing, neither.Code);
    }

    [Fact]
    public async Task Save_from_clipboard_respects_terrain_no_and_props_no_without_mutating_clipboard()
    {
        var f = FixtureWithProps(out var props);
        await f.Select(0, 0, 0, 2, 2, 2);
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(1, 255);
        f.World.Cells[new(2, 2, 2)] = Voxel.Of(140, 255);
        props.Live[new(31)] = PropsFixture.Chair(new(31), new(.25, .25, .25));
        Assert.True((await f.Run("copy")).Ok);
        Assert.True((await f.Run("sel", "clear")).Ok);

        var saved = await f.Run("schem", "save", "clip_blocks", "clipboard=1", "terrain=no", "props=no");
        Assert.True(saved.Ok, saved.Text);
        Assert.True(f.Services.Schematics.TryGet(ClipboardFixture.Player, "clip blocks", out var bytes));
        using (var ms = new MemoryStream(bytes))
        {
            var schem = Schematic.Read(ms);
            Assert.Equal((1, 1, 1), (schem.SizeX, schem.SizeY, schem.SizeZ));
            Assert.Equal([Voxel.Of(140, 255)], schem.Cells.ToArray());
            Assert.Empty(schem.Props);
        }

        // Player's clipboard itself still has all original cells and prop
        var clip = ((ClipboardStore)f.Pipe.StateOf(ClipboardFixture.Player).Clipboard!).Value!;
        Assert.Equal((3, 3, 3), (clip.Bounds.SizeX, clip.Bounds.SizeY, clip.Bounds.SizeZ));
        Assert.Single(clip.Props.ToArray());
    }

    [Fact]
    public async Task Bad_terrain_argument_refuses_cleanly_and_noterrain_name_stays_a_name()
    {
        var f = new ClipboardFixture();
        await f.Select(0, 0, 0, 1, 0, 0);
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(1, 255);
        f.World.Cells[new(1, 0, 0)] = Voxel.Of(140, 255);

        var bad = await f.Run("schem", "save", "bad_flag", "terrain=maybe");
        Assert.False(bad.Ok);
        Assert.Equal(RefusalCode.BadArguments, bad.Code);
        Assert.Equal("Use yes or no for terrain.", bad.Text);

        f.Pipe.SetLanguage(ClipboardFixture.Player, "ko-kr");
        var badKo = await f.Run("schem", "save", "bad_flag", "terrain=maybe");
        Assert.False(badKo.Ok);
        Assert.Equal("terrain에는 yes 또는 no를 사용하세요.", badKo.Text);
        f.Pipe.SetLanguage(ClipboardFixture.Player, "en");

        var named = await f.Run("schem", "save", "noterrain");
        Assert.True(named.Ok, named.Text);
        Assert.True(f.Services.Schematics.TryGet(ClipboardFixture.Player, "noterrain", out var withTerrainBytes));
        using (var ms = new MemoryStream(withTerrainBytes))
        {
            var s = Schematic.Read(ms);
            Assert.Equal((2, 1, 1), (s.SizeX, s.SizeY, s.SizeZ));
        }

        var positionalFlag = await f.Run("schem", "save", "with_flag", "noterrain");
        Assert.True(positionalFlag.Ok, positionalFlag.Text);
        Assert.True(f.Services.Schematics.TryGet(ClipboardFixture.Player, "with flag", out var flagBytes));
        using (var ms = new MemoryStream(flagBytes))
        {
            var schem = Schematic.Read(ms);
            Assert.Equal((1, 1, 1), (schem.SizeX, schem.SizeY, schem.SizeZ));
            Assert.Equal([Voxel.Of(140, 255)], schem.Cells.ToArray());
        }
    }

    [Fact]
    public async Task Terrain_only_refusal_uses_the_asking_players_language()
    {
        var f = new ClipboardFixture();
        await f.Select(0, 0, 0, 0, 0, 0);
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(1, 255);
        f.Pipe.SetLanguage(ClipboardFixture.Player, "ko-kr");

        var refused = await f.Run("schem", "save", "ko_empty", "terrain=no");
        Assert.False(refused.Ok);
        Assert.Equal(RefusalCode.Nothing, refused.Code);
        Assert.Equal(ShaperLocale.In("ko-kr", "ops.schem.nothing_without_terrain"), refused.Text);
    }

    [Theory]
    [InlineData("schem")]
    [InlineData("blueprint")]
    [InlineData("bp")]
    public void Command_tree_tab_completes_save_and_terrain_options_and_help_documents_terrain_no(string command)
    {
        using var kiln = new KilnHarness();
        var mod = kiln.Load<KilnShaperMod>();
        kiln.Step();
        Assert.True(mod.IsLoaded, mod.Error ?? kiln.DumpLogs());
        kiln.WritePermissions("""{ "players": { "7656119": { "name": "Ada", "nodes": ["shaper.use"] } } }""");
        var ada = kiln.Players.Join("Ada", 7656119);
        kiln.Step();

        IReadOnlyList<string> Complete(string line) =>
            kiln.Run(() => Commands.Complete(CommandSource.ForPlayer(ada.Entity, ada.Name), line, 50).Suggestions);

        Assert.Contains("save", Complete($"//{command} sa"));
        Assert.Contains("list", Complete($"//{command} l"));
        Assert.Contains("terrain=no", Complete($"//{command} save my_house "));
        Assert.Contains("terrain=no", Complete($"//{command} save my_house t"));
        Assert.Contains("terrain=yes", Complete($"//{command} save my_house terrain=y"));
        Assert.Contains("noterrain", Complete($"//{command} save my_house not"));
        Assert.Contains("props=no", Complete($"//{command} save my_house terrain=no p"));
        Assert.Contains("noprops", Complete($"//{command} save my_house terrain=no nopr"));

        var helpGroup = kiln.RunCommand(ada, "/sh help blueprints");
        Assert.True(helpGroup.Ok, helpGroup.Text);
        Assert.Contains("terrain=no", helpGroup.Text);
        Assert.DoesNotContain("schematic", helpGroup.Text, StringComparison.OrdinalIgnoreCase);

        var helpOp = kiln.RunCommand(ada, "/sh help schem");
        Assert.True(helpOp.Ok, helpOp.Text);
        Assert.Contains("terrain=no", helpOp.Text);
    }

    private sealed class DummyDesktop : IShareDesktop
    {
        public Task OpenUrlAsync(string url) => Task.CompletedTask;
        public void Copy(string text) { }
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    public async Task Panel_SaveBlueprint_wires_terrain_and_props_toggles_through_SharePanelActions(bool fromSelection, bool includeTerrain, bool includeProps)
    {
        string root = Path.Combine(AppContext.BaseDirectory, "save-noterrain-" + Guid.NewGuid().ToString("N"));
        try
        {
            byte[] file = ShareTests.FileBytes(8);
            var session = new PanelSessionTests.Session();
            using var http = new HttpClient(new ShareTests.FakeHttp(_ => throw new InvalidOperationException()));
            using var actions = new SharePanelActions(session, new(http), root, Path.Combine(root, "exports"), new DummyDesktop());
            using var lease = ShaperSchematicActions.Register(actions);
            using var panel = new ShaperPanel(session);

            Assert.True(panel.SaveBlueprint("My House", fromSelection, includeTerrain, includeProps));
            var watch = Stopwatch.StartNew();
            int seen = 0;
            while (!actions.Completion.IsCompleted && watch.Elapsed < TimeSpan.FromSeconds(5))
            {
                actions.Tick();
                while (seen < session.Sent.Count)
                {
                    var req = session.Sent[seen++];
                    if (req.Args.GetString("phase") == "drop") continue;
                    ShaperArgs reply;
                    if (req.Op == "schem")
                    {
                        Assert.Equal("save", req.Args.GetString("action"));
                        Assert.Equal(!fromSelection, req.Args.GetBool("clipboard"));
                        Assert.Equal(includeTerrain ? null : "no", req.Args.Get("terrain"));
                        Assert.Equal(includeProps ? null : "no", req.Args.Get("props"));
                        reply = new ShaperArgs().Set("saved.name", "my house");
                    }
                    else if (req.Args.GetString("phase") == "begin")
                        reply = new ShaperArgs().Set("length", file.Length).Set("sha256", Convert.ToHexString(SHA256.HashData(file)));
                    else
                    {
                        int offset = req.Args.GetInt("offset");
                        reply = ShareTransferPages.Encode(new(offset, file[offset..]));
                    }
                    session.Answer(req.Id, data: reply);
                }
                await Task.Delay(1, TestContext.Current.CancellationToken);
            }
            await actions.Completion;
            actions.Tick();
            Assert.Equal(file, File.ReadAllBytes(Path.Combine(root, "my_house.kschem")));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void Panel_SaveBlueprint_and_datapack_export_UI_wire_terrain_and_props_toggles()
    {
        string root = TuningTests.FindRoot();
        string savePanel = File.ReadAllText(Path.Combine(root, "src/Panel/ShaperPanel.SaveBlueprint.cs"));
        Assert.Contains("ShaperLocale.Get(\"panel.save.include_terrain\")", savePanel);
        Assert.Contains("ShaperLocale.Get(\"panel.save.include_props\")", savePanel);
        Assert.Contains("SaveBlueprint(blueprintSaveName, blueprintSaveSelection, blueprintSaveTerrain, blueprintSaveProps)", savePanel);

        string exportPanel = File.ReadAllText(Path.Combine(root, "src/Share/SharePanelActions.Drawing.cs"));
        Assert.Contains("ShaperLocale.Get(\"share.tools.include_terrain\")", exportPanel);
        Assert.Contains("ShaperLocale.Get(\"share.tools.include_props\")", exportPanel);
        Assert.Contains("ShareExports.FilterSchematic", exportPanel);
    }

    [Fact]
    public void ShareExports_FilterSchematic_and_Export_omit_terrain_and_props_and_refuse_terrain_only()
    {
        var cells = new Voxel[8]; // 2x2x2
        cells[0] = Voxel.Of(1, 255);    // terrain at (0,0,0)
        cells[7] = Voxel.Of(140, 200);  // painted block at (1,1,1)
        var prop = new SchematicProp(Guid.NewGuid(), "chair", new(0.75f, 0.75f, 0.75f), Quaternion.Identity, 55);
        byte[] raw = new Schematic(2, 2, 2, cells, [prop], new CellPos(-2, -3, -4), 0.5) { Name = "hut", Author = "Ada" }.ToBytes();
        using var withMetaIn = new MemoryStream(raw);
        using var withMetaOut = new MemoryStream();
        SchematicHeaders.Write(withMetaIn, withMetaOut, new ShaperMetadata
        {
            Author = "Ada",
            Tags = ["cozy"],
            PropScales = new Dictionary<int, float> { [0] = 1.5f },
        });
        byte[] original = withMetaOut.ToArray();

        // Both true: untouched
        Assert.Same(original, ShareExports.FilterSchematic(original, includeTerrain: true, includeProps: true));

        // Exclude terrain, keep props
        byte[] noTerrain = ShareExports.FilterSchematic(original, includeTerrain: false, includeProps: true);
        using (var ms = new MemoryStream(noTerrain))
        {
            var header = SchematicHeaders.Read(ms);
            Assert.Equal(new SchematicSize(1, 1, 1), header.Size);
            Assert.Equal(1, header.PropCount);
            Assert.Equal(1.5f, header.Shaper?.PropScales?[0]);
            Assert.Equal(["cozy"], header.Shaper?.Tags);
            ms.Position = 0;
            var schem = Schematic.Read(ms);
            Assert.Equal(new CellPos(-3, -4, -5), schem.Anchor);
            Assert.Equal([Voxel.Of(140, 200)], schem.Cells.ToArray());
            Assert.Equal("chair", schem.Props[0].Name);
            Assert.Equal(55u, schem.Props[0].ItemId);
            Assert.Equal(new Vector3(0.25f, 0.25f, 0.25f), schem.Props[0].Offset);
        }

        // Export to data pack with terrain=false, props=false
        string dir = Path.Combine(AppContext.BaseDirectory, "export-noterrain-" + Guid.NewGuid().ToString("N"));
        try
        {
            var exported = ShareExports.Export(dir, original, new StructureExportRule { Trigger = StructureTrigger.Command }, includeTerrain: false, includeProps: false);
            byte[] exportedBytes = File.ReadAllBytes(exported.SchematicPath);
            using var ms = new MemoryStream(exportedBytes);
            var h = SchematicHeaders.Read(ms);
            Assert.Equal(new SchematicSize(1, 1, 1), h.Size);
            Assert.Equal(0, h.PropCount);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }

        // Terrain-only schematic throws localized InvalidDataException when terrain excluded
        byte[] terrainOnly = new Schematic(1, 1, 1, [Voxel.Of(1, 255)], [], default, 0.5).ToBytes();
        var err = Assert.Throws<InvalidDataException>(() => ShareExports.FilterSchematic(terrainOnly, includeTerrain: false, includeProps: true));
        Assert.Equal("Nothing to save: no building blocks or objects remain without terrain.", OperationText.Error("en", err));
        Assert.Equal(ShaperLocale.In("ko-kr", "ops.schem.nothing_without_terrain"), OperationText.Error("ko-kr", err));
    }

    [Fact]
    public void Locales_have_exact_key_parity_and_new_entries_contain_no_em_dashes()
    {
        string root = TuningTests.FindRoot();
        string dir = Path.Combine(root, "locales");
        var en = JsonLocale.Parse(File.ReadAllText(Path.Combine(dir, "en.json")));
        var ko = JsonLocale.Parse(File.ReadAllText(Path.Combine(dir, "ko.json")));
        Assert.Empty(en.Keys.Except(ko.Keys, StringComparer.Ordinal));
        Assert.Empty(ko.Keys.Except(en.Keys, StringComparer.Ordinal));
        foreach (string key in new[]
        {
            "panel.save.include_terrain", "panel.save.include_props",
            "share.tools.include_terrain", "share.tools.include_props",
            "ops.schem.usage", "ops.schem.nothing_without_terrain",
            "chat.help.blueprints",
        })
        {
            Assert.True(en.ContainsKey(key), key);
            Assert.True(ko.ContainsKey(key), key);
            Assert.DoesNotContain('\u2014', en[key]);
            Assert.DoesNotContain('\u2014', ko[key]);
        }
        Assert.DoesNotContain('\u2014', File.ReadAllText(Path.Combine(root, "README.md")));
    }
}
