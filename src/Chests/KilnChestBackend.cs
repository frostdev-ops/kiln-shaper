using Kiln;
using KilnShaper.Server;

namespace KilnShaper.Chests;

/// <summary>Game-side adapter. It owns no side file: K7 stores policies with each chest in WorldData.</summary>
[ServerOnly]
internal sealed class KilnChestBackend : IChestBackend
{
    private readonly Func<ShaperServerSettings>? settings;

    public KilnChestBackend(Func<ShaperServerSettings>? settings = null)
    {
        this.settings = settings;
        // K7 starts the save service here, on mod load, even before somebody opens the Chests tab.
        _ = LootChests.Available;
    }

    public bool Available => LootChests.Available && Build.Available && Items.Available;
    public bool LocksAvailable => LootChests.LocksAvailable;

    public ChestCatalog Catalog
    {
        get
        {
            if (!Build.Available || !Items.Available) return new([], [], []);
            var items = Items.All;
            var icons = new Dictionary<Guid, ItemId>();
            foreach (var item in items.Where(i => ChestName(i.Name)))
                if (Build.TemplateOf(item.Id.Value) is { } template) icons.TryAdd(template, item.Id);
            var unsafeProps = settings?.Invoke().UnsafeProps ?? [];
            var looks = Spawn.Available ? Spawn.Templates.Where(t => t.Kind == TemplateKind.Prop && t.LoadedByGame &&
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
            foreach (var mod in Blocks.Report().OrderBy(m => m.Key, StringComparer.Ordinal))
                foreach (var name in mod.Value.Blocks)
                    if (Blocks.Find(name, mod.Key) is LootTableHandle table)
                        loot.Add(new(mod.Key + ":" + name, DisplayNames.FromDebugName(name), default,
                            Table: mod.Key + ":" + name));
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
    }

    private static bool ChestName(string name) => name.Contains("Storage", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("Chest", StringComparison.OrdinalIgnoreCase) && !name.Contains("Chestplate", StringComparison.OrdinalIgnoreCase);

    public ChestTarget? Find(EntityId chest)
    {
        if (!Build.Available || !Items.Available || chest.IsNone || Build.Prop(chest) is not { } prop) return null;
        Func<Guid, string>? familyOf = null;
#if KILN_3218
        if (Spawn.Available) familyOf = static id => Spawn.Template(id)?.Family ?? "";
#endif
        return AsChest(prop, Items.Read, familyOf);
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
        if (!Build.Available || !Items.Available) return null;
        const double reach = 3;
        var nearby = Build.Props(new(point.X - reach, point.Y - reach, point.Z - reach),
            new(point.X + reach, point.Y + reach, point.Z + reach), PropFilter.All)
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
        if (!LootChests.Available || Find(chest) is not { } target || LootChests.Get(chest) is not { } info) return null;
        return new(target, info.Policy, info.Active, info.Locked, info.Fills);
    }

    public IReadOnlyList<ChestRecord> All => !LootChests.Available ? [] : LootChests.All.Select(info =>
        Find(info.Chest) is { } target ? new ChestRecord(target, info.Policy, info.Active, info.Locked, info.Fills) : null)
        .Where(c => c is not null).Select(c => c!).ToArray();

    public ChestChange Set(EntityId chest, LootChestPolicy policy, BuildOptions? history = null)
    {
        if (!LootChests.Available) throw new KilnUnavailableException(LootChests.Capability, "Loot chests are not available.");
        if (policy.Lock is not null && !LootChests.LocksAvailable)
            throw new KilnUnavailableException(LootChests.LocksCapability, "Chest locks are not available.");
#if KILN_3217
        // Kiln 32.17: in Build's history, inside the request's transaction when it gives one (undo/redo put the policy back).
        if (history is not null) return new(LootChests.SetPolicy(chest, policy, history).Status);
#endif
        return new(LootChests.Set(chest, policy).Status);
    }

    public ChestChange Clear(EntityId chest, BuildOptions? history = null)
    {
        if (!LootChests.Available) throw new KilnUnavailableException(LootChests.Capability, "Loot chests are not available.");
#if KILN_3217
        if (history is not null) return new(LootChests.ClearPolicy(chest, history).Status);
#endif
        return new(LootChests.Clear(chest).Status);
    }

    public EntityId Place(ChestLook look, WorldPosition at, BuildOptions options)
    {
        if (!Build.Available) throw new KilnUnavailableException("kiln.build", "Building is not available.");
        // Creative chests give no construction item back when dismantled.
        return Build.PlaceProp(look.Template, at, itemId: uint.MaxValue, options: options);
    }

    public bool Remove(EntityId chest, BuildOptions options)
    {
        if (!Build.Available) return false;
        return Build.RemoveProp(chest, options);
    }

    public async Task<bool> Jump(EntityId player, WorldPosition at) => Teleport.Available &&
        (await Teleport.To(player, at with { X = at.X + 1.5 }, new TeleportOptions { FindGround = true })).Ok;
}
