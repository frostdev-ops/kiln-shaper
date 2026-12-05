using System.Numerics;
using Kiln;
using KilnShaper.Core.Clipboard;
using KilnShaper.Core.Schematics;
using KilnShaper.Operations;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Server;
using CoreCell = KilnShaper.Core.Cell;
using SCellPos = KilnShaper.Core.CellPos;
using SCellBox = KilnShaper.Core.CellBox;
using SPasteMode = KilnShaper.Core.Clipboard.PasteMode;

namespace KilnShaper.Ops;

/// <summary>schem list/save/load/paste on the same server clipboard path. Share-code loads go back to M10's client.</summary>
public sealed class SchemOperation(IPropWorld props) : ClipboardOperation(props)
{
    public SchemOperation(ShaperServices s) : this(new KilnPropWorld(() => s.Settings.UnsafeProps)) { }
    public override string Id => "schem";
    public override string DisplayName => "Blueprint";
    public override ShaperTabs Tab => ShaperTabs.Schematics;
    public override string Usage => "blueprint list|save <name>|load <name or code>|paste <name>|pull <name> [library]";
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
        if (!MemorySchematicInbox.ValidName(name)) throw new ArgumentException("Give the blueprint a short name, with _ for spaces.");
        return name;
    }
    public override OperationFootprint Footprint(OperationContext ctx, out OperationOutcome? refusal)
    {
        try
        {
            string action = ActionFor(ctx.Args);
            if (action == "save" && ctx.Args.GetBool("clipboard"))
            { _ = Name(ctx.Args); _ = ClipboardStore.Get(ctx); refusal = null; return OperationFootprint.None; }
            if (action is "list" or "load" or "pull")
            {
                if (action is "load" or "pull") _ = Name(ctx.Args);
                refusal = null; return OperationFootprint.None;
            }
            if (action is not ("save" or "paste")) throw new ArgumentException("Choose blueprint list, save, load, paste or pull.");
            _ = Name(ctx.Args);
            return base.Footprint(ctx, out refusal);
        }
        catch (ArgumentException e) { refusal = Refusal(e); return OperationFootprint.None; }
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
        return new PendingSource(entry.Size, entry.Props, entry.Offset, () => entry.Clipboard.Value);
    }
    protected override SCellPos? SourceOffset(OperationContext ctx) => offsets.TryGetValue(ctx, out var offset) ? offset.Value : null;
    private DecodeCache.Entry Load(OperationContext ctx, string name)
    {
        var bytes = Bytes(ctx, name);
        if (DecodeCache.TryGet(bytes, out var cached))
        {
            if (Math.Abs(cached.CellSize - ctx.World.CellSize) > 1e-9) throw new ArgumentException("That blueprint uses a different block size.");
            return cached;
        }
        var entry = Decode(bytes, ctx.World.CellSize);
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
            var entry = await ctx.OffTick("shaper.decode", _ => Decode(bytes, cellSize));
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
        var services = ctx.Services ?? throw new ArgumentException("Blueprints aren't available on this server yet.");
        return (known is null ? InboxBytes(ctx, name) ?? LibraryBytes(services.Library, name) : null)
            ?? throw new ArgumentException($"Couldn't find a blueprint called {name.Replace(' ', '_')}. Try blueprint list.");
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
    /// <summary>Decodes a blueprint file for a world of <paramref name="worldCellSize"/>: pure, any thread. The cells are
    /// mapped when first needed.</summary>
    private static DecodeCache.Entry Decode(byte[] bytes, double worldCellSize)
    {
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            var header = SchematicHeaders.Read(stream);
            // A size Kiln's blueprint files can't hold, or one array can't, stops here, before decoding any cells.
            if (header.CellCount > KilnSchematicCells) throw new ArgumentException(TooBigForKiln);
            ClipboardArgs.CheckBox(new(0, 0, 0, header.Size.X, header.Size.Y, header.Size.Z));
            if (Math.Abs(header.CellSize - worldCellSize) > 1e-9) throw new ArgumentException("That blueprint uses a different block size.");
            stream.Position = 0;
            var schematic = Schematic.Read(stream);
            var offset = FileOffset(schematic);
            // s6-adopt: Kiln's prop entries have no size; Shaper's header block keeps each scaled prop's, by its place in the list.
            var sizes = header.Shaper?.PropScales;
            var props = schematic.Props.Select((p, i) =>
            {
                var angles = ClipboardProps.Angles(p.Rotation);
                return new PropRecord(p.Template, p.Offset / (float)schematic.CellSize, angles.Yaw, angles.Pitch, angles.Roll, IsAsymmetric: true, ItemId: p.ItemId,
                    Scale: sizes?.GetValueOrDefault(i, 1f) ?? 1f);
            }).ToArray();
            ClipboardArgs.CheckBox(new(0, 0, 0, schematic.SizeX, schematic.SizeY, schematic.SizeZ));
            // perf-mod: the cells are mapped when first needed (off the tick for a paste): one pass, one array, handed to
            // the clipboard without another copy.
            var clipboard = new Lazy<CellClipboard>(() =>
            {
                var source = schematic.Cells;
                var cells = new CoreCell[source.Length];
                for (int i = 0; i < cells.Length; i++) cells[i] = new CoreCell(source[i].Raw, source[i].IsBuilding);
                return CellClipboard.Adopt(schematic.SizeX, schematic.SizeY, schematic.SizeZ, cells, props);
            }, LazyThreadSafetyMode.ExecutionAndPublication);
            // A malicious file must not use far-away prop anchors to reach outside its checked paste footprint.
            foreach (var p in props)
                if (p.Position.X < 0 || p.Position.Y < 0 || p.Position.Z < 0 ||
                    p.Position.X > schematic.SizeX || p.Position.Y > schematic.SizeY || p.Position.Z > schematic.SizeZ)
                    throw new ArgumentException("An object is outside that blueprint. Choose another file.");
            return new DecodeCache.Entry(clipboard, new(0, 0, 0, schematic.SizeX, schematic.SizeY, schematic.SizeZ), props, offset, header.CellSize);
        }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException or System.Text.Json.JsonException or FormatException or OverflowException)
        { throw new InvalidDataException("That blueprint couldn't be read.", e); }
    }
    /// <summary>s8-1218: the most cells Kiln's blueprint file format holds (Kiln.Build's <see cref="Schematic"/>: 4,194,304
    /// cells). Shaper has no limit of its own; a bigger Blueprint needs Kiln's format to grow (KILN-ASKS).</summary>
    public const long KilnSchematicCells = 1L << 22;

    /// <summary>The words for a Blueprint over <see cref="KilnSchematicCells"/>.</summary>
    public const string TooBigForKiln = "Blueprints hold up to 4,194,304 cells for now: that's the most Kiln's blueprint files take. Save a smaller part, or use copy and paste.";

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
    protected override OperationOutcome Captured(OperationContext ctx, CellClipboard clipboard, string note)
    {
        string name = Name(ctx.Args);
        var bounds = clipboard.Bounds;
        if (bounds.Count > KilnSchematicCells) return OperationOutcome.Refused(RefusalCode.TooLarge, TooBigForKiln);
        // Kiln's on-disk format has no occupancy bit. Drop stale material on air, but preserve unpainted blocks.
        var cells = clipboard.Cells.ToArray().Select(c => c.IsAir ? Voxel.Air : new Voxel(c.Raw)).ToArray();
        var objects = clipboard.Props.ToArray().Select(p => new SchematicProp(p.Template, "", p.Position * (float)ctx.World.CellSize,
            ClipboardProps.Rotation(p), 0)).ToArray();
        // s6-adopt: the size of each scaled prop, by its place in the list (Kiln's prop entries have none)
        var sizes = clipboard.Props.ToArray().Select((p, i) => (p, i)).Where(x => !PropScales.IsNormal(x.p.Scale))
            .ToDictionary(x => x.i, x => x.p.Scale);
        var offset = (ctx.Args.GetBool("clipboard") ? ClipboardStore.OffsetOf(ctx) : ClipboardArgs.CopyOffset(ctx, ctx.Selection!.Bounds)) ?? default;
        var schematic = new Schematic(bounds.SizeX, bounds.SizeY, bounds.SizeZ, cells, objects, new CellPos(checked(-offset.X), checked(-offset.Y), checked(-offset.Z)), ctx.World.CellSize)
        { Name = name, Author = ctx.Caller.Name };
        var thumbnailCells = clipboard.Cells.ToArray().Select(c => c.IsAir ? (ushort)0 : (ushort)(c.Raw | (c.Fill == 0 ? 0xff00 : 0))).ToArray();
        var thumbnail = SchematicThumbnails.Render(new(bounds.SizeX, bounds.SizeY, bounds.SizeZ), thumbnailCells, new Dictionary<byte, ThumbnailColor>(),
            clipboard.Props.ToArray().Select(p => new ThumbnailProp(p.Position.X, p.Position.Y, p.Position.Z)).ToArray());
        using var input = new MemoryStream(schematic.ToBytes());
        using var output = new MemoryStream();
        SchematicHeaders.Write(input, output, new ShaperMetadata
        {
            Author = ctx.Caller.Name, Created = DateTimeOffset.UtcNow, CellCount = bounds.Count,
            PropCount = objects.Length, ThumbnailPng = thumbnail.Png, PropScales = sizes.Count > 0 ? sizes : null,
        });
        string? earlier = ctx.Services?.Schematics.Names(ctx.Caller.Player).FirstOrDefault(n => SchemNames.Word(n) == SchemNames.Word(name));
        if (ctx.Services?.Schematics.Accept(ctx.Caller.Player, earlier ?? name, output.ToArray()) != true)
            return OperationOutcome.Refused(RefusalCode.TooLarge, "That blueprint is too large to keep. Select less.");
        return OperationOutcome.Done($"Saved '{name.Replace(' ', '_')}'" + (earlier is not null ? " (replaced your earlier one)." : $" ({bounds.Count:N0} cells, {objects.Length:N0} objects).") + note,
            data: new ShaperArgs().Set("saved.name", earlier ?? name));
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
        if (ctx.PreviewOnly) return OperationOutcome.Done($"This copies {SchemNames.Word(name)} to your PC.");
        var data = new ShaperArgs().Set(ShaperArgs.PositionalKey(0), "pull").Set(ShaperArgs.PositionalKey(1), name)
            .Set("library", library ? "1" : "0").Set(ClientCommand.Key, "schem");
        return OperationOutcome.Done("Copying the blueprint to your PC...", data: data);
    }
    public override async Task<OperationOutcome> RunAsync(OperationContext ctx)
    {
        string action = ActionFor(ctx.Args);
        try
        {
            if (action == "save" && ctx.Args.GetBool("clipboard"))
                return ctx.PreviewOnly ? OperationOutcome.Refused(RefusalCode.NoPreview, "Saving a Blueprint makes no world change. Save it directly.")
                    : Captured(ctx, ClipboardStore.Get(ctx), "");
            if (action == "list")
            {
                var names = SchemNames.ForList(ctx.Services!, ctx.Caller.Player);
                var (offset, limit) = ResultPages.Read(ctx.Args, 12, names.Count);
                var rows = names.Skip(offset).Take(limit).ToArray();
                var data = ResultPages.Mark(new ShaperArgs().Set("count", rows.Length).Set("total", names.Count), offset, rows.Length, names.Count);
                for (int i = 0; i < rows.Length; i++) data.Set($"name.{i}", rows[i]);
                return OperationOutcome.Done(rows.Length == 0 ? "No blueprints yet. Use blueprint save <name>." : "Blueprints: " + string.Join(", ", rows) + ".", data: data);
            }
            if (action == "load")
            {
                if (SchematicShareCodes.TryDecode(NameWord(ctx.Args), out _))
                    return ctx.PreviewOnly ? OperationOutcome.Done("This will fetch a shared blueprint. Load it first, then preview its paste.") : ClientCommand.Forward(ctx, "Fetching the shared blueprint...");
                var entry = Load(ctx, Name(ctx.Args));
                var offset = entry.Offset;
                bool include = ClipboardArgs.Props(ctx, out string note);
                if (!ctx.PreviewOnly)
                {
                    // perf-mod: the cells are made off the tick.
                    var clipboard = await ctx.OffTick("shaper.decode", _ => include ? entry.Clipboard.Value : entry.Clipboard.Value.WithoutProps());
                    ClipboardStore.Put(ctx, clipboard, offset);
                }
                var at = ClipboardArgs.Target(ctx, offset);
                return OperationOutcome.Done($"{(ctx.PreviewOnly ? "Ready to load" : "Loaded")} {Name(ctx.Args).Replace(' ', '_')}. Use paste to place it." + note,
                    data: ctx.PreviewOnly ? PreviewMarkers.Box(new CellBox(at.X, at.Y, at.Z, entry.Size.SizeX, entry.Size.SizeY, entry.Size.SizeZ), ctx.World, "Blueprint") : null);
            }
            if (action == "pull") return Pull(ctx);
            return await base.RunAsync(ctx);
        }
        catch (Exception e) when (e is ArgumentException or InvalidDataException or OverflowException) { return Refusal(e); }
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
    internal static IReadOnlyList<string> ForList(ShaperServices services, EntityId player) =>
        services.Schematics.Names(player).Concat(LibraryNames(services)).Select(Word)
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToArray();

    internal static IEnumerable<string> LibraryNames(ShaperServices services)
    {
        // List is the explicit header-reading path; completion never comes here. Bound unexpectedly large libraries.
        // Libraries may return shorter pages than asked (ShareServerLibrary: 12), so advance by what came back.
        for (int offset = 0; offset < 4096;)
        {
            var page = services.Library.List(offset, 64);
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
    internal sealed record Entry(Lazy<CellClipboard> Clipboard, SCellBox Size, PropRecord[] Props, SCellPos Offset, double CellSize);

    private const int Keep = 2;
    private static readonly object Gate = new();
    private static readonly List<(byte[] Bytes, Entry Value)> Entries = [];

    public static bool TryGet(byte[] bytes, out Entry entry)
    {
        lock (Gate)
        {
            // The same array (the session inbox) needs no compare.
            foreach (var e in Entries)
                if (ReferenceEquals(e.Bytes, bytes)) { entry = e.Value; return true; }
            for (int i = 0; i < Entries.Count; i++)
                if (Entries[i].Bytes.AsSpan().SequenceEqual(bytes))
                {
                    entry = Entries[i].Value;
                    Entries[i] = (bytes, entry);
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
            Entries.Add((bytes, entry));
        }
    }

    /// <summary>Forgets every entry (tests).</summary>
    public static void Clear()
    {
        lock (Gate) Entries.Clear();
    }
}
