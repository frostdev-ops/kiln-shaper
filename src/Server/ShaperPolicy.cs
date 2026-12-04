using Kiln;
using KilnShaper.Protocol;

namespace KilnShaper.Server;

/// <summary>Kiln Shaper's permission nodes (SPEC §8). Every node defaults to admin: the host and Kiln admins always have
/// them, other players get them through permissions.json.</summary>
public static class ShaperNodes
{
    /// <summary>Use Shaper at all.</summary>
    public const string Use = "shaper.use";
    /// <summary>Edit inside bases the player may build in (admins: any base).</summary>
    public const string Bases = "shaper.bases";
    /// <summary>Place, move and remove props.</summary>
    public const string Props = "shaper.props";
    /// <summary>Props that give their item back when dismantled.</summary>
    public const string PropsRefund = "shaper.props.refund";
    /// <summary>Import schematics from outside the server's library.</summary>
    public const string SchematicsImport = "shaper.schematics.import";
    /// <summary>Share blueprints on Crucible with Crucible codes.</summary>
    public const string Share = "shaper.share";
    /// <summary>Loot chests.</summary>
    public const string Chests = "shaper.chests";
    /// <summary>Architect zones.</summary>
    public const string Zones = "shaper.zones";
    /// <summary>Tool and block tuning.</summary>
    public const string Tuning = "shaper.tuning";
    /// <summary>Add water: <c>//set water</c>, <c>//fill water</c> (Kiln.Water). <c>shaper.water.*</c> grants both water nodes.</summary>
    public const string WaterFill = WaterOps.WaterIds.FillNode;
    /// <summary>Take water away: <c>//drain</c> (Kiln.Water).</summary>
    public const string WaterDrain = WaterOps.WaterIds.DrainNode;
    /// <summary>Everything: any base, "include protected", the admin limits group.</summary>
    public const string Admin = "shaper.admin";

    /// <summary>Every node with its description, for registration.</summary>
    public static IReadOnlyList<(string Node, string Description)> All { get; } =
    [
        (Use, "use Kiln Shaper"),
        (Bases, "edit inside bases the player may build in"),
        (Props, "place, move and remove props with Kiln Shaper"),
        (PropsRefund, "props placed with Kiln Shaper give their item back when dismantled"),
        (SchematicsImport, "import blueprints into the server"),
        (Share, "share blueprints on Crucible with Crucible codes"),
        (Chests, "set up loot chests"),
        (Zones, "set up Architect zones"),
        (Tuning, "change tool and block tuning"),
        (WaterFill, "add water with Kiln Shaper (//set water, //fill water)"),
        (WaterDrain, "drain water with Kiln Shaper (//drain)"),
        (Admin, "Kiln Shaper admin: any base, protected objects, the admin limits"),
    ];
}

/// <summary>Answers permission questions; the server's implementation reads Kiln.Permissions, tests a fake.</summary>
public interface IPermissionSource
{
    /// <summary>Whether the player has the node.</summary>
    bool Has(EntityId player, string node);

    /// <summary>The player's permission groups (permissions.json), most specific first.</summary>
    IReadOnlyList<string> GroupsOf(EntityId player);
}

/// <summary><see cref="IPermissionSource"/> on Kiln.Permissions.</summary>
[ServerOnly]
internal sealed class KilnPermissionSource : IPermissionSource
{
    public bool Has(EntityId player, string node) => Permissions.Has(player, node);

    public IReadOnlyList<string> GroupsOf(EntityId player) =>
        Players.Available && Players.Find(player) is { } p ? Permissions.GroupsOf(PermissionSubject.ForPlayer(p)) : [];
}

/// <summary>Decides a player's <see cref="ShaperGrant"/> from their permission nodes and the server's limit groups.</summary>
public sealed class ShaperPolicy(IPermissionSource permissions, Func<ShaperServerSettings> settings)
{
    /// <summary>The permission source.</summary>
    public IPermissionSource Permissions { get; } = permissions;

    /// <summary>The current settings.</summary>
    public ShaperServerSettings Settings => settings();

    /// <summary>The player's limits: admin for <c>shaper.admin</c>, else the tier the first of their permission groups
    /// listed in the settings' <c>groups</c> gets, else builder.</summary>
    public ShaperGroupLimits GroupFor(EntityId player)
    {
        var s = Settings;
        if (Permissions.Has(player, ShaperNodes.Admin)) return s.Find("admin")!;
        foreach (var g in Permissions.GroupsOf(player))
            if (s.TierOf(g) is { } tier && s.Find(tier) is { } match) return match;
        return s.Find("builder")!;
    }

    /// <summary>What the player may do.</summary>
    public ShaperGrant GrantFor(EntityId player)
    {
        var s = Settings;
        bool admin = Permissions.Has(player, ShaperNodes.Admin);
        bool use = admin || Permissions.Has(player, ShaperNodes.Use);
        if (!use)
            return ShaperGrant.None with { Text = "You can't use Kiln Shaper on this server. Ask an admin for access." };
        var g = GroupFor(player);
        var tabs = admin ? ShaperTabs.All : g.TabFlags();
        // A tab whose own node the player lacks is not theirs either.
        if (!admin)
        {
            if (!Permissions.Has(player, ShaperNodes.Chests)) tabs &= ~ShaperTabs.Chests;
            if (!Permissions.Has(player, ShaperNodes.Zones)) tabs &= ~ShaperTabs.Zones;
            if (!Permissions.Has(player, ShaperNodes.Tuning)) tabs &= ~ShaperTabs.Tuning;
        }
        bool bases = admin || Permissions.Has(player, ShaperNodes.Bases);
        bool props = !g.NoProps && (admin || Permissions.Has(player, ShaperNodes.Props));
        bool import = !g.NoSchematicImport && (admin || Permissions.Has(player, ShaperNodes.SchematicsImport));
        bool share = admin || Permissions.Has(player, ShaperNodes.Share);
        bool ownOnly = !admin && g.OwnBasesOnly;
        string text = admin ? "You can use every part of Kiln Shaper."
            : ownOnly ? "You can use Kiln Shaper inside bases you may build in."
            : bases ? "You can use Kiln Shaper, also in bases you may build in."
            : "You can use Kiln Shaper outside bases.";
        return new ShaperGrant(true, admin, g.Name, tabs, g.MaxSelectionCells, admin ? 0 : g.OperationsPerMinute,
            admin ? 0 : g.BrushStrokesPerSecond, ownOnly, bases, props, import, share, s.TemporaryByDefault, s.HistoryEntries,
            text) { PropsRefund = admin || Permissions.Has(player, ShaperNodes.PropsRefund) };
    }
}
