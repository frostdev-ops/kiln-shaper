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
        string language = c.Language;
        if (!zones.Available) throw new ZoneUnavailable(ShaperLocale.In(language, "zones.unavailable"));
        string action = ZoneCommand.Action(c.Args);
        if (action is not ("set" or "edit" or "remove")) throw new ArgumentException(ShaperLocale.In(language, "zones.refusals.pick_action"));
        string key = c.Args.NamedOr("key", 1) ?? "";
        if (key.Equals("confirm", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException(ShaperLocale.In(language, "zones.refusals.confirm_reserved"));
        if (string.IsNullOrWhiteSpace(key) || key.Length > 100 || key.Any(char.IsControl)) throw new ArgumentException(ShaperLocale.In(language, "zones.refusals.bad_key"));
        var before = zones.Get(key);
        if (action is "edit" or "remove" && before is null) throw new ArgumentException(ShaperLocale.In(language, "zones.gone"));
        if (action == "remove") return new(action, key, before!.Zone with { Min = before.Min, Max = before.Max }, before);
        string source = c.Args.GetString("source", action == "edit" ? "existing" : "selection");
        var geometry = source switch
        {
            "existing" when before is not null => Resolve(before.Zone, language),
            "selection" => c.Selection is { } s ? ZoneGeometry.FromSelection(s, c.World, language) : throw new ArgumentException(ShaperLocale.In(language, "zones.refusals.no_selection")),
            "altar" => ZoneGeometry.FromAltar(zones.AimedAltar(c.Caller.Player) ?? throw new ArgumentException(ShaperLocale.In(language, "zones.refusals.aim_altar"))),
            _ => throw new ArgumentException(ShaperLocale.In(language, "zones.refusals.pick_source")),
        };
        var basis = action == "edit" ? before!.Zone : new RuleZone();
        var rules = ZoneArguments.Rules(c.Args, basis.Rules, language);
        if ((rules & ~zones.AvailableRules) != 0) throw new ZoneUnavailable(ShaperLocale.In(language, "zones.rule_unavailable"));
        var exempt = ZoneArguments.Exemptions(c.Args, basis.Exempt, zones.Groups, language);
        var fallback = ZoneArguments.Fallback(c.Args, basis.RespawnFallback, language);
        string name = c.Args.GetString("name", string.IsNullOrEmpty(basis.Name) ? key : basis.Name);
        if (name.Length > 100 || name.Any(char.IsControl)) throw new ArgumentException(ShaperLocale.In(language, "zones.refusals.long_name"));
        var zone = basis with
        {
            Shape = geometry.Shape, Center = geometry.Center, Radius = geometry.Radius, Min = geometry.Min, Max = geometry.Max,
            Altar = geometry.Altar, Name = name, Rules = rules, Exempt = exempt, RespawnFallback = fallback,
            Persistent = action == "edit" && !c.Args.Has("persistent") ? basis.Persistent : ZoneArguments.Switch(c.Args, "persistent", true, language),
        };
        return new(action, key, zone, before);
    }
    private RuleZone Resolve(RuleZone zone, string? language)
    {
        if (zone.Altar.IsNone) return zone;
        var live = ZoneGeometry.FromAltar(zones.Base(zone.Altar) ?? throw new ArgumentException(ShaperLocale.In(language, "zones.altar_gone")));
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
                string area = ShaperLocale.In(c.Language, "zones.area", max.X - min.X, max.Y - min.Y, max.Z - min.Z);
                string target = p.Zone.Altar.IsNone ? p.Zone.Name : ZoneArguments.AltarLabel(p.Zone.Center, c);
                string rules = ZonesText.RulesIn(c.Language, p.Zone.Rules), line = ZoneCommand.ConfirmationLine(c);
                return Done(p.Action == "remove" ? ShaperLocale.In(c.Language, "zones.confirm.remove", target, rules, area, line)
                    : p.Action == "edit" ? ShaperLocale.In(c.Language, "zones.confirm.edit", target, rules, area, line)
                    : p.Before is { } current ? ShaperLocale.In(c.Language, "zones.confirm.replace", current.DisplayName, ZonesText.RulesIn(c.Language, current.Zone.Rules), target, rules, area, line)
                    : ShaperLocale.In(c.Language, "zones.confirm.create", target, rules, area, line));
            }
            if (c.PreviewOnly)
            {
                var data = ZoneGeometry.Marker(p.Zone, c.World).Set("key", p.Key).Set("name", p.Zone.Altar.IsNone ? p.Zone.Name : ZoneArguments.AltarLabel(p.Zone.Center, c))
                    .Set(ShaperPreviewKeys.Token, ZoneConfirmation.Issue(c, fingerprint));
                return Done(p.Action == "remove" ? ShaperLocale.In(c.Language, "zones.preview_remove")
                    : p.Action == "set" && p.Before is { } replaced ? ShaperLocale.In(c.Language, "zones.preview_replace", replaced.DisplayName)
                    : ShaperLocale.In(c.Language, "zones.preview"), data);
            }
            if (!ZoneConfirmation.Accept(c, fingerprint, p.Action == "remove" && !ZoneCommand.Confirmed(c))) return No(RefusalCode.BadArguments, ShaperLocale.In(c.Language, "zones.refusals.preview_changed"));
            c.Cancel.ThrowIfCancellationRequested();
            var r = p.Action == "remove" ? zones.Remove(p.Key) : zones.Set(p.Key, p.Zone);
            if (r.Ok) ZoneConfirmation.Consume(c);
            return r.Ok ? Done(p.Action == "remove" ? ShaperLocale.In(c.Language, "zones.removed") : ShaperLocale.In(c.Language, "zones.saved_note"), new ShaperArgs().Set("key", p.Key))
                : No(RefusalCode.WorldRefused, r.TextIn(c.Language));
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
        string language = c.Language;
        if (!zones.AltarsAvailable) throw new ZoneUnavailable(ShaperLocale.In(language, "zones.altars.unavailable"));
        string action = ZoneCommand.Action(c.Args);
        if (action is not ("set" or "remove")) throw new ArgumentException(ShaperLocale.In(language, "zones.altars.pick_action"));
        var b = zones.AimedAltar(c.Caller.Player) ?? throw new ArgumentException(ShaperLocale.In(language, "zones.refusals.aim_altar"));
        var geometry = ZoneGeometry.FromAltar(b); var before = zones.ClassOf(b.Altar); var basis = before ?? new AltarClass();
        var cls = basis with { Uncounted = ZoneArguments.Switch(c.Args, "uncounted", basis.Uncounted, language),
            Hidden = ZoneArguments.Switch(c.Args, "hidden", basis.Hidden, language), NoTeleport = ZoneArguments.Switch(c.Args, "noTeleport", basis.NoTeleport, language),
            Exempt = ZoneArguments.Exemptions(c.Args, basis.Exempt, zones.Groups, language) };
        if (action != "remove")
        {
            if (cls.Hidden && !zones.HiddenAvailable) throw new ZoneUnavailable(ShaperLocale.In(language, "zones.altars.hiding_unavailable"));
            if (cls.Uncounted && !zones.UncountedAvailable) throw new ZoneUnavailable(ShaperLocale.In(language, "zones.altars.uncounted_unavailable"));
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
                string language = c.Language;
                string choices = p.Action == "remove" ? ShaperLocale.In(language, "zones.altars.choices.restore") : ShaperLocale.In(language, "zones.altars.choices.list",
                    p.Value.Uncounted ? ShaperLocale.In(language, "zones.altars.choices.uncounted") : ShaperLocale.In(language, "zones.altars.choices.counted"),
                    p.Value.Hidden ? ShaperLocale.In(language, "zones.altars.choices.hidden") : ShaperLocale.In(language, "zones.altars.choices.shown"),
                    p.Value.NoTeleport ? ShaperLocale.In(language, "zones.altars.choices.no_teleport") : ShaperLocale.In(language, "zones.altars.choices.teleport"));
                return Done(ShaperLocale.In(language, "zones.altars.confirm", ZoneArguments.AltarLabel(p.Center, c), choices, ZoneCommand.ConfirmationLine(c)));
            }
            var data = new ShaperArgs().Set("altar", p.Altar.Value).Set("room", room?.RemainingRoom?.ToString(CultureInfo.InvariantCulture) ?? "unknown");
            if (c.PreviewOnly)
            {
                data.Set("preview", "point").Set("name", ZoneArguments.AltarLabel(p.Center, c)).Set("x", p.Center.X).Set("y", p.Center.Y).Set("z", p.Center.Z)
                    .Set(ShaperPreviewKeys.Token, ZoneConfirmation.Issue(c, fingerprint));
                return Done(ShaperLocale.In(c.Language, "zones.altars.preview", ZonesText.RoomIn(c.Language, room?.RemainingRoom, room?.RoomReason)), data);
            }
            if (!ZoneConfirmation.Accept(c, fingerprint, false)) return No(RefusalCode.BadArguments, ShaperLocale.In(c.Language, "zones.altars.preview_changed"));
            c.Cancel.ThrowIfCancellationRequested();
            var r = p.Action == "remove" ? zones.RemoveAltar(p.Altar) : zones.SetAltar(p.Altar, p.Value);
            if (r.Ok) ZoneConfirmation.Consume(c);
            return r.Ok ? Done(ShaperLocale.In(c.Language, "zones.altars.saved_room", ZonesText.RoomIn(c.Language, room?.RemainingRoom, room?.RoomReason)), data)
                : No(RefusalCode.WorldRefused, r.TextIn(c.Language));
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
        if (c.PreviewOnly) return OperationOutcome.Refused(RefusalCode.NoPreview, ShaperLocale.In(c.Language, "zones.jump.no_preview"));
        if (!zones.Available) return OperationOutcome.Refused(RefusalCode.Unavailable, ShaperLocale.In(c.Language, "zones.unavailable"));
        // Kiln takes a zone's key at 1 to 100 characters and throws at any other.
        if (c.Args.NamedOr("key", 0) is not { Length: > 0 and <= 100 } key || zones.Get(key) is not { Active: true } z) return OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(c.Language, "zones.jump.missing"));
        c.Cancel.ThrowIfCancellationRequested();
        var r = await zones.Jump(c.Caller.Player, ZoneGeometry.Mid(z.Min, z.Max), z.Min.Y, z.Max.Y);
        return r.Ok ? OperationOutcome.Done(r.TextIn(c.Language)) : OperationOutcome.Refused(RefusalCode.WorldRefused, r.TextIn(c.Language));
    }
}

internal sealed class ZoneUnavailable(string text) : Exception(text);
internal static class ZoneArguments
{
    /// <summary>An altar's name for the asking player, in their language: where it is, and how far from them.</summary>
    public static string AltarLabel(WorldPosition p, OperationContext c) =>
        c.Services?.Players.TryGetPosition(c.Caller.Player, out var player) == true
            ? ShaperLocale.In(c.Language, "zones.altar_at_away", p.X, p.Y, p.Z, player.DistanceTo(p))
            : ShaperLocale.In(c.Language, "zones.altar_at", p.X, p.Y, p.Z);
    public static bool Switch(ShaperArgs a, string key, bool fallback, string? language = null) => (a.Get(key) ?? a.Get(key.ToLowerInvariant()))?.ToLowerInvariant() switch
    { null => fallback, "1" or "true" or "on" or "yes" => true, "0" or "false" or "off" or "no" => false, _ => throw new ArgumentException(ShaperLocale.In(language, "zones.refusals.on_or_off")) };
    public static ZoneRules Rules(ShaperArgs a, ZoneRules basis, string? language = null)
    {
        foreach (var (key, bit) in new[] { ("noBuilding", ZoneRules.NoBuilding), ("noTerraforming", ZoneRules.NoTerraforming),
            ("noGlider", ZoneRules.NoGlider), ("noRespawn", ZoneRules.NoRespawn), ("visitorsOnly", ZoneRules.VisitorsOnly) })
            basis = Switch(a, key, (basis & bit) != 0, language) ? basis | bit : basis & ~bit;
        return basis;
    }
    public static RuleExemptions Exemptions(ShaperArgs a, RuleExemptions basis, IReadOnlyList<string> known, string? language = null)
    {
        if (!a.Has("groups")) return basis;
        string[] groups = a.GetString("groups").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (groups.Length > 64 || groups.Any(g => !known.Contains(g, StringComparer.OrdinalIgnoreCase))) throw new ArgumentException(ShaperLocale.In(language, "zones.refusals.groups"));
        return basis with { Groups = groups };
    }
    public static WorldPosition? Fallback(ShaperArgs a, WorldPosition? basis, string? language = null)
    {
        if (!a.Has("fallback")) return basis;
        var s = a.GetString("fallback"); if (s.Length == 0 || s == "none") return null;
        var p = s.Split(',', StringSplitOptions.TrimEntries);
        if (p.Length != 3 || !Number(p[0], out double x) || !Number(p[1], out double y) || !Number(p[2], out double z)) throw new ArgumentException(ShaperLocale.In(language, "zones.refusals.fallback"));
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
