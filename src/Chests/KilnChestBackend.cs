using Kiln;
using KilnShaper.Props;
using KilnShaper.Server;

namespace KilnShaper.Chests;

/// <summary>The Kiln calls under <see cref="KilnChestBackend"/>, so its rules can be tested without a game (KILN-5).</summary>
internal interface IChestKiln
{
    bool LootAvailable { get; }
    bool LocksAvailable { get; }
    bool BuildAvailable { get; }
    bool ItemsAvailable { get; }
    bool TemplatesAvailable { get; }
    /// <summary>The same list as long as the game's items stay the same.</summary>
    IReadOnlyList<ItemInfo> Items { get; }
    IReadOnlyList<TemplateInfo> Templates { get; }
    Guid? TemplateOf(ItemId item);
    /// <summary>The loot tables other mods registered: their id ("mod:name") and their name for players.</summary>
    IEnumerable<(string Id, string DisplayName)> LootTables { get; }
    PlacedProp? Prop(EntityId entity);
    IReadOnlyList<PlacedProp> PropsBetween(WorldPosition min, WorldPosition max);
    InventoryContents? Contents(EntityId entity);
    string FamilyOf(Guid template);
    ChestLoot? Loot(EntityId chest);
    IReadOnlyList<ChestLoot> AllLoot { get; }
    LootChestStatus Set(EntityId chest, LootChestPolicy policy);
    LootChestStatus Set(EntityId chest, LootChestPolicy policy, BuildOptions history);
    LootChestStatus Clear(EntityId chest);
    LootChestStatus Clear(EntityId chest, BuildOptions history);
    EntityId Place(string template, WorldPosition at, uint usedItem, BuildOptions options);
    bool Remove(EntityId chest, BuildOptions options);
}

/// <summary>A chest's loot settings and state as Kiln has them.</summary>
internal sealed record ChestLoot(EntityId Chest, LootChestPolicy Policy, bool Active, bool Locked, int Fills);

/// <summary>The running server's. <see cref="KilnChestBackend"/> asks for what a call needs (RequiresCapability) before each one.</summary>
[ServerOnly]
internal sealed class ChestKiln : IChestKiln
{
    public static ChestKiln Instance { get; } = new();
    public bool LootAvailable => LootChests.Available;
    public bool LocksAvailable => LootChests.LocksAvailable;
    public bool BuildAvailable => Build.Available;
    public bool ItemsAvailable => Kiln.Items.Available;
    public bool TemplatesAvailable => Spawn.Available;
    public IReadOnlyList<ItemInfo> Items => Kiln.Items.All;
    public IReadOnlyList<TemplateInfo> Templates => Spawn.Templates;
    public Guid? TemplateOf(ItemId item) => Build.TemplateOf(item.Value);
    public IEnumerable<(string Id, string DisplayName)> LootTables => Blocks.Report().OrderBy(m => m.Key, StringComparer.Ordinal)
        .SelectMany(mod => mod.Value.Blocks.Where(name => Blocks.Find(name, mod.Key) is LootTableHandle)
            .Select(name => (mod.Key + ":" + name, DisplayNames.FromDebugName(name))));
    [RequiresCapability("kiln.build")]
    public PlacedProp? Prop(EntityId entity) => Build.Prop(entity);
    [RequiresCapability("kiln.build")]
    public IReadOnlyList<PlacedProp> PropsBetween(WorldPosition min, WorldPosition max) => Build.Props(min, max, PropFilter.All);
    [RequiresCapability("kiln.items")]
    public InventoryContents? Contents(EntityId entity) => Kiln.Items.Read(entity);
    public string FamilyOf(Guid template) => Spawn.Template(template)?.Family ?? "";
    [RequiresCapability("world.loot_chests")]
    public ChestLoot? Loot(EntityId chest) => LootChests.Get(chest) is { } info ? Map(info) : null;
    [RequiresCapability("world.loot_chests")]
    public IReadOnlyList<ChestLoot> AllLoot => LootChests.All.Select(Map).ToArray();
    private static ChestLoot Map(LootChestInfo info) => new(info.Chest, info.Policy, info.Active, info.Locked, info.Fills);
    [RequiresCapability("world.loot_chests")]
    public LootChestStatus Set(EntityId chest, LootChestPolicy policy) => LootChests.Set(chest, policy).Status;
    [RequiresCapability("world.loot_chests")]
    public LootChestStatus Set(EntityId chest, LootChestPolicy policy, BuildOptions history) => LootChests.SetPolicy(chest, policy, history).Status;
    [RequiresCapability("world.loot_chests")]
    public LootChestStatus Clear(EntityId chest) => LootChests.Clear(chest).Status;
    [RequiresCapability("world.loot_chests")]
    public LootChestStatus Clear(EntityId chest, BuildOptions history) => LootChests.ClearPolicy(chest, history).Status;
    [RequiresCapability("kiln.build")]
    public EntityId Place(string template, WorldPosition at, uint usedItem, BuildOptions options) =>
        Build.PlaceProp(template, at, itemId: usedItem, options: options);
    [RequiresCapability("kiln.build")]
    public bool Remove(EntityId chest, BuildOptions options) => Build.RemoveProp(chest, options);
}

/// <summary>Game-side adapter. It owns no side file: K7 stores policies with each chest in WorldData.</summary>
[ServerOnly]
internal sealed class KilnChestBackend : IChestBackend
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ShaperServices, KilnChestBackend> shared = new();
    private readonly Func<ShaperServerSettings>? settings;
    private readonly IChestKiln kiln;
    private readonly ContentCache<ChestCatalog> choices = new();

    /// <summary>PERF-15: one backend, and so one list of choices, for every chest operation of a server.</summary>
    public static KilnChestBackend For(ShaperServices services) => shared.GetValue(services, s => new KilnChestBackend(() => s.Settings));

    /// <summary>The server stops: the next one makes its own list of choices.</summary>
    internal void Reset() => choices.Reset();

    public KilnChestBackend(Func<ShaperServerSettings>? settings = null, IChestKiln? kiln = null)
    {
        this.settings = settings;
        this.kiln = kiln ?? ChestKiln.Instance;
        // K7 starts the save service here, on mod load, even before somebody opens the Chests tab.
        _ = this.kiln.LootAvailable;
    }

    public bool Available => kiln.LootAvailable && kiln.BuildAvailable && kiln.ItemsAvailable;
    public bool LocksAvailable => kiln.LocksAvailable;

    /// <summary>What a chest can look like, hold and ask for. The game's own part is made once and kept until the items or
    /// the server's protected objects change (PERF-15: every page and search asks for it); other mods' loot tables are read
    /// each time, as a mod can be loaded again at any time.</summary>
    public ChestCatalog Catalog
    {
        get
        {
            if (!kiln.BuildAvailable || !kiln.ItemsAvailable) return new([], [], []);
            var items = kiln.Items;
            var unsafeProps = settings?.Invoke().UnsafeProps ?? [];
            var game = choices.Get(items, [.. unsafeProps], () => Make(items, unsafeProps), whole: c => c.Looks.Count > 0);
            return game with { Loot = [.. game.Loot, .. kiln.LootTables.Select(t => new ChestLootChoice(t.Id, t.DisplayName, default, Table: t.Id))] };
        }
    }

    private ChestCatalog Make(IReadOnlyList<ItemInfo> items, IReadOnlyCollection<string> unsafeProps)
    {
        var icons = new Dictionary<Guid, ItemId>();
        foreach (var item in items.Where(i => ChestName(i.Name)))
            if (kiln.TemplateOf(item.Id) is { } template) icons.TryAdd(template, item.Id);
        var looks = kiln.TemplatesAvailable ? kiln.Templates.Where(t => t.Kind == TemplateKind.Prop && t.LoadedByGame &&
            t.NeverSaved != true && !t.Expires && ChestName(t.Name) &&
            !unsafeProps.Any(s => string.Equals(s, t.Name, StringComparison.OrdinalIgnoreCase) || string.Equals(s, t.Id.ToString("D"), StringComparison.OrdinalIgnoreCase)))
            .Select(t => new ChestLook(t.Id.ToString("D"), t.DisplayName, icons.GetValueOrDefault(t.Id), t.Id.ToString("D")))
            .OrderBy(t => t.DisplayName, StringComparer.OrdinalIgnoreCase).ToArray() : [];
        var loot = new List<ChestLootChoice>();
        // These are Shaper policy, not a new Kiln mechanism. Resolve against the running item catalog: no baked game ids.
        // Their names here are English; the picker says them in the asking player's language (ChestPresets.NameIn).
        AddPreset("supplies", ShaperLocale.In(ShaperLocale.English, "chests.presets.supplies"), ItemCategory.Materials, false, 2, 8);
        AddPreset("provisions", ShaperLocale.In(ShaperLocale.English, "chests.presets.provisions"), ItemCategory.Consumables, false, 1, 3);
        AddPreset("weapons", ShaperLocale.In(ShaperLocale.English, "chests.presets.weapons"), ItemCategory.Weapons, true, 1, 1);
        AddPreset("equipment", ShaperLocale.In(ShaperLocale.English, "chests.presets.equipment"), ItemCategory.Equipment, true, 1, 1);
        return new(looks, loot, items.Select(i => new ChestItemChoice(i.Id, i.DisplayName)).ToArray());

        void AddPreset(string id, string label, ItemCategory category, bool gear, int min, int max)
        {
            var candidates = items.Where(i => i.Category == category && i.IsGear == gear && !i.IsBlueprint)
                .OrderBy(i => i.Name, StringComparer.Ordinal).Take(256).ToArray();
            if (candidates.Length == 0) return;
            loot.Add(new(id, label, candidates[0].Id, Entries: candidates.Select(i => new LootChestEntry
            { Item = i.Id, CountMin = min, CountMax = max }).ToArray(), Rolls: 4, Pick: LootPick.One));
        }
    }

    internal static bool ChestName(string name) => name.Contains("Storage", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("Chest", StringComparison.OrdinalIgnoreCase) && !name.Contains("Chestplate", StringComparison.OrdinalIgnoreCase);

    public ChestTarget? Find(EntityId chest)
    {
        if (!kiln.BuildAvailable || !kiln.ItemsAvailable || chest.IsNone || kiln.Prop(chest) is not { } prop) return null;
        return AsChest(prop, kiln.Contents, kiln.TemplatesAvailable ? kiln.FamilyOf : null);
    }

    internal static ChestTarget? AsChest(PlacedProp prop, Func<EntityId, InventoryContents?> read,
        Func<Guid, string>? familyOf)
    {
        // Older Kiln builds return placed farm animals as props with a produce inventory.
        if (KilnWorldGuard.IsLivingProp(prop, familyOf)) return null;
        var inventory = read(prop.Entity);
        if (inventory is null || inventory.IsPlayer || inventory.IsNpc || !inventory.Initialized || inventory.AvailableSlots <= 0) return null;
        return new(prop.Entity, prop.DisplayName, prop.Position);
    }

    public ChestTarget? ResolveAim(WorldPosition point)
    {
        if (!kiln.BuildAvailable || !kiln.ItemsAvailable) return null;
        const double reach = 3;
        var nearby = kiln.PropsBetween(new(point.X - reach, point.Y - reach, point.Z - reach),
            new(point.X + reach, point.Y + reach, point.Z + reach))
            .Select(p => Find(p.Entity)).Where(t => t is not null).Select(t => t!)
            .Select(t => (Target: t, Distance: Distance(point, t.Position))).Where(t => t.Distance <= reach)
            .OrderBy(t => t.Distance).Take(2).ToArray();
        // An uncertain pick must never silently configure the neighbour instead.
        if (nearby.Length == 0 || nearby.Length > 1 && nearby[1].Distance - nearby[0].Distance < .25) return null;
        return nearby[0].Target;
    }

    private static double Distance(WorldPosition a, WorldPosition b) =>
        Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2) + Math.Pow(a.Z - b.Z, 2));

    public ChestRecord? Get(EntityId chest)
    {
        if (!kiln.LootAvailable || Find(chest) is not { } target || kiln.Loot(chest) is not { } info) return null;
        return new(target, info.Policy, info.Active, info.Locked, info.Fills);
    }

    public IReadOnlyList<ChestRecord> All => !kiln.LootAvailable ? [] : kiln.AllLoot.Select(info =>
        Find(info.Chest) is { } target ? new ChestRecord(target, info.Policy, info.Active, info.Locked, info.Fills) : null)
        .Where(c => c is not null).Select(c => c!).ToArray();

    public ChestChange Set(EntityId chest, LootChestPolicy policy, BuildOptions? history = null)
    {
        if (!kiln.LootAvailable) throw new KilnUnavailableException(LootChests.Capability, "Loot chests are not available.");
        if (policy.Lock is not null && !kiln.LocksAvailable)
            throw new KilnUnavailableException(LootChests.LocksCapability, "Chest locks are not available.");
        // Kiln 32.17: in Build's history, inside the request's transaction when it gives one (undo/redo put the policy back).
        return new(history is null ? kiln.Set(chest, policy) : kiln.Set(chest, policy, history));
    }

    public ChestChange Clear(EntityId chest, BuildOptions? history = null)
    {
        if (!kiln.LootAvailable) throw new KilnUnavailableException(LootChests.Capability, "Loot chests are not available.");
        return new(history is null ? kiln.Clear(chest) : kiln.Clear(chest, history));
    }

    public EntityId Place(ChestLook look, WorldPosition at, BuildOptions options)
    {
        if (!kiln.BuildAvailable) throw new KilnUnavailableException("kiln.build", "Building is not available.");
        // Creative chests give no construction item back when dismantled.
        return kiln.Place(look.Template, at, uint.MaxValue, options);
    }

    public bool Remove(EntityId chest, BuildOptions options) => kiln.BuildAvailable && kiln.Remove(chest, options);

    public async Task<bool> Jump(EntityId player, WorldPosition at) => Teleport.Available &&
        (await Teleport.To(player, at with { X = at.X + 1.5 }, new TeleportOptions { FindGround = true })).Ok;
}
