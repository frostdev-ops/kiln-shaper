using System.Numerics;
using Kiln;
using KilnShaper.Core.Clipboard;
using KilnShaper.Core.Schematics;
using KilnShaper.Core.Texts;
using KilnShaper.Operations;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Share;
using KilnShaper.Site;
using CoreCell = KilnShaper.Core.Cell;
using SCellPos = KilnShaper.Core.CellPos;
using SCellBox = KilnShaper.Core.CellBox;
using SPasteMode = KilnShaper.Core.Clipboard.PasteMode;

namespace KilnShaper.Ops;

/// <summary>schem list/save/load/paste on the same server clipboard path. Share-code loads go back to M10's client.</summary>
public sealed class SchemOperation(IPropWorld props) : ClipboardOperation(props)
{
    public SchemOperation(ShaperServices s) : this(KilnPropWorld.For(s)) { }
    public override string Id => "schem";
    public override string DisplayName => "Blueprint";
    public override ShaperTabs Tab => ShaperTabs.Schematics;
    public override string Usage => "blueprint list|save <name> [terrain=no] [props=no]|load <name or code>|paste <name>|pull <name> [library]";
    public override OperationTraits Traits => OperationTraits.Read;
    public override OperationTraits TraitsFor(ShaperRequest request) => ActionFor(request.Args) switch
    {
        "paste" => OperationTraits.Edits | OperationTraits.Destructive,
        "save" when request.Args.GetBool("clipboard") => OperationTraits.Read,
        "save" => OperationTraits.Read | OperationTraits.NeedsSelection,
        "load" when SchematicShareCodes.TryDecode(NameWord(request.Args), out _) => OperationTraits.Read | OperationTraits.Import,
        _ => OperationTraits.Read,
    };
    protected override string ActionFor(ShaperArgs args) => (args.Get("action") ?? args.Positional(0) ?? "list").ToLowerInvariant();
    private static string NameWord(ShaperArgs args) => args.Get("name") ?? args.Positional(1) ?? "";
    private static string Name(ShaperArgs args)
    {
        string name = NameWord(args).Replace('_', ' ').Trim().ToLowerInvariant();
        if (!MemorySchematicInbox.ValidName(name)) throw new TextArgumentException(TextRef.Of("ops.schem.bad_name"));
        return name;
    }
    public override OperationFootprint Footprint(OperationContext ctx, out OperationOutcome? refusal)
    {
        try
        {
            string action = ActionFor(ctx.Args);
            if (action == "save" && ctx.Args.GetBool("clipboard"))
            {
                _ = Name(ctx.Args);
                _ = ClipboardArgs.Terrain(ctx.Args);
                _ = AreaObjects.Wanted(ctx);
                _ = ClipboardStore.Get(ctx);
                refusal = null;
                return OperationFootprint.None;
            }
            if (action is "list" or "load" or "pull")
            {
                if (action is "load" or "pull") _ = Name(ctx.Args);
                refusal = null; return OperationFootprint.None;
            }
            if (action is not ("save" or "paste")) throw new TextArgumentException(TextRef.Of("ops.schem.bad_action"));
            _ = Name(ctx.Args);
            if (action == "save") _ = ClipboardArgs.Terrain(ctx.Args);
            return base.Footprint(ctx, out refusal);
        }
        catch (ArgumentException e) { refusal = Refusal(e, ctx.Language); return OperationFootprint.None; }
    }
    private sealed record LoadedOffset(SCellPos Value);
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<OperationContext, LoadedOffset> offsets = new();
    protected override CellClipboard Source(OperationContext ctx)
    {
        var entry = Load(ctx, Name(ctx.Args));
        offsets.Remove(ctx); offsets.Add(ctx, new(entry.Offset));
        return entry.Clipboard.Value;
    }
    /// <summary>perf-mod: the blueprint's size, props and offset for the footprint; its cells are made off the tick.</summary>
    protected override PendingSource? Pending(OperationContext ctx)
    {
        var entry = Load(ctx, Name(ctx.Args));
        offsets.Remove(ctx); offsets.Add(ctx, new(entry.Offset));
        return new PendingSource(entry.Size, entry.Props, entry.Offset, () => entry.Clipboard.Value, entry.HasSite);
    }
    protected override SCellPos? SourceOffset(OperationContext ctx) => offsets.TryGetValue(ctx, out var offset) ? offset.Value : null;
    private DecodeCache.Entry Load(OperationContext ctx, string name)
    {
        var bytes = Bytes(ctx, name);
        if (DecodeCache.TryGet(bytes, out var cached))
        {
            if (Math.Abs(cached.CellSize - ctx.World.CellSize) > 1e-9) throw new TextArgumentException(TextRef.Of("ops.schem.other_block_size"));
            return cached;
        }
        var entry = Decode(bytes, ctx.World.CellSize, ctx.Grant.MaxCells);
        DecodeCache.Put(bytes, entry);
        return entry;
    }
    /// <summary>perf-mod: a paste or load of a blueprint not decoded yet decodes it off the tick before its footprint (header,
    /// Kiln's <see cref="Schematic.Read"/>, props), so even the first preview of a big file has no slow tick; a server
    /// library file is read from disk off the tick too (review). A save reads the area's objects over ticks, as copy does.</summary>
    public override Task? WarmUp(OperationContext ctx)
    {
        string name;
        try
        {
            string action = ActionFor(ctx.Args);
            if (action == "save") return ctx.Args.GetBool("clipboard") ? null : base.WarmUp(ctx);
            if (action is not ("paste" or "load") || SchematicShareCodes.TryDecode(NameWord(ctx.Args), out _)) return null;
            name = Name(ctx.Args);
        }
        catch (ArgumentException) { return null; }
        if (ctx.Services is not { } services) return null;
        double cellSize = ctx.World.CellSize;
        // The request's later steps use this file, not another read of the inbox or the library.
        if (InboxBytes(ctx, name) is { } inbox)
        {
            Keep(ctx, inbox);
            return DecodeCache.TryGet(inbox, out _) ? null : Decoded(ctx, inbox, cellSize);
        }
        var library = services.Library;
        return FromLibrary(ctx);

        async Task FromLibrary(OperationContext c)
        {
            var bytes = await c.OffTick("shaper.library", _ => LibraryBytes(library, name));
            // Not there: the footprint says so in words, without reading the library again.
            Keep(c, bytes ?? Missing);
            if (bytes is not null && !DecodeCache.TryGet(bytes, out _)) await Decoded(c, bytes, cellSize);
        }

        static async Task Decoded(OperationContext ctx, byte[] bytes, double cellSize)
        {
            long most = ctx.Grant.MaxCells;
            var entry = await ctx.OffTickTwice("shaper.decode", cancel => Decode(bytes, cellSize, most, cancel));
            DecodeCache.Put(bytes, entry);
        }
    }
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<OperationContext, byte[]> files = new();
    /// <summary>A file the warm-up looked for and didn't find.</summary>
    private static readonly byte[] Missing = [];
    private void Keep(OperationContext ctx, byte[] bytes)
    {
        files.Remove(ctx);
        files.Add(ctx, bytes);
    }
    /// <summary>The blueprint's file: the player's inbox first, then the server library (once per request: the warm-up
    /// reads it off the tick). Tick thread.</summary>
    private byte[] Bytes(OperationContext ctx, string name)
    {
        if (files.TryGetValue(ctx, out var known) && !ReferenceEquals(known, Missing)) return known;
        var services = ctx.Services ?? throw new TextArgumentException(TextRef.Of("ops.schem.unavailable"));
        return (known is null ? InboxBytes(ctx, name) ?? LibraryBytes(services.Library, name) : null)
            ?? throw new TextArgumentException(TextRef.Of("ops.schem.not_found", name.Replace(' ', '_')));
    }
    /// <summary>The player's inbox (session memory). Tick thread.</summary>
    private static byte[]? InboxBytes(OperationContext ctx, string name)
    {
        if (ctx.Services is not { } services) return null;
        string inboxName = services.Schematics.Names(ctx.Caller.Player).FirstOrDefault(n => SchemNames.Word(n) == SchemNames.Word(name)) ?? name;
        return services.Schematics.TryGet(ctx.Caller.Player, inboxName, out var bytes) ? bytes : null;
    }
    /// <summary>The server library's file (disk). Any thread: the library locks its own folder.</summary>
    private static byte[]? LibraryBytes(IServerSchematicLibrary library, string name)
    {
        // Library files are plain lower-case names with _ for spaces: try that first, so a hit never lists the whole library.
        if (library.TryLoad(SchemNames.Word(name), out var bytes)) return bytes;
        string? libraryName = library.CompletionNames.FirstOrDefault(n => SchemNames.Word(n) == SchemNames.Word(name));
        return libraryName is not null && library.TryLoad(libraryName, out bytes) ? bytes : null;
    }
    /// <summary>The most cells a player may use at once (0: any number), as the request's other checks say it.</summary>
    private static void CheckLimit(long cells, long maxCells)
    {
        if (maxCells > 0 && cells > maxCells) throw new ClipboardLimitException(TextRef.Of("errors.too_many_cells", cells, maxCells));
    }
    /// <summary>Decodes a blueprint file for a world of <paramref name="worldCellSize"/>: pure, any thread. The cells are
    /// mapped when first needed. A file over <paramref name="maxCells"/> (0: any number), or over the memory there is, stops
    /// here before any cell is read.</summary>
    private static DecodeCache.Entry Decode(byte[] bytes, double worldCellSize, long maxCells, CancellationToken cancel = default)
    {
        using var stops = Core.Ops.ComputeCancel.Open(cancel);
        try
        {
            SchematicSiteMetadata? siteMeta = null;
            byte[] kschemBytes = bytes;
            if (SchematicSitePackage.IsPackage(bytes))
            {
                (siteMeta, kschemBytes) = SchematicSitePackage.Read(bytes);
            }
            using var stream = new MemoryStream(kschemBytes, writable: false);
            var header = SchematicHeaders.Read(stream);
            // A size one array can't hold stops here, before decoding any cells (Kiln 32.23 has no cell cap of its own).
            if (header.CellCount > Array.MaxLength) throw new TextArgumentException(TextRef.Of("ops.schem.too_big", Array.MaxLength));
            CheckLimit(header.CellCount, maxCells);
            if (BlueprintMemory.WhyNot(header.CellCount) is { } why) throw new ClipboardLimitException(why) { ForMemory = BlueprintMemory.CouldOpen(header.CellCount) };
            ClipboardArgs.CheckBox(new(0, 0, 0, header.Size.X, header.Size.Y, header.Size.Z));
            if (Math.Abs(header.CellSize - worldCellSize) > 1e-9) throw new TextArgumentException(TextRef.Of("ops.schem.other_block_size"));
            stream.Position = 0;
            var schematic = Schematic.Read(stream);
            var offset = FileOffset(schematic);
            // s6-adopt: Kiln's prop entries have no size; Shaper's header block keeps each scaled prop's, by its place in the list.
            var sizes = header.Shaper?.PropScales;
            var props = ReadProps(schematic, sizes);
            ClipboardArgs.CheckBox(new(0, 0, 0, schematic.SizeX, schematic.SizeY, schematic.SizeZ));
            // Validate site masks against decoded schematic cells eagerly so corrupt KLSITE packages fail immediately
            // and never enter DecodeCache as a broken lazy entry.
            if (siteMeta is not null) ValidateSiteCells(schematic, siteMeta, cancel);
            // The shape of a building that isn't its whole box (a package's settings bring their own).
            var included = siteMeta?.Included ?? (header.Shaper?.Included is { } shape ? SchematicShape.Decode(shape, schematic.Cells.Length) : null);
            // perf-mod: the cells are mapped when first needed (off the tick for a paste): one pass, one array, handed to
            // the clipboard without another copy. Everyone who pastes this file shares them, so one request's cancel doesn't end
            // the making: the others may be waiting for it.
            var clipboard = new MadeOnce<CellClipboard>(() =>
            {
                using var finishes = Core.Ops.ComputeCancel.Open(CancellationToken.None);
                return ToClipboard(schematic, props, siteMeta, included);
            });
            // A malicious file must not use far-away prop anchors to reach outside its checked paste footprint.
            foreach (var p in props)
                if (p.Position.X < 0 || p.Position.Y < 0 || p.Position.Z < 0 ||
                    p.Position.X > schematic.SizeX || p.Position.Y > schematic.SizeY || p.Position.Z > schematic.SizeZ)
                    throw new TextArgumentException(TextRef.Of("ops.schem.object_outside"));
            return new DecodeCache.Entry(clipboard, new(0, 0, 0, schematic.SizeX, schematic.SizeY, schematic.SizeZ), props, offset, header.CellSize, siteMeta is not null);
        }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException or System.Text.Json.JsonException or FormatException or OverflowException)
        { throw new InvalidDataException("That blueprint couldn't be read.", e); }
    }
    /// <summary>The words for a Blueprint whose cells or file can't fit in one .NET array (<see cref="Array.MaxLength"/>
    /// cells, about 2 GB of file). Since Kiln 0.2.0-dev.32.23 Kiln.Build's <see cref="Schematic"/> has no cell cap of its
    /// own (it was 4,194,304 cells), and Shaper has none either: this is the only size a Blueprint refuses.</summary>
    public static string TooBigForOneBlueprint => TooBigForOneBlueprintIn(ShaperLocale.English);

    /// <summary><see cref="TooBigForOneBlueprint"/> in <paramref name="language"/> (the player's).</summary>
    public static string TooBigForOneBlueprintIn(string? language) => ShaperLocale.In(language, "ops.schem.too_big", Array.MaxLength);

    /// <summary>How far, in cells, a blueprint's saved copy offset may put it beyond the player's own cell. A file is
    /// untrusted: an offset further out (a crafted or odd file) is ignored and the paste starts at the player, as for old
    /// files, so a bare paste never lands somewhere the player can't see.</summary>
    public const int MaxFileOffsetReach = 256;
    private static SCellPos FileOffset(Schematic schematic)
    {
        static bool Near(long offset, int size) => offset >= -(long)(size - 1) - MaxFileOffsetReach && offset <= MaxFileOffsetReach;
        long x = -(long)schematic.Anchor.X, y = -(long)schematic.Anchor.Y, z = -(long)schematic.Anchor.Z;
        return Near(x, schematic.SizeX) && Near(y, schematic.SizeY) && Near(z, schematic.SizeZ) ? new((int)x, (int)y, (int)z) : default;
    }
    internal static PropRecord[] ReadProps(Schematic schematic, IReadOnlyDictionary<int, float>? sizes) =>
        schematic.Props.Select((p, i) =>
        {
            var angles = ClipboardProps.Angles(p.Rotation);
            return new PropRecord(p.Template, p.Offset / (float)schematic.CellSize, angles.Yaw, angles.Pitch, angles.Roll, IsAsymmetric: true, ItemId: p.ItemId,
                Scale: sizes?.GetValueOrDefault(i, 1f) ?? 1f);
        }).ToArray();

    internal static CellClipboard ToClipboard(Schematic schematic, PropRecord[] props, SchematicSiteMetadata? siteMeta = null, bool[]? included = null)
    {
        var source = schematic.Cells;
        var cells = new CoreCell[source.Length];
        for (int i = 0; i < cells.Length; i++)
        {
            if (i % Core.LongWork.Cells == 0) Core.LongWork.Step();
            cells[i] = new CoreCell(source[i].Raw, source[i].IsBuilding);
        }
        var clip = (siteMeta?.Included ?? included) is { } inc
            ? new CellClipboard(schematic.SizeX, schematic.SizeY, schematic.SizeZ, cells, props, inc)
            : CellClipboard.Adopt(schematic.SizeX, schematic.SizeY, schematic.SizeZ, cells, props);
        // Never trust prop bounds embedded in an untrusted schematic file; restore only validated site masks/options.
        return siteMeta is null ? clip : clip.WithSite(siteMeta.ToClipboardSite(clip));
    }

    private static void ValidateSiteCells(Schematic schematic, SchematicSiteMetadata meta, CancellationToken cancel)
    {
        var cells = schematic.Cells;
        var inc = meta.Included;
        int sx = schematic.SizeX, sy = schematic.SizeY, sz = schematic.SizeZ;
        for (int z = 0, i = 0; z < sz; z++)
        for (int y = 0; y < sy; y++)
        for (int x = 0; x < sx; x++, i++)
        {
            if (i % Core.LongWork.Cells == 0) Core.LongWork.Step(cancel);
            var v = cells[i];
            bool isAir = !v.IsBuilding && v.IsAir;
            bool included = inc is null || inc[i];
            if (meta.Clearance[i] && (!included || !isAir))
                throw TextErrors.InvalidData(TextRef.Of("site.errors.clearance_needs_included_air", x, y, z),
                    "Cell ({0}, {1}, {2}) of your copy isn't empty, so it can't be cleared.");
            if (meta.Supports[i] && (!included || y != 0 || !(v.IsBuilding || (v.Material != 0 && v.IsSolid))))
                throw TextErrors.InvalidData(TextRef.Of("site.errors.support_needs_floor_solid", x, y, z),
                    "Cell ({0}, {1}, {2}) isn't part of your copy's floor, so it can't have a support.");
        }
    }

    internal static byte[] BuildSchematicBytes(CellClipboard clipboard, string name, string author, double cellSize, SCellPos offset,
        string? description = null, IReadOnlyList<string>? tags = null, DateTimeOffset? created = null,
        IReadOnlyList<string>? propNames = null, bool preserveItemIds = false) =>
        BuildSchematicBytes(clipboard, name, author, cellSize, offset, out _, description, tags, created, propNames, preserveItemIds);

    /// <param name="shapeLost">The building isn't its whole box and that shape was too intricate to go into the file.</param>
    private static byte[] BuildSchematicBytes(CellClipboard clipboard, string name, string author, double cellSize, SCellPos offset, out bool shapeLost,
        string? description = null, IReadOnlyList<string>? tags = null, DateTimeOffset? created = null,
        IReadOnlyList<string>? propNames = null, bool preserveItemIds = false, CancellationToken cancel = default)
    {
        var bounds = clipboard.Bounds;
        // Kiln's on-disk format has no occupancy bit. Drop stale material on air, but preserve unpainted blocks.
        var source = clipboard.Cells;
        var cells = new Voxel[source.Length];
        var thumbnailCells = new ushort[source.Length];
        for (int i = 0; i < source.Length; i++)
        {
            if (i % Core.LongWork.Cells == 0) Core.LongWork.Step(cancel);
            var c = source[i];
            cells[i] = c.IsAir ? Voxel.Air : new Voxel(c.Raw);
            thumbnailCells[i] = c.IsAir ? (ushort)0 : (ushort)(c.Raw | (c.Fill == 0 ? 0xff00 : 0));
        }
        var objects = clipboard.Props.ToArray().Select((p, i) => new SchematicProp(p.Template, propNames is not null && i < propNames.Count ? propNames[i] : "",
            p.Position * (float)cellSize, ClipboardProps.Rotation(p), preserveItemIds ? p.ItemId : 0)).ToArray();
        // s6-adopt: the size of each scaled prop, by its place in the list (Kiln's prop entries have none)
        var sizes = clipboard.Props.ToArray().Select((p, i) => (p, i)).Where(x => !PropScales.IsNormal(x.p.Scale))
            .ToDictionary(x => x.i, x => x.p.Scale);
        var schematic = new Schematic(bounds.SizeX, bounds.SizeY, bounds.SizeZ, cells, objects,
            new CellPos(checked(-offset.X), checked(-offset.Y), checked(-offset.Z)), cellSize)
        { Name = name, Author = author, Description = description ?? "" };
        var thumbnail = SchematicThumbnails.Render(new(bounds.SizeX, bounds.SizeY, bounds.SizeZ), thumbnailCells, new Dictionary<byte, ThumbnailColor>(),
            clipboard.Props.ToArray().Select(p => new ThumbnailProp(p.Position.X, p.Position.Y, p.Position.Z)).ToArray());
        using var input = new MemoryStream(schematic.ToBytes());
        using var output = new MemoryStream();
        SchematicHeaders.Write(input, output, new ShaperMetadata
        {
            Tags = tags ?? [], Author = author, Created = created ?? DateTimeOffset.UtcNow, CellCount = bounds.Count,
            PropCount = objects.Length, ThumbnailPng = thumbnail.Png, PropScales = sizes.Count > 0 ? sizes : null,
            Included = SchematicShape.Encode(clipboard.Included, out shapeLost),
        });
        return output.ToArray();
    }

    protected override async Task<OperationOutcome> Captured(OperationContext ctx, CellClipboard clipboard, string note)
    {
        string name = Name(ctx.Args);
        bool includeTerrain = ClipboardArgs.Terrain(ctx.Args);
        if (ctx.Args.GetBool("clipboard"))
        {
            bool wantProps = AreaObjects.Wanted(ctx);
            if (!wantProps) clipboard = clipboard.WithoutProps();
            else if (!ctx.Grant.Props && clipboard.Props.Length > 0)
            {
                clipboard = clipboard.WithoutProps();
                note += " " + ShaperLocale.In(ctx.Language, "ops.objects.no_props_place");
            }
        }
        if (clipboard.Bounds.Count > Array.MaxLength) return OperationOutcome.Refused(RefusalCode.TooLarge, TooBigForOneBlueprintIn(ctx.Language));
        var offset = (ctx.Args.GetBool("clipboard") ? ClipboardStore.OffsetOf(ctx) : ClipboardArgs.CopyOffset(ctx, ctx.Selection!.Bounds)) ?? default;
        var (args, author, cellSize) = (ctx.Args, ctx.Caller.Name, ctx.World.CellSize);
        // The picture, the packing and the header of a big build take a good part of a second: off the tick.
        BuiltFile? built;
        try { built = await ctx.OffTickTwice("shaper.schem.save", cancel => BuildFile(args, clipboard, name, author, cellSize, offset, includeTerrain, cancel)); }
        // A file over what one byte array holds ("Stream was too long"): the one size a Blueprint can't be.
        catch (IOException) { return OperationOutcome.Refused(RefusalCode.TooLarge, TooBigForOneBlueprintIn(ctx.Language)); }
        ctx.Cancel.ThrowIfCancellationRequested();
        if (built is not { } file) return OperationOutcome.Refused(RefusalCode.Nothing, ShaperLocale.In(ctx.Language, "ops.schem.nothing_without_terrain"));
        if (file.ShapeLost) note += " " + ShaperLocale.In(ctx.Language, "ops.schem.shape_not_kept");
        if (file.SiteLost) note += " " + ShaperLocale.In(ctx.Language, "ops.schem.site_not_kept");
        string? earlier = ctx.Services?.Schematics.Names(ctx.Caller.Player).FirstOrDefault(n => SchemNames.Word(n) == SchemNames.Word(name));
        if (ctx.Services?.Schematics.Accept(ctx.Caller.Player, earlier ?? name, file.Bytes) != true)
            return OperationOutcome.Refused(RefusalCode.TooLarge, ShaperLocale.In(ctx.Language, "ops.schem.too_large_to_keep"));
        return OperationOutcome.Done((earlier is not null ? ShaperLocale.In(ctx.Language, "ops.schem.saved_replaced", name.Replace(' ', '_'))
                : ShaperLocale.In(ctx.Language, "ops.schem.saved", name.Replace(' ', '_'), file.Cells, file.Props)) + note,
            data: new ShaperArgs().Set("saved.name", earlier ?? name));
    }

    /// <summary>A saved building's file, and what of it a file has no room for.</summary>
    private sealed record BuiltFile(byte[] Bytes, long Cells, int Props, bool ShapeLost, bool SiteLost);

    /// <summary>Makes the file (any thread); null when nothing is left without the terrain.</summary>
    private static BuiltFile? BuildFile(ShaperArgs args, CellClipboard clipboard, string name, string author, double cellSize, SCellPos offset, bool includeTerrain,
        CancellationToken cancel)
    {
        using var stops = Core.Ops.ComputeCancel.Open(cancel);
        if (!includeTerrain)
        {
            if (!clipboard.TryWithoutTerrain(out var filtered, out var delta)) return null;
            clipboard = filtered!;
            offset = new SCellPos(checked(offset.X + delta.X), checked(offset.Y + delta.Y), checked(offset.Z + delta.Z));
        }
        byte[] bytes = BuildSchematicBytes(clipboard, name, author, cellSize, offset, out bool shapeLost, cancel: cancel);
        bool siteLost = false;
        if (SiteArgs.IsSiteMode(args, clipboard))
        {
            var (site, _) = SitePasteRunner.ResolveEffectiveSite(args, clipboard, includeTerrain: true, cancel);
            // A package only holds the settings of so many cells: a bigger building is kept without them.
            try { (bytes, shapeLost) = (SchematicSitePackage.Write(bytes, site, clipboard.Included), false); }
            catch (InvalidDataException) { siteLost = true; }
        }
        return new(bytes, clipboard.Bounds.Count, clipboard.Props.Length, shapeLost, siteLost);
    }
    /// <summary><c>schem pull &lt;name&gt; [library]</c>: the player's client copies a blueprint to the PC (the share
    /// feature's <c>TryCommand</c>). Forwarded as op=schem #0=pull #1=&lt;name&gt; library=1 (server library) or library=0 (the
    /// player's server copies, under the stored name). The client's pull requests run their own permission checks.</summary>
    private static OperationOutcome Pull(OperationContext ctx)
    {
        string typed = NameWord(ctx.Args);
        bool library = ctx.Args.GetBool("library") || string.Equals(ctx.Args.Positional(2), "library", StringComparison.OrdinalIgnoreCase);
        string name = library ? typed
            : ctx.Services?.Schematics.Names(ctx.Caller.Player).FirstOrDefault(n => SchemNames.Word(n) == SchemNames.Word(typed)) ?? Name(ctx.Args);
        if (ctx.PreviewOnly) return OperationOutcome.Done(ShaperLocale.In(ctx.Language, "ops.schem.pull_preview", SchemNames.Word(name)));
        var data = new ShaperArgs().Set(ShaperArgs.PositionalKey(0), "pull").Set(ShaperArgs.PositionalKey(1), name)
            .Set("library", library ? "1" : "0").Set(ClientCommand.Key, "schem");
        return OperationOutcome.Done(ShaperLocale.In(ctx.Language, "ops.schem.pulling"), data: data);
    }
    public override async Task<OperationOutcome> RunAsync(OperationContext ctx)
    {
        string action = ActionFor(ctx.Args);
        try
        {
            if (action == "save" && ctx.Args.GetBool("clipboard"))
                return ctx.PreviewOnly ? OperationOutcome.Refused(RefusalCode.NoPreview, ShaperLocale.In(ctx.Language, "ops.schem.save_no_preview"))
                    : await Captured(ctx, ClipboardStore.Get(ctx), "");
            if (action == "list")
            {
                // The library opens every file's header when its listing is old: off the tick.
                var (own, library) = (ctx.Services!.Schematics.Names(ctx.Caller.Player), ctx.Services.Library);
                var names = await ctx.OffTick("shaper.library", _ => SchemNames.ForList(own, library));
                var (offset, limit) = ResultPages.Read(ctx.Args, 12, names.Count);
                var rows = names.Skip(offset).Take(limit).ToArray();
                var data = ResultPages.Mark(new ShaperArgs().Set("count", rows.Length).Set("total", names.Count), offset, rows.Length, names.Count);
                for (int i = 0; i < rows.Length; i++) data.Set($"name.{i}", rows[i]);
                return OperationOutcome.Done(rows.Length == 0 ? ShaperLocale.In(ctx.Language, "ops.schem.none") : ShaperLocale.In(ctx.Language, "ops.schem.list", string.Join(", ", rows)), data: data);
            }
            if (action == "load")
            {
                if (SchematicShareCodes.TryDecode(NameWord(ctx.Args), out _))
                    return ctx.PreviewOnly ? OperationOutcome.Done(ShaperLocale.In(ctx.Language, "ops.schem.fetch_preview")) : ClientCommand.Forward(ctx, ShaperLocale.In(ctx.Language, "ops.schem.fetching"));
                var entry = Load(ctx, Name(ctx.Args));
                CheckLimit(entry.Size.Count, ctx.Grant.MaxCells); // one decoded for someone else already
                var offset = entry.Offset;
                bool include = ClipboardArgs.Props(ctx, out string note);
                if (!ctx.PreviewOnly)
                {
                    // perf-mod: the cells are made off the tick.
                    var clipboard = await ctx.OffTickTwice("shaper.decode", _ => include ? entry.Clipboard.Value : entry.Clipboard.Value.WithoutProps());
                    ClipboardStore.Put(ctx, clipboard, offset);
                }
                if (!ctx.PreviewOnly) return OperationOutcome.Done(ShaperLocale.In(ctx.Language, "ops.schem.loaded", Name(ctx.Args).Replace(' ', '_')) + note);
                var at = ClipboardArgs.Target(ctx, offset);
                return OperationOutcome.Done(ShaperLocale.In(ctx.Language, "ops.schem.ready_to_load", Name(ctx.Args).Replace(' ', '_')) + note,
                    data: PreviewMarkers.Box(new CellBox(at.X, at.Y, at.Z, entry.Size.SizeX, entry.Size.SizeY, entry.Size.SizeZ), ctx.World,
                        OperationText.Name(this, ctx.Language)));
            }
            if (action == "pull") return Pull(ctx);
            return await base.RunAsync(ctx);
        }
        catch (Exception e) when (e is ArgumentException or InvalidDataException or OverflowException) { return Refusal(e, ctx.Language); }
    }
}

/// <summary>Command completion provider. Names use lower case with underscores for spaces; inbox entries win clashes.</summary>
public static class SchemNames
{
    public static IReadOnlyList<string> For(ShaperServices services, EntityId player)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in services.Schematics.Names(player)) names.Add(Word(name));
        foreach (var name in services.Library.CompletionNames.Take(4096)) names.Add(Word(name));
        return names.Order(StringComparer.Ordinal).ToArray();
    }
    internal static IReadOnlyList<string> ForList(IReadOnlyList<string> own, IServerSchematicLibrary library) =>
        own.Concat(LibraryNames(library)).Select(Word)
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToArray();

    internal static IEnumerable<string> LibraryNames(IServerSchematicLibrary library)
    {
        // List is the explicit header-reading path; completion never comes here. Bound unexpectedly large libraries.
        // Libraries may return shorter pages than asked (ShareServerLibrary: 12), so advance by what came back.
        for (int offset = 0; offset < 4096;)
        {
            var page = library.List(offset, 64);
            foreach (var row in page.Items) yield return row.Name;
            offset += page.Items.Count;
            if (page.Items.Count == 0 || offset >= page.Total) break;
        }
    }
    internal static string Word(string name) => Share.ShareServerLibrary.PlainName(name);
}

/// <summary>The last decoded blueprints (perf-mod), so a preview repeated three times a second, and the paste after it, don't
/// decode millions of cells again. Keyed by the file's bytes, compared in full (two entries: a memory compare of a few MB is
/// well under a millisecond, and no hash runs on the tick), so a file loaded from disk again still hits. Decoded clipboards
/// are immutable and shared.</summary>
internal static class DecodeCache
{
    internal sealed record Entry(MadeOnce<CellClipboard> Clipboard, SCellBox Size, PropRecord[] Props, SCellPos Offset, double CellSize, bool HasSite = false);

    private const int Keep = 2;
    private static readonly object Gate = new();
    private static readonly List<Kept> Entries = [];
    private sealed class Kept(byte[] bytes, Entry value) { public byte[] Bytes = bytes; public readonly Entry Value = value; public long Used = Environment.TickCount64; }

    public static bool TryGet(byte[] bytes, out Entry entry)
    {
        lock (Gate)
        {
            // The same array (the session inbox) needs no compare.
            var found = Entries.Find(e => ReferenceEquals(e.Bytes, bytes)) ?? Entries.Find(e => e.Bytes.AsSpan().SequenceEqual(bytes));
            if (found is not null)
            {
                found.Bytes = bytes;
                found.Used = Environment.TickCount64;
                entry = found.Value;
                return true;
            }
        }
        entry = null!;
        return false;
    }

    public static void Put(byte[] bytes, Entry entry)
    {
        lock (Gate)
        {
            Entries.RemoveAll(e => ReferenceEquals(e.Bytes, bytes) || e.Bytes.AsSpan().SequenceEqual(bytes));
            if (Entries.Count >= Keep) Entries.RemoveAt(0);
            Entries.Add(new(bytes, entry));
        }
    }

    /// <summary>Forgets what nobody asked for since <paramref name="since"/>.</summary>
    public static void ForgetIdle(long since)
    {
        lock (Gate) Entries.RemoveAll(e => e.Used < since);
    }

    /// <summary>Forgets every entry (tests).</summary>
    public static void Clear()
    {
        lock (Gate) Entries.Clear();
    }
}

/// <summary>Something big that several requests share, made when the first of them needs it; the others wait for it. A Lazy would
/// do, but it keeps a failure too: a server short of memory for a moment would then turn that Blueprint down again and
/// again. Here the next request that needs it tries once more.</summary>
internal sealed class MadeOnce<T>(Func<T> make) where T : class
{
    private readonly object gate = new();
    private Func<T>? make = make;
    private T? made;

    public bool IsValueCreated => Volatile.Read(ref made) is not null;

    public T Value
    {
        get
        {
            if (Volatile.Read(ref made) is { } done) return done;
            lock (gate)
            {
                if (made is { } meanwhile) return meanwhile;
                var value = make!();
                Volatile.Write(ref made, value);
                make = null; // and what it was made from
                return value;
            }
        }
    }
}
