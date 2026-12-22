using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using KilnShaper.Core.Ops;
using KilnShaper.Core.Texts;

namespace KilnShaper.Core.Schematics;

/// <summary>Dimensions in cells. Kiln stores x fastest, then y, then z.</summary>
public readonly record struct SchematicSize(int X, int Y, int Z)
{
    public long Count => (long)X * Y * Z;

    internal void Validate()
    {
        // s8-1218: no size limit (the owner: no size caps), only a well-formed size: every axis positive, and a cell count
        // whose cell data (two bytes a cell) fits (checked before multiplying, so malicious dimensions cannot overflow Int64;
        // review: the data check counts Count * 2 bytes, which wrapped for a count over long.MaxValue / 2).
        if (X <= 0 || Y <= 0 || Z <= 0 || (long)X * Y > long.MaxValue / 2 / Z)
            throw TextErrors.Argument(TextRef.Of("errors.blueprint.bad_size"), "A blueprint's size must be positive on every axis and fit its cell data.");
    }
}

/// <summary>Shaper's optional header extension. PNG bytes are encoded as base64; references are opaque, never fetched here.</summary>
public sealed record ShaperMetadata
{
    public IReadOnlyList<string> Tags { get; init; } = [];
    public string? Author { get; init; }
    public DateTimeOffset? Created { get; init; }
    public long? CellCount { get; init; }
    public int? PropCount { get; init; }
    public string? ThumbnailReference { get; init; }
    public byte[]? ThumbnailPng { get; init; }
    /// <summary>The size of each scaled prop, by its place in the file's prop list (Kiln's own prop entries have no size);
    /// a prop not listed is at size 1. Each size is finite and above 0. Null or empty: the key is left out.</summary>
    public IReadOnlyDictionary<int, float>? PropScales { get; init; }
    /// <summary>Which cells belong to the building when it isn't its whole box (<see cref="SchematicShape"/>), so pasting it with
    /// its air clears only those. Kept as text here: a header is read often, the shape only when the cells are. Null: the
    /// whole box.</summary>
    public string? Included { get; init; }
}

/// <summary>The shape of a building that isn't its whole box (a sphere, a curve, one without its terrain): one bit per cell in
/// file order, compressed, as text for <see cref="ShaperMetadata.Included"/>.</summary>
public static class SchematicShape
{
    /// <summary>The longest text a header carries (a header is read whole to list a file): enough for a ball about 500 cells
    /// across.</summary>
    public const int MaxChars = 1 << 20;

    /// <summary>The text for <paramref name="included"/>: null for a whole box, and with <paramref name="lost"/> set for a shape
    /// too intricate for a header.</summary>
    public static string? Encode(ReadOnlySpan<bool> included, out bool lost)
    {
        lost = false;
        if (included.IndexOf(false) < 0) return null;
        string text = SchematicSiteMetadataCodec.PackBits(included);
        lost = text.Length > MaxChars;
        return lost ? null : text;
    }

    /// <summary>The cells of a file's text; throws <see cref="InvalidDataException"/> when it isn't one flag for each of its
    /// <paramref name="cells"/> cells. Read the cells first: the count comes from the file.</summary>
    public static bool[] Decode(string text, int cells)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length is 0 or > MaxChars) throw Damaged();
        try { return SchematicSiteMetadataCodec.UnpackBits(text, cells); }
        catch (InvalidDataException e) { throw Damaged(e); }
    }

    private static InvalidDataException Damaged(Exception? inner = null) =>
        TextErrors.InvalidData(TextRef.Of("errors.blueprint.shape"), "The blueprint's saved shape is damaged.", inner);
}

/// <summary>A header-only snapshot; no cell decompression is performed.</summary>
public sealed record SchematicHeader(string Name, string Author, SchematicSize Size, double CellSize, int PropCount,
    uint PackedLength, ShaperMetadata? Shaper)
{
    public long CellCount => Size.Count;
}

/// <summary>Reads Kiln v1 framing and edits only the shaper JSON block, preserving all other JSON values and packed bytes.</summary>
public static class SchematicHeaders
{
    /// <summary>s8-1218: the most header bytes one file can hold (a .NET byte array's limit); no size cap of its own.</summary>
    public static readonly int MaxHeaderBytes = Array.MaxLength - 20;
    /// <summary>Embedded thumbnail cap (the gallery's PNG cap). Library entries keep these bytes in memory.</summary>
    public const int MaxThumbnailBytes = 512 << 10;
    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>Leaves the stream open at the first packed byte. Seekable streams are checked for a truncated payload.</summary>
    public static SchematicHeader Read(Stream input) => Parse(input).Header;

    /// <summary>Writes an updated header and the untouched DEFLATE payload; both streams stay open. Unknown extension keys survive.
    /// Streams must be different. Stream writes are not atomic; use UpdateFile for files.</summary>
    public static void Write(Stream input, Stream output, ShaperMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        if (ReferenceEquals(input, output)) throw new ArgumentException("Use different input and output streams.");
        var (root, header) = Parse(input);
        var shaper = root["shaper"] as JsonObject ?? new JsonObject();
        ValidateMetadata(metadata, header.PropCount);
        shaper["tags"] = new JsonArray(metadata.Tags.Select(t => (JsonNode?)JsonValue.Create(t)).ToArray());
        Set(shaper, "author", metadata.Author is null ? null : JsonValue.Create(metadata.Author));
        Set(shaper, "created", metadata.Created is null ? null : JsonValue.Create(metadata.Created.Value.ToString("O", CultureInfo.InvariantCulture)));
        Set(shaper, "cellCount", metadata.CellCount is null ? null : JsonValue.Create(metadata.CellCount.Value));
        Set(shaper, "propCount", metadata.PropCount is null ? null : JsonValue.Create(metadata.PropCount.Value));
        Set(shaper, "thumbnailRef", metadata.ThumbnailReference is null ? null : JsonValue.Create(metadata.ThumbnailReference));
        Set(shaper, "thumbnailPng", metadata.ThumbnailPng is null ? null : JsonValue.Create(Convert.ToBase64String(metadata.ThumbnailPng)));
        Set(shaper, "propScales", metadata.PropScales is not { Count: > 0 } scales ? null : new JsonObject(scales.OrderBy(p => p.Key)
            .Select(p => KeyValuePair.Create(p.Key.ToString(CultureInfo.InvariantCulture), (JsonNode?)JsonValue.Create(p.Value)))));
        Set(shaper, "included", metadata.Included is null ? null : JsonValue.Create(metadata.Included));
        if (root["shaper"] is null) root["shaper"] = shaper;
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(root);
        if (json.Length > MaxHeaderBytes) throw TextErrors.Argument(TextRef.Of("errors.blueprint.header_too_large"), "The blueprint header is too large.");
        output.Write("KSCHEM\r\n"u8);
        WriteUInt(output, 1);
        WriteUInt(output, (uint)json.Length);
        output.Write(json);
        WriteUInt(output, header.PackedLength);
        CopyExactly(input, output, header.PackedLength);
    }

    /// <summary>Atomically replaces a file after writing a sibling temporary file. Failure leaves the old file intact.</summary>
    public static void UpdateFile(string path, ShaperMetadata metadata)
    {
        string full = Path.GetFullPath(path);
        string temporary = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var input = File.OpenRead(full))
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            {
                Write(input, output, metadata);
                output.Flush(flushToDisk: true); // durable before the rename, so a crash cannot leave an empty file in place
            }
            File.Move(temporary, full, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static void Set(JsonObject target, string key, JsonNode? value)
    {
        if (value is null) target.Remove(key); else target[key] = value;
    }

    private static (JsonObject Root, SchematicHeader Header) Parse(Stream input)
    {
        ArgumentNullException.ThrowIfNull(input);
        try
        {
            Span<byte> prefix = stackalloc byte[16];
            input.ReadExactly(prefix);
            if (!prefix[..8].SequenceEqual("KSCHEM\r\n"u8) || BinaryPrimitives.ReadUInt32LittleEndian(prefix[8..]) != 1)
                throw TextErrors.InvalidData(TextRef.Of("errors.blueprint.not_supported"), "This is not a supported Kiln blueprint.");
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(prefix[12..]);
            if (length > MaxHeaderBytes || (input.CanSeek && length > input.Length - input.Position))
                throw TextErrors.InvalidData(TextRef.Of("errors.blueprint.header_incomplete"), "The blueprint header is too large or incomplete.");
            byte[] json = new byte[(int)length];
            input.ReadExactly(json);
            var root = JsonNode.Parse(json) as JsonObject ?? throw TextErrors.InvalidData(TextRef.Of("errors.blueprint.header_not_object"), "The blueprint header must be an object.");
            if ((string?)root["format"] != "kiln.schematic" || (int?)root["version"] != 1)
                throw TextErrors.InvalidData(TextRef.Of("errors.blueprint.unsupported_format"), "The blueprint header has an unsupported format.");
            var dims = root["size"]!.AsArray();
            if (dims.Count != 3) throw TextErrors.InvalidData(TextRef.Of("errors.blueprint.three_dimensions"), "A blueprint needs three dimensions.");
            var size = new SchematicSize((int)dims[0]!, (int)dims[1]!, (int)dims[2]!);
            size.Validate();
            double cellSize = (double?)root["cellSize"] ?? .5;
            if (!double.IsFinite(cellSize) || cellSize <= 0) throw TextErrors.InvalidData(TextRef.Of("errors.blueprint.bad_cell_size"), "Invalid cell size.");
            int props = KilnReadableExtras(root);
            ShaperMetadata? metadata = root["shaper"] is null ? null : ReadMetadata(root["shaper"]!.AsObject(), props);
            Span<byte> packed = stackalloc byte[4];
            input.ReadExactly(packed);
            uint count = BinaryPrimitives.ReadUInt32LittleEndian(packed);
            if (input.CanSeek && count > input.Length - input.Position)
                throw TextErrors.InvalidData(TextRef.Of("errors.blueprint.cells_too_large"), "The blueprint cell data is too large or incomplete.");
            return (root, new((string?)root["name"] ?? "", (string?)root["author"] ?? "", size, cellSize, props, count, metadata));
        }
        catch (Exception ex) when (ex is EndOfStreamException or JsonException or InvalidOperationException or ArgumentException or FormatException or OverflowException or NullReferenceException)
        {
            throw TextErrors.InvalidData(TextRef.Of("errors.blueprint.header_invalid"), "The blueprint header is incomplete or invalid.", ex);
        }
    }

    /// <summary>Mirrors what Kiln's Schematic.Read parses beyond the size (props, anchor, text fields), so a header Kiln
    /// would refuse is not listed or exported as a schematic. Returns the prop count as Kiln counts it (objects only).</summary>
    private static int KilnReadableExtras(JsonObject root)
    {
        _ = (string?)root["description"];
        if (root["anchor"]?.AsArray() is { } anchor)
        {
            if (anchor.Count != 3) throw TextErrors.InvalidData(TextRef.Of("errors.blueprint.anchor"), "The anchor needs three numbers.");
            _ = (int)anchor[0]!; _ = (int)anchor[1]!; _ = (int)anchor[2]!;
        }
        int count = 0;
        if (root["props"] is JsonArray props)
            foreach (var prop in props.OfType<JsonObject>())
            {
                if (count % 256 == 255) ComputeCancel.Step();
                _ = Guid.Parse((string)prop["template"]!);
                _ = (string?)prop["name"];
                var pos = prop["pos"]!.AsArray();
                if (pos.Count < 3) throw TextErrors.InvalidData(TextRef.Of("errors.blueprint.prop_position"), "A prop needs a three-number position.");
                for (int i = 0; i < 3; i++) if (!double.IsFinite((double)pos[i]!)) throw TextErrors.InvalidData(TextRef.Of("errors.blueprint.prop_position_finite"), "A prop position must be finite.");
                if (prop["rot"]?.AsArray() is { } rot)
                {
                    if (rot.Count < 4) throw TextErrors.InvalidData(TextRef.Of("errors.blueprint.prop_rotation"), "A prop rotation needs four numbers.");
                    for (int i = 0; i < 4; i++) _ = (double)rot[i]!;
                }
                _ = (uint?)prop["item"];
                count++;
            }
        else if (root["props"] is not null) throw TextErrors.InvalidData(TextRef.Of("errors.blueprint.props_list"), "Props must be a list.");
        return count;
    }

    private static ShaperMetadata ReadMetadata(JsonObject shaper, int propCount)
    {
        var result = new ShaperMetadata
        {
            Tags = shaper["tags"]?.AsArray().Select(t => (string)t!).ToArray() ?? [],
            Author = (string?)shaper["author"],
            Created = shaper["created"] is null ? null : DateTimeOffset.Parse((string)shaper["created"]!, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
            CellCount = (long?)shaper["cellCount"], PropCount = (int?)shaper["propCount"],
            ThumbnailReference = (string?)shaper["thumbnailRef"],
            ThumbnailPng = shaper["thumbnailPng"] is null ? null : Convert.FromBase64String((string)shaper["thumbnailPng"]!),
            PropScales = shaper["propScales"] is null ? null : ReadScales(shaper["propScales"]!.AsObject()),
            Included = (string?)shaper["included"],
        };
        ValidateMetadata(result, propCount);
        return result;
    }

    /// <summary>"propScales": { "&lt;index&gt;": size }, each index a plain whole number (no sign, no leading zero).</summary>
    private static Dictionary<int, float> ReadScales(JsonObject scales)
    {
        var result = new Dictionary<int, float>();
        foreach (var (key, value) in scales)
        {
            int index = int.Parse(key, NumberStyles.None, CultureInfo.InvariantCulture);
            if (index.ToString(CultureInfo.InvariantCulture) != key) throw new FormatException("A prop size's index must be a plain number.");
            result[index] = (float)value!;
        }
        return result;
    }

    private static void ValidateMetadata(ShaperMetadata metadata, int propCount)
    {
        if (metadata.PropScales is { } scales)
            foreach (var (index, scale) in scales)
                if (index < 0 || index >= propCount || !float.IsFinite(scale) || !(scale > 0))
                    throw TextErrors.Argument(TextRef.Of("errors.blueprint.prop_size"), "A prop size must be above 0 and belong to a prop in the blueprint.");
        if (metadata.Tags is null || metadata.Tags.Any(t => string.IsNullOrWhiteSpace(t)) || metadata.CellCount < 0 || metadata.PropCount < 0)
            throw TextErrors.Argument(TextRef.Of("errors.blueprint.tags"), "Tags must not be blank and counts must not be negative.");
        if (metadata.Included is { Length: 0 or > SchematicShape.MaxChars })
            throw TextErrors.Argument(TextRef.Of("errors.blueprint.shape"), "The blueprint's saved shape is damaged.");
        if (metadata.ThumbnailPng is { } png && (png.Length > MaxThumbnailBytes || !png.AsSpan().StartsWith(PngSignature)))
            throw TextErrors.Argument(TextRef.Of("errors.blueprint.thumbnail"), "An embedded thumbnail must be a PNG of at most 512 KiB.");
    }

    private static void WriteUInt(Stream output, uint value)
    {
        Span<byte> bytes = stackalloc byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(bytes, value); output.Write(bytes);
    }

    private static void CopyExactly(Stream input, Stream output, uint length)
    {
        byte[] buffer = new byte[81920];
        while (length > 0)
        {
            int read = input.Read(buffer, 0, (int)Math.Min(length, (uint)buffer.Length));
            if (read == 0) throw TextErrors.InvalidData(TextRef.Of("errors.blueprint.cells_incomplete"), "The blueprint cell data is incomplete.");
            output.Write(buffer, 0, read); length -= (uint)read;
        }
    }
}
