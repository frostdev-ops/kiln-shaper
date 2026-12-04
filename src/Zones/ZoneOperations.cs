using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Kiln;
using KilnShaper.Operations;
using KilnShaper.Panel;
using KilnShaper.Protocol;

namespace KilnShaper.Zones;

/// <summary>Policy metadata is persisted by Kiln.Rules, not a Build cell journal. The pipeline still checks its footprint.</summary>
public sealed class ZoneOperation : ShaperOperation
{
    private readonly IZonesWorld zones;
    public ZoneOperation() : this(new KilnZonesWorld()) { }
    public ZoneOperation(IZonesWorld zones) => this.zones = zones;
    public override string Id => "zone";
    public override string DisplayName => "Zone";
    public override ShaperTabs Tab => ShaperTabs.Zones;
    public override OperationTraits Traits => OperationTraits.Edits;
    public override string PermissionNode => Server.ShaperNodes.Zones;
    public override string Usage => "zone action=set|edit|remove key=<name> source=selection|altar noBuilding=on noGlider=on groups=admin;builders";
    public override bool SupportsPreview => true;

    private sealed record Plan(string Action, string Key, RuleZone Zone, ZoneEntry? Before);
    private Plan Prepare(OperationContext c)
    {
        if (!zones.Available) throw new ZoneUnavailable("Zones aren't available in this world yet.");
        string action = ZoneCommand.Action(c.Args);
        if (action is not ("set" or "edit" or "remove")) throw new ArgumentException("Choose create, edit or remove for the zone.");
        string key = c.Args.NamedOr("key", 1) ?? "";
        if (key.Equals("confirm", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("The word confirm is reserved for confirming changes. Choose another zone name.");
        if (string.IsNullOrWhiteSpace(key) || key.Length > 100 || key.Any(char.IsControl)) throw new ArgumentException("Give the zone a name of 1 to 100 letters.");
        var before = zones.Get(key);
        if (action is "edit" or "remove" && before is null) throw new ArgumentException("That zone is gone. Refresh the zone list.");
        if (action == "remove") return new(action, key, before!.Zone with { Min = before.Min, Max = before.Max }, before);
        string source = c.Args.GetString("source", action == "edit" ? "existing" : "selection");
        var geometry = source switch
        {
            "existing" when before is not null => Resolve(before.Zone),
            "selection" => c.Selection is { } s ? ZoneGeometry.FromSelection(s, c.World) : throw new ArgumentException("Select a box, a ball or a round column first."),
            "altar" => ZoneGeometry.FromAltar(zones.AimedAltar(c.Caller.Player) ?? throw new ArgumentException("Aim at a nearby Flame Altar first.")),
            _ => throw new ArgumentException("Choose the selection or the aimed Flame Altar for the zone."),
        };
        var basis = action == "edit" ? before!.Zone : new RuleZone();
        var rules = ZoneArguments.Rules(c.Args, basis.Rules);
        if ((rules & ~zones.AvailableRules) != 0) throw new ZoneUnavailable("One of those rules isn't available in this world yet.");
        var exempt = ZoneArguments.Exemptions(c.Args, basis.Exempt, zones.Groups);
        var fallback = ZoneArguments.Fallback(c.Args, basis.RespawnFallback);
        string name = c.Args.GetString("name", string.IsNullOrEmpty(basis.Name) ? key : basis.Name);
        if (name.Length > 100 || name.Any(char.IsControl)) throw new ArgumentException("Keep the zone's name to 100 letters on one line.");
        var zone = basis with
        {
            Shape = geometry.Shape, Center = geometry.Center, Radius = geometry.Radius, Min = geometry.Min, Max = geometry.Max,
            Altar = geometry.Altar, Name = name, Rules = rules, Exempt = exempt, RespawnFallback = fallback,
            Persistent = action == "edit" && !c.Args.Has("persistent") ? basis.Persistent : ZoneArguments.Switch(c.Args, "persistent", true),
        };
        return new(action, key, zone, before);
    }
    private RuleZone Resolve(RuleZone zone)
    {
        if (zone.Altar.IsNone) return zone;
        var live = ZoneGeometry.FromAltar(zones.Base(zone.Altar) ?? throw new ArgumentException("That zone's Flame Altar is no longer here."));
        return zone with { Min = live.Min, Max = live.Max, Center = live.Center };
    }
    public override OperationFootprint Footprint(OperationContext c, out OperationOutcome? refusal)
    {
        try
        {
            var p = Prepare(c); var (min, max) = ZoneGeometry.Bounds(p.Zone);
            if (p.Before is { } old)
            { min = new(Math.Min(min.X, old.Min.X), Math.Min(min.Y, old.Min.Y), Math.Min(min.Z, old.Min.Z)); max = new(Math.Max(max.X, old.Max.X), Math.Max(max.Y, old.Max.Y), Math.Max(max.Z, old.Max.Z)); }
            var box = ZoneGeometry.Footprint(min, max, c.World);
            // Only newly selected geometry spends the selection-cell allowance. Policies on a live altar, edits in
            // place, and removal are metadata; they still keep the full box for K12 and base permission checks.
            bool selected = p.Action != "remove" && c.Args.GetString("source", p.Action == "edit" ? "existing" : "selection") == "selection";
            refusal = null; return new(box, selected ? c.Selection!.Bounds.Count : 0);
        }
        catch (ArgumentException e) { refusal = OperationOutcome.Refused(RefusalCode.BadArguments, e.Message); }
        catch (ZoneUnavailable e) { refusal = OperationOutcome.Refused(RefusalCode.Unavailable, e.Message); }
        return OperationFootprint.None;
    }
    public override Task<OperationOutcome> RunAsync(OperationContext c)
    {
        try
        {
            var p = Prepare(c);
            string fingerprint = ZoneConfirmation.Fingerprint(new { p.Action, p.Key, Zone = ZoneConfirmation.Policy(p.Zone),
                Before = p.Before is { } old ? new { old.Owner, Zone = ZoneConfirmation.Policy(old.Zone) } : null });
            if (!c.PreviewOnly && c.Caller.FromCommand && !ZoneCommand.Confirmed(c))
            {
                var (min, max) = ZoneGeometry.Bounds(p.Zone);
                string area = FormattableString.Invariant($"{max.X - min.X:0.#} × {max.Y - min.Y:0.#} × {max.Z - min.Z:0.#} m");
                string action = p.Action == "remove" ? "removes" : p.Action == "edit" ? "changes" : "creates";
                string target = p.Zone.Altar.IsNone ? p.Zone.Name : ZoneArguments.AltarLabel(p.Zone.Center, c);
                return Done($"This {action} {target} ({ZonesText.Rules(p.Zone.Rules)}, {area}). It can't be undone. To do it: {ZoneCommand.ConfirmationLine(c)}");
            }
            if (c.PreviewOnly)
            {
                var data = ZoneGeometry.Marker(p.Zone, c.World).Set("key", p.Key).Set("name", p.Zone.Altar.IsNone ? p.Zone.Name : ZoneArguments.AltarLabel(p.Zone.Center, c))
                    .Set(ShaperPreviewKeys.Token, ZoneConfirmation.Issue(c, fingerprint));
                return Done(p.Action == "remove" ? "Remove this zone? Press Enter to confirm. Nothing has changed yet." : "Zone preview. Press Enter to save it.", data);
            }
            if (!ZoneConfirmation.Accept(c, fingerprint, p.Action == "remove" && !ZoneCommand.Confirmed(c))) return No(RefusalCode.BadArguments, "That preview is missing or has changed. Preview the zone again before applying it.");
            c.Cancel.ThrowIfCancellationRequested();
            var r = p.Action == "remove" ? zones.Remove(p.Key) : zones.Set(p.Key, p.Zone);
            if (r.Ok) ZoneConfirmation.Consume(c);
            return r.Ok ? Done(p.Action == "remove" ? "Zone removed. This can't be undone." : "Zone saved. Edit or remove it to change it again.", new ShaperArgs().Set("key", p.Key)) : No(RefusalCode.WorldRefused, r.Text);
        }
        catch (ArgumentException e) { return No(RefusalCode.BadArguments, e.Message); }
        catch (ZoneUnavailable e) { return No(RefusalCode.Unavailable, e.Message); }
    }
}

public sealed class ArchitectAltarOperation : ShaperOperation
{
    private readonly IZonesWorld zones;
    private readonly IAltarRoomSource? room;
    public ArchitectAltarOperation() : this(new KilnZonesWorld()) { }
    public ArchitectAltarOperation(IZonesWorld zones, IAltarRoomSource? room = null) { this.zones = zones; this.room = room ?? zones as IAltarRoomSource; }
    public override string Id => "altar";
    public override string DisplayName => "Architect altar";
    public override ShaperTabs Tab => ShaperTabs.Zones;
    public override OperationTraits Traits => OperationTraits.Edits;
    public override string PermissionNode => Server.ShaperNodes.Zones;
    public override string Usage => "altar uncounted=on hidden=on noTeleport=on (aim at a Flame Altar)";
    public override bool SupportsPreview => true;
    private sealed record Plan(string Action, EntityId Altar, WorldPosition Center, WorldPosition Min, WorldPosition Max, AltarClass Value, AltarClass? Before);
    private Plan Prepare(OperationContext c)
    {
        if (!zones.AltarsAvailable) throw new ZoneUnavailable("Architect altars aren't available in this world yet.");
        string action = ZoneCommand.Action(c.Args);
        if (action is not ("set" or "remove")) throw new ArgumentException("Choose change or restore for the altar.");
        var b = zones.AimedAltar(c.Caller.Player) ?? throw new ArgumentException("Aim at a nearby Flame Altar first.");
        var geometry = ZoneGeometry.FromAltar(b); var before = zones.ClassOf(b.Altar); var basis = before ?? new AltarClass();
        var cls = basis with { Uncounted = ZoneArguments.Switch(c.Args, "uncounted", basis.Uncounted),
            Hidden = ZoneArguments.Switch(c.Args, "hidden", basis.Hidden), NoTeleport = ZoneArguments.Switch(c.Args, "noTeleport", basis.NoTeleport),
            Exempt = ZoneArguments.Exemptions(c.Args, basis.Exempt, zones.Groups) };
        if (action != "remove")
        {
            if (cls.Hidden && !zones.HiddenAvailable) throw new ZoneUnavailable("Hiding Flame Altars isn't available in this world yet.");
            if (cls.Uncounted && !zones.UncountedAvailable) throw new ZoneUnavailable("Leaving Flame Altars out of the count isn't available in this world yet.");
        }
        return new(action, b.Altar, b.Center, geometry.Min, geometry.Max, cls, before);
    }
    public override OperationFootprint Footprint(OperationContext c, out OperationOutcome? refusal)
    {
        try { var p = Prepare(c); var box = ZoneGeometry.Footprint(p.Min, p.Max, c.World); refusal = null; return new(box, 0); }
        catch (ArgumentException e) { refusal = OperationOutcome.Refused(RefusalCode.BadArguments, e.Message); }
        catch (ZoneUnavailable e) { refusal = OperationOutcome.Refused(RefusalCode.Unavailable, e.Message); }
        return OperationFootprint.None;
    }
    public override Task<OperationOutcome> RunAsync(OperationContext c)
    {
        try
        {
            var p = Prepare(c); string fingerprint = ZoneConfirmation.Fingerprint(new { p.Action, p.Altar, p.Center, p.Value, p.Before });
            if (!c.PreviewOnly && c.Caller.FromCommand && !ZoneCommand.Confirmed(c))
            {
                string choices = p.Action == "remove" ? "restore its normal choices" : string.Join(", ", new[]
                {
                    p.Value.Uncounted ? "leave it out of the base count" : "count it as a base",
                    p.Value.Hidden ? "hide it from other players" : "show it to other players",
                    p.Value.NoTeleport ? "stop fast travel to it" : "allow fast travel to it",
                });
                return Done($"This changes {ZoneArguments.AltarLabel(p.Center, c)}: {choices}. It can't be undone. To do it: {ZoneCommand.ConfirmationLine(c)}");
            }
            var data = new ShaperArgs().Set("altar", p.Altar.Value).Set("room", room?.RemainingRoom?.ToString(CultureInfo.InvariantCulture) ?? "unknown");
            if (c.PreviewOnly)
            {
                data.Set("preview", "point").Set("name", ZoneArguments.AltarLabel(p.Center, c)).Set("x", p.Center.X).Set("y", p.Center.Y).Set("z", p.Center.Z)
                    .Set(ShaperPreviewKeys.Token, ZoneConfirmation.Issue(c, fingerprint));
                return Done("Altar preview. Press Enter to confirm. " + ZonesText.Room(room?.RemainingRoom, room?.RoomReason), data);
            }
            if (!ZoneConfirmation.Accept(c, fingerprint, false)) return No(RefusalCode.BadArguments, "The aimed altar or its switches changed. Preview it again.");
            c.Cancel.ThrowIfCancellationRequested();
            var r = p.Action == "remove" ? zones.RemoveAltar(p.Altar) : zones.SetAltar(p.Altar, p.Value);
            if (r.Ok) ZoneConfirmation.Consume(c);
            return r.Ok ? Done("Altar saved. " + ZonesText.Room(room?.RemainingRoom, room?.RoomReason), data) : No(RefusalCode.WorldRefused, r.Text);
        }
        catch (ArgumentException e) { return No(RefusalCode.BadArguments, e.Message); }
        catch (ZoneUnavailable e) { return No(RefusalCode.Unavailable, e.Message); }
    }
}

public sealed class ZoneJumpOperation : ShaperOperation
{
    private readonly IZonesWorld zones;
    public ZoneJumpOperation() : this(new KilnZonesWorld()) { }
    public ZoneJumpOperation(IZonesWorld zones) => this.zones = zones;
    public override string Id => "zone.jump";
    public override string DisplayName => "Jump to zone";
    public override ShaperTabs Tab => ShaperTabs.Zones;
    public override OperationTraits Traits => OperationTraits.None;
    public override string PermissionNode => Server.ShaperNodes.Zones;
    public override string Usage => "zone.jump key=<zone name>";
    public override async Task<OperationOutcome> RunAsync(OperationContext c)
    {
        if (c.PreviewOnly) return OperationOutcome.Refused(RefusalCode.NoPreview, "Jump has no preview. Nothing was changed.");
        if (!zones.Available) return OperationOutcome.Refused(RefusalCode.Unavailable, "Zones aren't available in this world yet.");
        if (zones.Get(c.Args.NamedOr("key", 0) ?? "") is not { Active: true } z) return OperationOutcome.Refused(RefusalCode.BadArguments, "That zone isn't here. Refresh the list.");
        c.Cancel.ThrowIfCancellationRequested();
        var r = await zones.Jump(c.Caller.Player, ZoneGeometry.Mid(z.Min, z.Max));
        return r.Ok ? OperationOutcome.Done(r.Text) : OperationOutcome.Refused(RefusalCode.WorldRefused, r.Text);
    }
}

internal sealed class ZoneUnavailable(string text) : Exception(text);
internal static class ZoneArguments
{
    public static string AltarLabel(WorldPosition p, OperationContext c)
    {
        string label = FormattableString.Invariant($"Flame Altar at {p.X:0.#}, {p.Y:0.#}, {p.Z:0.#}");
        return c.Services?.Players.TryGetPosition(c.Caller.Player, out var player) == true
            ? label + FormattableString.Invariant($" ({player.DistanceTo(p):0} m away)") : label;
    }
    public static bool Switch(ShaperArgs a, string key, bool fallback) => (a.Get(key) ?? a.Get(key.ToLowerInvariant()))?.ToLowerInvariant() switch
    { null => fallback, "1" or "true" or "on" or "yes" => true, "0" or "false" or "off" or "no" => false, _ => throw new ArgumentException("Choose on or off for that switch.") };
    public static ZoneRules Rules(ShaperArgs a, ZoneRules basis)
    {
        foreach (var (key, bit) in new[] { ("noBuilding", ZoneRules.NoBuilding), ("noTerraforming", ZoneRules.NoTerraforming),
            ("noGlider", ZoneRules.NoGlider), ("noRespawn", ZoneRules.NoRespawn), ("visitorsOnly", ZoneRules.VisitorsOnly) })
            basis = Switch(a, key, (basis & bit) != 0) ? basis | bit : basis & ~bit;
        return basis;
    }
    public static RuleExemptions Exemptions(ShaperArgs a, RuleExemptions basis, IReadOnlyList<string> known)
    {
        if (!a.Has("groups")) return basis;
        string[] groups = a.GetString("groups").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (groups.Length > 64 || groups.Any(g => !known.Contains(g, StringComparer.OrdinalIgnoreCase))) throw new ArgumentException("Choose exemption groups from the server's group list.");
        return basis with { Groups = groups };
    }
    public static WorldPosition? Fallback(ShaperArgs a, WorldPosition? basis)
    {
        if (!a.Has("fallback")) return basis;
        var s = a.GetString("fallback"); if (s.Length == 0 || s == "none") return null;
        var p = s.Split(',', StringSplitOptions.TrimEntries);
        if (p.Length != 3 || !Number(p[0], out double x) || !Number(p[1], out double y) || !Number(p[2], out double z)) throw new ArgumentException("The fallback needs three positions in metres: x,y,z.");
        return new(x, y, z);
    }
    private static bool Number(string s, out double v) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && double.IsFinite(v) && Math.Abs(v) < 1e9;
}

internal static class ZoneCommand
{
    internal static string Action(ShaperArgs args)
    {
        string word = (args.NamedOr("action", 0) ?? "set").ToLowerInvariant();
        return word == "confirm" ? "set" : word;
    }
    internal static bool Confirmed(OperationContext c) => c.Caller.FromCommand && c.Args.Items.Any(p => p.Key.StartsWith('#') && p.Value.Equals("confirm", StringComparison.OrdinalIgnoreCase));
    internal static string ConfirmationLine(OperationContext c)
    {
        // Quote user-chosen names rather than turning them into extra command words. The command parser supplies the
        // same validated arguments on the second request; it resolves the current live target again, by design.
        static string Quote(string text) => text.Any(char.IsWhiteSpace) || text.Contains('"') || text.Contains('\\') ? JsonSerializer.Serialize(text) : text;
        var words = c.Args.Items.Where(p => p.Key != ShaperPreviewKeys.Token && !(p.Key.StartsWith('#') && p.Value.Equals("confirm", StringComparison.OrdinalIgnoreCase)))
            .Select(p => p.Key.StartsWith('#') ? Quote(p.Value) : Quote(p.Key + "=" + p.Value));
        return "/sh " + c.Request.Op + " " + string.Join(' ', words) + " confirm";
    }
}

internal static class ZoneConfirmation
{
    private const string StateKey = "zones.confirmation";
    private sealed record Confirmation(string Token, string Operation, string Fingerprint, long Until);
    // An altar determines its own live area. Installation status and that changing area are not policy edits.
    internal static RuleZone Policy(RuleZone zone) => zone.Altar.IsNone ? zone : zone with
    { Shape = ZoneShape.Box, Min = default, Max = default, Center = default, Radius = 16 };
    internal static string Fingerprint<T>(T value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value))));
    internal static string Issue(OperationContext c, string fingerprint)
    {
        string token = Guid.NewGuid().ToString("N");
        c.State.Extra[StateKey] = new Confirmation(token, c.Request.Op, fingerprint, Environment.TickCount64 + 120_000);
        return token;
    }
    internal static bool Accept(OperationContext c, string fingerprint, bool required)
    {
        string? token = c.Args.Get(ShaperPreviewKeys.Token);
        if (token is null) return !required;
        return c.State.Extra.TryGetValue(StateKey, out var value) && value is Confirmation p && p.Token == token &&
            p.Operation == c.Request.Op && p.Fingerprint == fingerprint && Environment.TickCount64 <= p.Until;
    }
    internal static void Consume(OperationContext c) => c.State.Extra.Remove(StateKey);
}
