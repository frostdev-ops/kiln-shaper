using System.Numerics;
using Kiln;
using KilnShaper.Core.Texts;

namespace KilnShaper.Zones;

/// <summary>A rule zone snapshot. The geometry is resolved on the server, including an altar's current build area.</summary>
public sealed record ZoneEntry(string Key, string Owner, RuleZone Zone, long Order, bool Active, ZoneRules Enforced,
    string Reason, WorldPosition Min, WorldPosition Max, double Volume)
{
    public string DisplayName => string.IsNullOrWhiteSpace(Zone.Name) ? Key : Zone.Name;
}

/// <summary>What a zone write did: <paramref name="Text"/> in English, and <paramref name="Words"/> (the same text as a key) to say it
/// in a player's language (<see cref="TextIn"/>); a result without words says its <paramref name="Text"/>.</summary>
public sealed record ZoneWriteResult(bool Ok, string Text, TextRef? Words = null)
{
    /// <summary>A result whose words come from the locale.</summary>
    public static ZoneWriteResult Said(bool ok, TextRef words) => new(ok, ShaperLocale.ResolveIn(ShaperLocale.English, words), words);

    /// <summary>The result's text in <paramref name="language"/> (a player's).</summary>
    public string TextIn(string? language) => Words is { } words ? ShaperLocale.ResolveIn(language, words) : Text;
}

/// <summary>The live remaining uncounted-altar capacity, or unknown. Never derive the engine's hard capacity in the mod.</summary>
public interface IAltarRoomSource
{
    int? RemainingRoom { get; }
    string? RoomReason => null;
}

/// <summary>Integration enables KILN_ALTAR_ROOM once the SDK contains the reviewed AltarClasses.Room() API.
/// No reflection, inferred engine limits, or guessed capacity with the older feed.</summary>
[ServerOnly]
public sealed class KilnAltarRoomSource : IAltarRoomSource
{
    public int? RemainingRoom
    {
        get
        {
#if KILN_ALTAR_ROOM
            var room = AltarClasses.Room();
            return room.Available ? room.Room : null;
#else
            return null;
#endif
        }
    }
    public string? RoomReason
    {
        get
        {
#if KILN_ALTAR_ROOM
            var room = AltarClasses.Room();
            return room.Available && room.Room == 0 ? room.Reason : null;
#else
            return null;
#endif
        }
    }
}

/// <summary>Tick-thread seam around Kiln's persistent policy services, not voxel edits. Fakes record every mutation.</summary>
public interface IZonesWorld
{
    bool Available { get; }
    bool AltarsAvailable { get; }
    bool HiddenAvailable => AltarsAvailable;
    bool UncountedAvailable => AltarsAvailable;
    ZoneRules AvailableRules { get; }
    IReadOnlyList<ZoneEntry> All { get; }
    IReadOnlyList<string> Groups { get; }
    ZoneEntry? Get(string key);
    PlayerBase? AimedAltar(EntityId player);
    PlayerBase? Base(EntityId altar);
    AltarClass? ClassOf(EntityId altar);
    ZoneWriteResult Set(string key, RuleZone zone);
    ZoneWriteResult Remove(string key);
    ZoneWriteResult SetAltar(EntityId altar, AltarClass value);
    ZoneWriteResult RemoveAltar(EntityId altar);
    Task<ZoneWriteResult> Jump(EntityId player, WorldPosition position);
}

[ServerOnly]
public sealed class KilnZonesWorld : IZonesWorld, IAltarRoomSource
{
    public bool Available => RuleZones.Available;
    public bool AltarsAvailable => AltarClasses.Available;
    public bool HiddenAvailable => AltarClasses.HiddenAvailable;
    public bool UncountedAvailable => AltarClasses.UncountedAvailable;
    public ZoneRules AvailableRules => RuleZones.AvailableRules;
    public IReadOnlyList<ZoneEntry> All => RuleZones.Available ? RuleZones.All.Select(Map).ToArray() : [];
    public ZoneEntry? Get(string key) => RuleZones.Available && RuleZones.Get(key) is { } z ? Map(z) : null;
    public IReadOnlyList<string> Groups => Permissions.ToJson()["groups"] is System.Text.Json.Nodes.JsonObject groups
        ? groups.Select(g => g.Key).Order(StringComparer.OrdinalIgnoreCase).ToArray() : [];
    private readonly IAltarRoomSource altarRoom = new KilnAltarRoomSource();
    public int? RemainingRoom => altarRoom.RemainingRoom;
    public string? RoomReason => altarRoom.RoomReason;
    public PlayerBase? Base(EntityId altar) => Build.Available ? Build.Bases.FirstOrDefault(b => b.Altar == altar && !b.Abandoned) : null;
    public AltarClass? ClassOf(EntityId altar) => AltarsAvailable ? AltarClasses.Get(altar)?.Class : null;

    /// <summary>Nearest altar centre along the server's player-camera ray, within 2 m and 64 m reach. No client-supplied
    /// entity id is trusted. Kiln currently exposes no server crosshair/entity raycast; this is not an occlusion test.</summary>
    public PlayerBase? AimedAltar(EntityId player)
    {
        if (!Build.Available || !Players.Available || !Capabilities.Is("players.aim") || Players.Find(player)?.Aim is not { } aim) return null;
        return ZoneGeometry.AimedAltar(Build.Bases, aim.Origin, aim.Direction);
    }
    public ZoneWriteResult Set(string key, RuleZone zone)
    { if (!RuleZones.Available) return ZoneWriteResult.Said(false, TextRef.Of("zones.write.unavailable")); return WriteZone(() => RuleZones.Set(key, zone), TextRef.Of("zones.write.saved")); }
    public ZoneWriteResult Remove(string key)
    { if (!RuleZones.Available) return ZoneWriteResult.Said(false, TextRef.Of("zones.write.unavailable")); return WriteZone(() => RuleZones.Remove(key), TextRef.Of("zones.write.removed")); }
    public ZoneWriteResult SetAltar(EntityId altar, AltarClass value)
    { if (!AltarClasses.Available) return ZoneWriteResult.Said(false, TextRef.Of("zones.write.altars_unavailable")); return WriteAltar(() => AltarClasses.Set(altar, value), TextRef.Of("zones.write.altar_saved")); }
    public ZoneWriteResult RemoveAltar(EntityId altar)
    { if (!AltarClasses.Available) return ZoneWriteResult.Said(false, TextRef.Of("zones.write.altars_unavailable")); return WriteAltar(() => AltarClasses.Remove(altar), TextRef.Of("zones.write.altar_restored")); }
    internal static ZoneWriteResult WriteZone(Func<RuleZoneResult> write, TextRef success)
    {
        try
        {
            var r = write();
            return ZoneWriteResult.Said(r.Ok, r.Status switch
            {
                RuleZoneStatus.Ok => success,
                RuleZoneStatus.NotFound => TextRef.Of("zones.gone"),
                RuleZoneStatus.RuleUnavailable => TextRef.Of("zones.rule_unavailable"),
                RuleZoneStatus.NoAltar => TextRef.Of("zones.altar_gone"),
                RuleZoneStatus.TooMany => TextRef.Of("zones.write.too_many"),
                _ => TextRef.Of("zones.write.zone_failed"),
            });
        }
        catch (ArgumentException) { return ZoneWriteResult.Said(false, TextRef.Of("zones.write.zone_invalid")); }
    }
    internal static ZoneWriteResult WriteAltar(Func<AltarClassResult> write, TextRef success)
    {
        try
        {
            var r = write();
            return ZoneWriteResult.Said(r.Ok, r.Status switch
            {
                AltarClassStatus.Ok => success,
                AltarClassStatus.NotFound => TextRef.Of("zones.write.altar_not_found"),
                AltarClassStatus.NotAnAltar => TextRef.Of("zones.write.not_an_altar"),
                AltarClassStatus.PartUnavailable => TextRef.Of("zones.write.altar_part_unavailable"),
                _ => TextRef.Of("zones.write.altar_failed"),
            });
        }
        catch (ArgumentException) { return ZoneWriteResult.Said(false, TextRef.Of("zones.write.altar_invalid")); }
    }
    public async Task<ZoneWriteResult> Jump(EntityId player, WorldPosition position)
    {
        // The middle of a zone can be in the air or under the ground: land on the ground there, as a jump to a chest does.
        // The game looks about 10 m up and down; without ground there the player stands exactly in the middle.
        var r = await Teleport.To(player, position, new TeleportOptions { FindGround = true });
        return JumpAnswer(r.Moved, r.Flags);
    }
    internal static ZoneWriteResult JumpAnswer(bool moved, TeleportFlags flags) => ZoneWriteResult.Said(moved,
        !moved ? TextRef.Of("zones.jump.failed") : (flags & TeleportFlags.RawTarget) != 0 ? TextRef.Of("zones.jump.no_ground") : TextRef.Of("zones.jump.done"));
    internal static ZoneEntry Map(RuleZoneInfo z) => new(z.Key, z.Owner, z.Zone, z.Order, z.Active, z.Enforced,
        !z.Active ? ZoneReasons.Inactive : (z.Zone.Rules & ~z.Enforced) != 0 ? ZoneReasons.Waiting : "",
        z.Min, z.Max, z.Volume);
}
