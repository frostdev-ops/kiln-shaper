using System.Runtime.CompilerServices;
using System.Text.Json;
using Kiln;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Server;

namespace KilnShaper.Props;

/// <summary>M1 owns this beside its server half. Dispose before that half's world/services go away.</summary>
public sealed class PropsServerRuntime : IShaperServerFeature
{
    private static readonly ConditionalWeakTable<ShaperServices, PropHammerMaterials> materials = new();
    private readonly ModContext context;
    private readonly PropHammerMaterials leases;
    private readonly IDisposable left, stopping, redone;
    private readonly PastedChestLoot chests;
    private readonly WaterWallStart walls;
    private bool disposed;
    internal static PropHammerMaterials MaterialsFor(ShaperServices services) =>
        materials.GetValue(services, _ => new(new KilnPropHammerMaterialHost(), () => DateTimeOffset.UtcNow));

    public PropsServerRuntime(ModContext context, ShaperServices services)
    {
        this.context = context;
        leases = MaterialsFor(services);
        context.Tick.Pre += OnTick;
        left = Events.On<PlayerLeftEvent>(e => leases.Leave(e.Player.Entity));
        chests = new PastedChestLoot(services.Log);
        walls = new WaterWallStart(new KilnWaterWallHost(), () => Environment.TickCount64, services.Log);
        PropHistory.Shared.Log = services.Log;
        redone = Events.On<BuildEditEvent>(e =>
        {
            chests.Redone(e, services.Settings.AllowPastedChestLoot);
            // SEC-4: whoever asked for the undo (Shaper, Kiln's own command, an edit that put itself back).
            PropHistory.Shared.Reversed(e.Kind, e.Label, e.PropsPlaced, e.PropsRemoved);
        });
        stopping = Events.On<ServerStoppingEvent>(_ =>
        {
            leases.Reset(); chests.Reset(); walls.Reset(); PropHistory.Shared.Reset();
            KilnPropWorld.For(services).Reset(); Chests.KilnChestBackend.For(services).Reset();
        });
    }
    private void OnTick(in TickInfo _)
    {
        walls.Tick(); // first: at a server start every tick counts
        leases.Sweep();
        chests.RestoreMatches();
        if (++tick % WatchEveryTicks == 0) PropHistory.Shared.Watch();
    }
    private const int WatchEveryTicks = 20;
    private uint tick;
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        context.Tick.Pre -= OnTick;
        // Operations keep this services-scoped object too; a restarted feature must be able to renew it.
        left.Dispose(); stopping.Dispose(); redone.Dispose(); leases.Reset(); chests.Reset(); walls.Release(); PropHistory.Shared.Reset();
    }
}

public sealed class HammerMaterialOperation : IShaperOperation
{
    private readonly PropHammerMaterials materials;
    public HammerMaterialOperation(ShaperServices services) => materials = PropsServerRuntime.MaterialsFor(services);
    public HammerMaterialOperation(PropHammerMaterials materials) => this.materials = materials;
    public string Id => "props-hammer";
    public string DisplayName => "Hammer material";
    public ShaperTabs Tab => ShaperTabs.Props;
    public OperationTraits Traits => OperationTraits.Props | OperationTraits.Free;
    public string PermissionNode => ShaperNodes.Props;
    public string Usage => "props-hammer [material]";
    public OperationFootprint Footprint(OperationContext context, out OperationOutcome? refusal)
    {
        refusal = !context.Args.TryGetLong("material", out var id) || id is < 0 or > 255
            ? OperationOutcome.Refused(RefusalCode.BadArguments, ShaperLocale.In(context.Language, "props.hammer.pick_picture")) : null;
        return OperationFootprint.None;
    }
    public Task<OperationOutcome> RunAsync(OperationContext context)
    {
        if (context.PreviewOnly) return Task.FromResult(OperationOutcome.Done(ShaperLocale.In(context.Language, "props.hammer.ready")));
        int material = context.Args.GetInt("material");
        if (material == 0)
        {
            materials.Clear(context.Caller.Player);
            return Task.FromResult(OperationOutcome.Done(ShaperLocale.In(context.Language, "props.hammer.own_again")));
        }
        var result = materials.Set(context.Caller.Player, material);
        return Task.FromResult(result.Ok ? OperationOutcome.Done(ShaperLocale.In(context.Language, "props.hammer.changed"))
            : OperationOutcome.Refused(RefusalCode.WorldRefused, result.TextIn(context.Language)));
    }
}

/// <summary>The full K6 material catalog, including terrain without a placing item. Icons use loot/placing-item art.</summary>
public sealed record PropHammerMaterial(int Material, string DisplayName, uint Icon);
public sealed class PropMaterialsOperation : IShaperOperation
{
    public string Id => "props-materials";
    public string DisplayName => "Hammer materials";
    public ShaperTabs Tab => ShaperTabs.Props;
    public OperationTraits Traits => OperationTraits.Props | OperationTraits.Read;
    public string PermissionNode => ShaperNodes.Props;
    public string Usage => Id;
    public OperationFootprint Footprint(OperationContext context, out OperationOutcome? refusal) { refusal = null; return OperationFootprint.None; }
    public async Task<OperationOutcome> RunAsync(OperationContext context)
    {
        var catalog = await Content.LoadVoxelMaterialsAsync(cancellationToken: context.Cancel);
        if (!catalog.Available) return OperationOutcome.Refused(RefusalCode.Unavailable, ShaperLocale.In(context.Language, "props.hammer.loading"));
        var choices = catalog.Select(m => new PropHammerMaterial(m.CellId, m.DisplayName,
            (m.PlacingItems.Count > 0 ? m.PlacingItems[0] : m.LootItem).Value)).ToArray();
        int offset = Math.Clamp(context.Args.GetInt("offset"), 0, choices.Length);
        var rows = choices.Skip(offset).Take(16).ToArray();
        var data = new ShaperArgs().Set("kind", Id).Set("next", offset + rows.Length < choices.Length ? offset + rows.Length : -1);
        for (int i = 0; i < rows.Length; i++) data.Set("m" + i, JsonSerializer.Serialize(rows[i]));
        return OperationOutcome.Done(ShaperLocale.In(context.Language, "props.hammer.materials_ready"), data: data);
    }
}
