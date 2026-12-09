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

        // Keep terrain, exclude props
        byte[] noProps = ShareExports.FilterSchematic(original, includeTerrain: true, includeProps: false);
        using (var ms = new MemoryStream(noProps))
        {
            var header = SchematicHeaders.Read(ms);
            Assert.Equal(new SchematicSize(2, 2, 2), header.Size);
            Assert.Equal(0, header.PropCount);
            Assert.Null(header.Shaper?.PropScales);
            Assert.NotNull(header.Shaper?.ThumbnailPng);
            ms.Position = 0;
            var schem = Schematic.Read(ms);
            Assert.Equal(new CellPos(-2, -3, -4), schem.Anchor);
            Assert.Equal(Voxel.Of(1, 255), schem.Cells[0]);
            Assert.Equal(Voxel.Of(140, 200), schem.Cells[7]);
            Assert.Empty(schem.Props);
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
        Assert.Equal("Nothing to save: no building blocks or objects remain without terrain.", SharePanelActions.Words(err));
    }

    [Fact]
    public async Task Save_load_and_paste_named_noprops_keep_props_while_explicit_flag_excludes_props()
    {
        var f = FixtureWithProps(out var props);
        await f.Select(0, 0, 0, 2, 1, 1);
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(1, 255);
        f.World.Cells[new(1, 0, 0)] = Voxel.Of(140, 255);
        props.Live[new(31)] = PropsFixture.Chair(new(31), new(1.25, 0.25, 0.25));

        var savedNamed = await f.Run("schem", "save", "noprops");
        Assert.True(savedNamed.Ok, savedNamed.Text);
        Assert.True(f.Services.Schematics.TryGet(ClipboardFixture.Player, "noprops", out var namedBytes));
        using (var ms = new MemoryStream(namedBytes)) Assert.Equal(1, SchematicHeaders.Read(ms).PropCount);

        var savedNoTerrainNamed = await f.Run("schem", "save", "noprops", "terrain=no");
        Assert.True(savedNoTerrainNamed.Ok, savedNoTerrainNamed.Text);
        Assert.True(f.Services.Schematics.TryGet(ClipboardFixture.Player, "noprops", out var noTerrainBytes));
        using (var ms = new MemoryStream(noTerrainBytes))
        {
            var h = SchematicHeaders.Read(ms);
            Assert.Equal(new SchematicSize(2, 1, 1), h.Size);
            Assert.Equal(1, h.PropCount);
        }

        Assert.True((await f.Run("schem", "load", "noprops")).Ok);
        Assert.True((await f.Run("paste", "at=20,0,20")).Ok);
        Assert.Single(props.Placements);

        props.Placements.Clear();
        Assert.True((await f.Run("schem", "paste", "noprops", "at=30,0,30")).Ok);
        Assert.Single(props.Placements);

        var savedFlagged = await f.Run("schem", "save", "noprops", "noprops");
        Assert.True(savedFlagged.Ok, savedFlagged.Text);
        Assert.True(f.Services.Schematics.TryGet(ClipboardFixture.Player, "noprops", out var strippedBytes));
        using (var ms = new MemoryStream(strippedBytes)) Assert.Equal(0, SchematicHeaders.Read(ms).PropCount);

        var savedExplicit = await f.Run("schem", "save", "action=save", "name=explicit_flags", "noterrain", "noprops");
        Assert.True(savedExplicit.Ok, savedExplicit.Text);
        Assert.True(f.Services.Schematics.TryGet(ClipboardFixture.Player, "explicit flags", out var explicitBytes));
        using (var ms = new MemoryStream(explicitBytes))
        {
            var h = SchematicHeaders.Read(ms);
            Assert.Equal(new SchematicSize(1, 1, 1), h.Size);
            Assert.Equal(0, h.PropCount);
        }

        Assert.True((await f.Run("copy", "noprops")).Ok);
        var copyClip = ((ClipboardStore)f.Pipe.StateOf(ClipboardFixture.Player).Clipboard!).Value!;
        Assert.Empty(copyClip.Props.ToArray());
    }

    [Theory]
    [InlineData("noterrain")]
    [InlineData("noprops")]
    public async Task Panel_SaveBlueprint_named_noterrain_or_noprops_keeps_terrain_and_props_when_toggles_enabled(string name)
    {
        var f = FixtureWithProps(out var props);
        await f.Select(0, 0, 0, 1, 0, 0);
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(1, 255);
        f.World.Cells[new(1, 0, 0)] = Voxel.Of(140, 255);
        props.Live[new(31)] = PropsFixture.Chair(new(31), new(0.75, 0.25, 0.25));

        var session = new PanelSessionTests.Session();
        session.Selection = session.Selection with { Selection = f.Pipe.StateOf(ClipboardFixture.Player).Selection!.ToWire() };
        string root = Path.Combine(Path.GetTempPath(), "save-panel-names-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var http = new HttpClient(new ShareTests.FakeHttp(_ => throw new InvalidOperationException()));
            using var actions = new SharePanelActions(session, new(http), root, Path.Combine(root, "exports"), new DummyDesktop());
            actions.SaveBlueprintWithOptions(name, fromSelection: true, includeTerrain: true, includeProps: true);

            var watch = Stopwatch.StartNew();
            while (session.Sent.Count == 0 && watch.Elapsed < TimeSpan.FromSeconds(5))
            {
                actions.Tick();
                await Task.Delay(1, TestContext.Current.CancellationToken);
            }
            var req = Assert.Single(session.Sent);
            var outcome = await f.Pipe.Submit(new(ClipboardFixture.Player, "builder", FromCommand: false),
                new(1, req.Op, req.Selection, req.Args, req.Flags, 77));
            Assert.True(outcome.Ok, outcome.Text);
            Assert.True(f.Services.Schematics.TryGet(ClipboardFixture.Player, name, out var bytes));
            using var ms = new MemoryStream(bytes);
            var h = SchematicHeaders.Read(ms);
            Assert.Equal(new SchematicSize(2, 1, 1), h.Size);
            Assert.Equal(1, h.PropCount);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public async Task Duplicate_casing_and_invalid_terrain_flags_resolve_predictably()
    {
        var f = FixtureWithProps(out var props);
        await f.Select(0, 0, 0, 1, 0, 0);
        f.World.Cells[new(0, 0, 0)] = Voxel.Of(1, 255);
        f.World.Cells[new(1, 0, 0)] = Voxel.Of(140, 255);
        props.Live[new(31)] = PropsFixture.Chair(new(31), new(0.75, 0.25, 0.25));

        var badOrder = await f.Run("schem", "save", "bad_order", "noterrain", "terrain=maybe");
        Assert.False(badOrder.Ok);
        Assert.Equal(RefusalCode.BadArguments, badOrder.Code);
        Assert.Equal("Use yes or no for terrain.", badOrder.Text);

        var noName = await f.Run("schem", "save", "terrain=no");
        Assert.False(noName.Ok);
        Assert.Equal(RefusalCode.BadArguments, noName.Code);
        Assert.Equal(ShaperLocale.In("en", "ops.schem.bad_name"), noName.Text);

        Assert.True((await f.Run("schem", "save", "dup_no", "terrain=yes", "terrain=no")).Ok);
        Assert.True(f.Services.Schematics.TryGet(ClipboardFixture.Player, "dup no", out var dupNoBytes));
        using (var ms = new MemoryStream(dupNoBytes)) Assert.Equal(new SchematicSize(1, 1, 1), SchematicHeaders.Read(ms).Size);

        Assert.True((await f.Run("schem", "save", "dup_yes", "terrain=no", "terrain=yes")).Ok);
        Assert.True(f.Services.Schematics.TryGet(ClipboardFixture.Player, "dup yes", out var dupYesBytes));
        using (var ms = new MemoryStream(dupYesBytes)) Assert.Equal(new SchematicSize(2, 1, 1), SchematicHeaders.Read(ms).Size);

        Assert.True((await f.Run("schem", "save", "case_flags", "TERRAIN=NO", "PROPS=NO")).Ok);
        Assert.True(f.Services.Schematics.TryGet(ClipboardFixture.Player, "case flags", out var caseBytes));
        using (var ms = new MemoryStream(caseBytes))
        {
            var h = SchematicHeaders.Read(ms);
            Assert.Equal(new SchematicSize(1, 1, 1), h.Size);
            Assert.Equal(0, h.PropCount);
        }
    }

    [Fact]
    public async Task ShareExports_FilterSchematic_preserves_shaper_author_handles_overflow_anchor_and_roundtrips_paste()
    {
        var cells = new Voxel[8];
        cells[0] = Voxel.Of(1, 255);
        cells[7] = Voxel.Of(140, 200);
        var prop = new SchematicProp(PropsCatalogueTests.ChairId, "chair", new(0.75f, 0.75f, 0.75f), Quaternion.Identity, 55);
        byte[] raw = new Schematic(2, 2, 2, cells, [prop], new CellPos(1, 1, 1), 0.5) { Name = "hut", Author = "" }.ToBytes();
        using var metaIn = new MemoryStream(raw);
        using var metaOut = new MemoryStream();
        SchematicHeaders.Write(metaIn, metaOut, new ShaperMetadata { Author = "Ada" });
        byte[] withShaperAuthor = metaOut.ToArray();

        byte[] filtered = ShareExports.FilterSchematic(withShaperAuthor, includeTerrain: false, includeProps: true);
        using (var ms = new MemoryStream(filtered))
        {
            var h = SchematicHeaders.Read(ms);
            Assert.Equal("Ada", h.Author);
            Assert.Equal("Ada", h.Shaper?.Author);
        }

        // Export to data pack, then load and paste the exported .kschem back into a world via SchemOperation
        string dir = Path.Combine(Path.GetTempPath(), "export-roundtrip-" + Guid.NewGuid().ToString("N"));
        try
        {
            var exported = ShareExports.Export(dir, withShaperAuthor, new StructureExportRule { Trigger = StructureTrigger.Command }, includeTerrain: false, includeProps: true);
            byte[] exportedBytes = File.ReadAllBytes(exported.SchematicPath);
            var f = FixtureWithProps(out var props);
            f.Services.Schematics.Accept(ClipboardFixture.Player, "exported", exportedBytes);
            Assert.True((await f.Run("schem", "load", "exported")).Ok);
            var pasted = await f.Run("paste", "at=10,10,10");
            Assert.True(pasted.Ok, pasted.Text);
            Assert.Equal(Voxel.Of(140, 200), f.World.Cells[new(10, 10, 10)]);
            Assert.Single(props.Placements);
            Assert.Equal(new WorldPosition(5.25, 5.25, 5.25), props.Placements[0].Position);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }

        byte[] minAnchor = new Schematic(1, 1, 1, [Voxel.Of(140, 255)], [], new CellPos(int.MinValue, 0, 0), 0.5).ToBytes();
        var anchorErr = Assert.Throws<InvalidDataException>(() => ShareExports.FilterSchematic(minAnchor, includeTerrain: false, includeProps: true));
        Assert.Equal("The blueprint anchor is invalid.", SharePanelActions.Words(anchorErr));
    }

    [Theory]
    [InlineData("//bp save test_bp terrain=no")]
    [InlineData("//blueprint save test_bp terrain=no")]
    [InlineData("//schem save test_bp terrain=no")]
    [InlineData("/sh bp save test_bp terrain=no")]
    [InlineData("/sh blueprint save test_bp terrain=no")]
    [InlineData("/sh schem save test_bp terrain=no")]
    public void Command_aliases_dispatch_save_with_terrain_no_through_KilnHarness(string line)
    {
        using var kiln = new KilnHarness();
        var mod = kiln.Load<KilnShaperMod>();
        kiln.Step();
        Assert.True(mod.IsLoaded, mod.Error ?? kiln.DumpLogs());
        kiln.WritePermissions("""{ "players": { "7656119": { "name": "Ada", "nodes": ["shaper.use"] } } }""");
        var ada = kiln.Players.Join("Ada", 7656119);
        kiln.Step();

        var result = kiln.RunCommand(ada, line);
        // Without a selection, the command reaches SchemOperation (NeedsSelection refusal), not UnknownOperation/BadArguments
        Assert.False(result.Ok);
        Assert.Contains("Select an area first", result.Text);
    }

    [Fact]
    public async Task Panel_SaveBlueprint_surfaces_server_nothing_without_terrain_refusal_without_touching_files()
    {
        string root = Path.Combine(Path.GetTempPath(), "save-refuse-noterrain-" + Guid.NewGuid().ToString("N"));
        try
        {
            var f = new ClipboardFixture();
            await f.Select(0, 0, 0, 1, 1, 1);
            f.World.Cells[new(0, 0, 0)] = Voxel.Of(1, 255); // terrain only

            var session = new PanelSessionTests.Session();
            session.Selection = session.Selection with { Selection = f.Pipe.StateOf(ClipboardFixture.Player).Selection!.ToWire() };
            using var http = new HttpClient(new ShareTests.FakeHttp(_ => throw new InvalidOperationException()));
            using var actions = new SharePanelActions(session, new(http), root, Path.Combine(root, "exports"), new DummyDesktop());
            using var lease = ShaperSchematicActions.Register(actions);
            using var panel = new ShaperPanel(session);

            Assert.True(panel.SaveBlueprint("TerrainOnly", fromSelection: true, includeTerrain: false, includeProps: true));
            var watch = Stopwatch.StartNew();
            int seen = 0;
            while (!actions.Completion.IsCompleted && watch.Elapsed < TimeSpan.FromSeconds(5))
            {
                actions.Tick();
                while (seen < session.Sent.Count)
                {
                    var req = session.Sent[seen++];
                    var outcome = await f.Pipe.Submit(new(ClipboardFixture.Player, "builder", FromCommand: false),
                        new(req.Id, req.Op, req.Selection, req.Args, req.Flags, 77));
                    Assert.False(outcome.Ok);
                    session.Refuse(req.Id, outcome.Code, outcome.Text);
                }
                await Task.Delay(1, TestContext.Current.CancellationToken);
            }
            await actions.Completion;
            actions.Tick();
            panel.Tick();

            Assert.Equal("Nothing to save: no building blocks or objects remain without terrain.", actions.Status);
            Assert.False(File.Exists(Path.Combine(root, "terrainonly.kschem")));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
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
