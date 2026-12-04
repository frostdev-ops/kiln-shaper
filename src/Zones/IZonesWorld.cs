using System.Numerics;
using Kiln;

namespace KilnShaper.Zones;

/// <summary>A rule zone snapshot. The geometry is resolved on the server, including an altar's current build area.</summary>
public sealed record ZoneEntry(string Key, string Owner, RuleZone Zone, long Order, bool Active, ZoneRules Enforced,
    string Reason, WorldPosition Min, WorldPosition Max, double Volume)
{
    public string DisplayName => string.IsNullOrWhiteSpace(Zone.Name) ? Key : Zone.Name;
}

public sealed record ZoneWriteResult(bool Ok, string Text);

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
    { if (!RuleZones.Available) return new(false, "Zones aren't available here."); return WriteZone(() => RuleZones.Set(key, zone), "Zone saved."); }
    public ZoneWriteResult Remove(string key)
    { if (!RuleZones.Available) return new(false, "Zones aren't available here."); return WriteZone(() => RuleZones.Remove(key), "Zone removed."); }
    public ZoneWriteResult SetAltar(EntityId altar, AltarClass value)
    { if (!AltarClasses.Available) return new(false, "Architect altars aren't available here."); return WriteAltar(() => AltarClasses.Set(altar, value), "Altar saved."); }
    public ZoneWriteResult RemoveAltar(EntityId altar)
    { if (!AltarClasses.Available) return new(false, "Architect altars aren't available here."); return WriteAltar(() => AltarClasses.Remove(altar), "Altar restored."); }
    internal static ZoneWriteResult WriteZone(Func<RuleZoneResult> write, string success)
    {
        try
        {
            var r = write();
            return new(r.Ok, r.Status switch
            {
                RuleZoneStatus.Ok => success,
                RuleZoneStatus.NotFound => "That zone is gone. Refresh the zone list.",
                RuleZoneStatus.RuleUnavailable => "One of those rules isn't available in this world yet.",
                RuleZoneStatus.NoAltar => "That zone's Flame Altar is no longer here.",
                RuleZoneStatus.TooMany => "This world has no room for another zone. Remove an unused zone first.",
                _ => "The zone couldn't be changed. Try again shortly.",
            });
        }
        catch (ArgumentException) { return new(false, "Those zone choices couldn't be saved. Check the area and switches, then preview again."); }
    }
    internal static ZoneWriteResult WriteAltar(Func<AltarClassResult> write, string success)
    {
        try
        {
            var r = write();
            return new(r.Ok, r.Status switch
            {
                AltarClassStatus.Ok => success,
                AltarClassStatus.NotFound => "That altar has no special settings to restore.",
                AltarClassStatus.NotAnAltar => "That Flame Altar is no longer here. Aim at it again.",
                AltarClassStatus.PartUnavailable => "One of those altar choices isn't available here, or there is no room to leave another altar out of the count.",
                _ => "The altar couldn't be changed. Try again shortly.",
            });
        }
        catch (ArgumentException) { return new(false, "Those altar choices couldn't be saved. Check the switches, then preview again."); }
    }
    public async Task<ZoneWriteResult> Jump(EntityId player, WorldPosition position)
    { var r = await Teleport.To(player, position); return new(r.Moved, r.Moved ? "Moved to the zone." : "You couldn't be moved there."); }
    internal static ZoneEntry Map(RuleZoneInfo z) => new(z.Key, z.Owner, z.Zone, z.Order, z.Active, z.Enforced,
        !z.Active ? "This zone isn't active right now." : (z.Zone.Rules & ~z.Enforced) != 0 ? "Some rules aren't available yet." : "",
        z.Min, z.Max, z.Volume);
}
