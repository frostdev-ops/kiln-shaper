using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using KilnShaper.Core.Texts;

namespace KilnShaper.Core.Schematics;

public enum StructureTrigger { Once, Command, Event }
public enum StructurePasteMode { Replace, Merge }
[Flags]
public enum StructureBuildFlags { None = 0, InBases = 1, RespectZones = 2, AllowAltars = 4, Transient = 8, GameSave = 16 }
public readonly record struct StructurePoint(double X, double Y, double Z);
/// <summary>K13 placement rule. Rotation is degrees (not the quarter turns used by Kiln.PasteOptions).</summary>
public sealed record StructureExportRule
{
    public StructureTrigger Trigger { get; init; }
    public StructurePoint? At { get; init; }
    public string? Event { get; init; }
    public bool Repeat { get; init; }
    public int RotationDegrees { get; init; }
    public StructurePasteMode Mode { get; init; }
    public bool ClearProps { get; init; }
    public StructureBuildFlags Flags { get; init; }
    public string? DisplayName { get; init; }
}
public sealed record StructureExportResult(string SchematicPath, string ContentPath);

/// <summary>Exports the K13 structures/ + content/ layout, not a complete mod manifest. No world changes occur here.</summary>
public static class SchematicDataPacks
{
    private static readonly (StructureBuildFlags Bit, string Name)[] FlagNames =
        [(StructureBuildFlags.InBases, "inBases"), (StructureBuildFlags.RespectZones, "respectZones"),
         (StructureBuildFlags.AllowAltars, "allowAltars"), (StructureBuildFlags.Transient, "transient"), (StructureBuildFlags.GameSave, "gameSave")];

    /// <summary>Exports into a NEW folder. Refuses existing destinations, validates before writing, stages then renames.
    /// The caller adds kiln.mod.json or copies these two folders into its own data pack.</summary>
    public static StructureExportResult Export(string directory, string name, ReadOnlySpan<byte> schematic, StructureExportRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        if (name is null || name == "comment" || !Regex.IsMatch(name, "^[A-Za-z0-9_-][A-Za-z0-9_.-]{0,63}\\z", RegexOptions.CultureInvariant))
            throw TextErrors.Argument(TextRef.Of("errors.data_pack.name"), "Use a structure name of 1 to 64 letters, digits, dashes, underscores or dots. It can't start with a dot or be 'comment'.");
        Validate(rule);
        // Inspect the complete framing; the cells remain byte-for-byte what Kiln wrote.
        ValidateSchematic(schematic);
        string full = Path.GetFullPath(directory);
        if (Directory.Exists(full) || File.Exists(full)) throw TextErrors.IO(TextRef.Of("errors.data_pack.new_folder"), "Choose a new folder for the exported data pack.");
        string parent = Path.GetDirectoryName(full) ?? throw TextErrors.Argument(TextRef.Of("errors.data_pack.parent_folder"), "The export needs a parent folder.");
        Directory.CreateDirectory(parent);
        string staging = Path.Combine(parent, ".shaper-export-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(staging, "structures"));
            Directory.CreateDirectory(Path.Combine(staging, "content"));
            File.WriteAllBytes(Path.Combine(staging, "structures", name + ".kschem"), schematic);
            var pack = new JsonObject { ["format"] = 1, ["structures"] = new JsonObject { [name] = RuleJson(name, rule) } };
            File.WriteAllText(Path.Combine(staging, "content", "structures.json"), pack.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
            Directory.Move(staging, full);
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
        return new(Path.Combine(full, "structures", name + ".kschem"), Path.Combine(full, "content", "structures.json"));
    }

    private static void ValidateSchematic(ReadOnlySpan<byte> schematic)
    {
        byte[] bytes = schematic.ToArray();
        using var input = new MemoryStream(bytes);
        var header = SchematicHeaders.Read(input);
        using var packed = new MemoryStream(bytes, (int)input.Position, (int)header.PackedLength, false);
        using var deflate = new DeflateStream(packed, CompressionMode.Decompress);
        long remaining = header.CellCount * 2;
        Span<byte> buffer = stackalloc byte[8192];
        while (remaining > 0)
        {
            LongWork.Step();
            int got = deflate.Read(buffer[..(int)Math.Min(remaining, buffer.Length)]);
            if (got == 0) throw TextErrors.InvalidData(TextRef.Of("errors.blueprint.fewer_cells"), "The blueprint has fewer cells than its dimensions.");
            remaining -= got;
        }
        if (deflate.ReadByte() != -1) throw TextErrors.InvalidData(TextRef.Of("errors.blueprint.more_cells"), "The blueprint has more cells than its dimensions.");
    }

    private static void Validate(StructureExportRule rule)
    {
        if (!Enum.IsDefined(rule.Trigger) || !Enum.IsDefined(rule.Mode) || (rule.Flags & ~(StructureBuildFlags)31) != 0)
            throw TextErrors.Argument(TextRef.Of("errors.data_pack.placement"), "Unknown placement choice.");
        if (rule.RotationDegrees is not (0 or 90 or 180 or 270)) throw TextErrors.Argument(TextRef.Of("errors.data_pack.turn"), "Turn by 0, 90, 180 or 270 degrees.");
        if (rule.Trigger == StructureTrigger.Once && (rule.At is null || rule.Repeat)) throw TextErrors.Argument(TextRef.Of("errors.data_pack.once"), "Once-per-world structures need a position and cannot repeat.");
        if (rule.Trigger == StructureTrigger.Event && (string.IsNullOrWhiteSpace(rule.Event) || rule.Event.Trim().Length > 128))
            throw TextErrors.Argument(TextRef.Of("errors.data_pack.event_name"), "Choose an event name of 1 to 128 characters.");
        if (rule.Trigger != StructureTrigger.Event && rule.Event is not null) throw TextErrors.Argument(TextRef.Of("errors.data_pack.event_only"), "An event name is only used when it is placed on an event.");
        if (rule.At is { } at && (!double.IsFinite(at.X) || !double.IsFinite(at.Y) || !double.IsFinite(at.Z)))
            throw TextErrors.Argument(TextRef.Of("errors.data_pack.position"), "The position must contain finite numbers.");
        if (rule.DisplayName is not null && string.IsNullOrWhiteSpace(rule.DisplayName)) throw TextErrors.Argument(TextRef.Of("errors.data_pack.display_name"), "The display name cannot be blank.");
        if (rule.Flags.HasFlag(StructureBuildFlags.Transient) && (!rule.Repeat || rule.Flags.HasFlag(StructureBuildFlags.GameSave)))
            throw TextErrors.Argument(TextRef.Of("errors.data_pack.temporary"), "Temporary structures must repeat and cannot use the game's saving rule.");
    }

    private static JsonObject RuleJson(string name, StructureExportRule rule)
    {
        var json = new JsonObject
        {
            ["schematic"] = name + ".kschem", ["place"] = rule.Trigger.ToString().ToLowerInvariant(),
            ["rotation"] = rule.RotationDegrees, ["mode"] = rule.Mode.ToString().ToLowerInvariant(),
            ["clearProps"] = rule.ClearProps, ["repeat"] = rule.Repeat,
            ["flags"] = new JsonArray(FlagNames.Where(f => rule.Flags.HasFlag(f.Bit)).Select(f => (JsonNode?)JsonValue.Create(f.Name)).ToArray())
        };
        if (rule.At is { } at) json["at"] = new JsonArray(at.X, at.Y, at.Z);
        if (rule.Event is { } ev) json["event"] = ev.Trim();
        if (rule.DisplayName is { } display) json["displayName"] = display;
        return json;
    }
}
