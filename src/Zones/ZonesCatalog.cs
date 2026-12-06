using System.Text;
using System.Text.Json;
using Kiln;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Server;

namespace KilnShaper.Zones;

public sealed record ZonesCatalogPage(int Page, bool More, IReadOnlyList<ZoneEntry> Zones, IReadOnlyList<string> Groups,
    ZoneRules AvailableRules, int? Room, string Note, string? RoomReason = null);

/// <summary>Bounded pages over the existing result bag, not an unbounded JSON result or a second editor protocol.</summary>
public static class ZonesCatalog
{
    public const int PageSize = 16;
    /// <summary>One page of the zone list; its words in <paramref name="language"/> (the asking player's; null: English).</summary>
    public static ShaperArgs Build(IZonesWorld world, int page, IAltarRoomSource? room = null, string? language = null)
    {
        var all = world.Available ? world.All : [];
        var groups = world.Groups;
        page = Math.Clamp(page, 0, 4095);
        var data = new ShaperArgs().Set("zones.page", page).Set("zones.more", (page + 1L) * PageSize < Math.Max(all.Count, groups.Count))
            .Set("zones.rules", (long)world.AvailableRules).Set("zones.room", (room ?? world as IAltarRoomSource)?.RemainingRoom?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "unknown");
        data.Set("zones.roomReason", (room ?? world as IAltarRoomSource)?.RoomReason ?? "");
        int i = 0, omitted = 0;
        foreach (var zone in all.Skip(page * PageSize).Take(PageSize))
        {
            string json = JsonSerializer.Serialize(zone with { Reason = ZoneReasons.In(language, zone.Reason) });
            if (Encoding.UTF8.GetByteCount(json) > ShaperProtocol.MaxText) { omitted++; continue; }
            data.Set("zones.row." + i++, json);
        }
        i = 0;
        foreach (string group in groups.Skip(page * PageSize).Take(PageSize))
        {
            if (Encoding.UTF8.GetByteCount(group) > ShaperProtocol.MaxText) { omitted++; continue; }
            data.Set("zones.group." + i++, group);
        }
        data.Set("zones.note", !world.Available ? ShaperLocale.In(language, "zones.unavailable") : omitted > 0 ? ShaperLocale.In(language, "zones.list.too_large") : "");
        return data;
    }
    public static ZonesCatalogPage Read(ShaperArgs data)
    {
        var zones = new List<ZoneEntry>(); var groups = new List<string>();
        for (int i = 0; i < PageSize; i++)
        {
            if (data.Get("zones.row." + i) is { } json)
            {
                var z = JsonSerializer.Deserialize<ZoneEntry>(json) ?? throw new InvalidDataException("Empty zone row.");
                if (!Valid(z.Min) || !Valid(z.Max) || !Valid(z.Zone.Center) || !double.IsFinite(z.Volume) || z.Volume < 0 ||
                    !double.IsFinite(z.Zone.Radius) || z.Zone.Radius <= 0 || !Enum.IsDefined(z.Zone.Shape)) throw new InvalidDataException("Invalid zone geometry.");
                zones.Add(z);
            }
            if (data.Get("zones.group." + i) is { } group) groups.Add(group);
        }
        int? room = data.Get("zones.room") is { } s && int.TryParse(s, out int n) && n >= 0 ? n : null;
        return new(data.GetInt("zones.page"), data.GetBool("zones.more"), zones, groups,
            (ZoneRules)data.GetLong("zones.rules"), room, data.GetString("zones.note"), data.Get("zones.roomReason"));
    }
    private static bool Valid(WorldPosition p) => double.IsFinite(p.X) && double.IsFinite(p.Y) && double.IsFinite(p.Z) &&
        Math.Abs(p.X) <= 1e9 && Math.Abs(p.Y) <= 1e9 && Math.Abs(p.Z) <= 1e9;
}

public sealed class ZonesListOperation : ShaperOperation
{
    private readonly IZonesWorld zones;
    public ZonesListOperation() : this(new KilnZonesWorld()) { }
    public ZonesListOperation(IZonesWorld zones) => this.zones = zones;
    public override string Id => "zone.list";
    public override string DisplayName => "Zone list";
    public override ShaperTabs Tab => ShaperTabs.Zones;
    public override OperationTraits Traits => OperationTraits.Read;
    public override string PermissionNode => ShaperNodes.Zones;
    public override string Usage => "zone.list page=<page>";
    public override Task<OperationOutcome> RunAsync(OperationContext c) =>
        Done(ShaperLocale.In(c.Language, "zones.list.done", ZonesText.OverlapIn(c.Language)), ZonesCatalog.Build(zones, c.Args.GetInt("page"), language: c.Language));
}

/// <summary>For the visual 'use where I'm standing' fallback button. The server supplies metres, never screen coordinates.</summary>
public sealed class ZonesPositionOperation : ShaperOperation
{
    public override string Id => "zone.position";
    public override string DisplayName => "Respawn fallback point";
    public override ShaperTabs Tab => ShaperTabs.Zones;
    public override OperationTraits Traits => OperationTraits.Read;
    public override string PermissionNode => ShaperNodes.Zones;
    public override string Usage => "zone.position";
    public override Task<OperationOutcome> RunAsync(OperationContext c) => c.Services?.Players.TryGetPosition(c.Caller.Player, out var p) == true
        ? Done(ShaperLocale.In(c.Language, "zones.fallback_chosen"), new ShaperArgs().Set("zones.fallback", FormattableString.Invariant($"{p.X:R},{p.Y:R},{p.Z:R}")))
        : No(RefusalCode.Unavailable, ShaperLocale.In(c.Language, "zones.no_position"));
}

/// <summary>Why a zone isn't doing all it says (<see cref="ZoneEntry.Reason"/>): Shaper's own two reasons, in English as the
/// adapter keeps them and in a player's language for the zone list.</summary>
public static class ZoneReasons
{
    /// <summary>The zone isn't active.</summary>
    public static string Inactive => ShaperLocale.In(ShaperLocale.English, "zones.reason.inactive");

    /// <summary>Some of its rules aren't installed yet.</summary>
    public static string Waiting => ShaperLocale.In(ShaperLocale.English, "zones.reason.waiting");

    /// <summary><paramref name="reason"/> in <paramref name="language"/> when it is one of Shaper's own, else as it is.</summary>
    public static string In(string? language, string reason) =>
        reason.Length == 0 ? reason
        : reason == Inactive ? ShaperLocale.In(language, "zones.reason.inactive")
        : reason == Waiting ? ShaperLocale.In(language, "zones.reason.waiting")
        : reason;
}
