using System.Numerics;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Protocol;

namespace KilnShaper.Props;

/// <summary>M1 owns this beside Shaper mode. All queries go through the session; the client never calls Build.
/// When HammerActive, M1 must let the game's placement buttons through rather than consuming them as wand clicks.</summary>
public sealed class PropsClientRuntime : IShaperClientFeature
{
    private readonly IShaperSession session;
    private readonly Func<bool> modeActive;
    private readonly PropHammerCursor cursor = new(new KilnPropCursorHost());
    private readonly PropsPlacementTool placementTool;
    private readonly IDisposable drawing;
    private uint world;
    private long nextWalls, nextMaterial;
    private bool materialSent, disposed;
    private volatile bool showWalls;
    public PropsClientModel Model { get; }
    public bool HammerActive => cursor.Active;
    public bool YieldsPointer => HammerActive;
    public IShaperTool? ArmedTool => Model.Tool.Template is not null || Model.Tool.FreeHammer ? placementTool : null;
    public void Disarm()
    {
        Model.Tool = Model.Tool with { Template = null, FreeHammer = false, Refund = false, Material = 0 };
        cursor.Update(false, false, world, default, Vector3.UnitY);
        ClearMaterial();
    }
    public bool TryWheel(int steps, bool vertical)
    {
        if (!modeActive() || (!Model.Tool.FreeHammer && Model.Tool.Template is null)) return false;
        Wheel(steps, vertical);
        return true;
    }

    public PropsClientRuntime(ModContext context, IShaperSession session, Func<bool> modeActive)
    {
        _ = context; // ownership is explicit even though Kiln.Client/Events infer the calling mod
        this.session = session; this.modeActive = modeActive;
        Model = PropsClientModels.For(session);
        placementTool = new PropsPlacementTool(Model, session, Panel.ShaperPanelStaging.TryStage);
        Kiln.Client.Tick += OnTick;
        drawing = Events.On<RenderFrameEvent>(OnFrame);
    }

    /// <summary>M1 routes wheel input here for the Props tool (Q: vertical offset).</summary>
    public void Wheel(int steps, bool vertical = false)
    {
        var tool = Model.Tool;
        Model.Tool = vertical ? tool with { Height = Math.Clamp(tool.Height + steps * .5, -64, 64) }
            : tool with { Distance = Math.Clamp(tool.Distance + steps * .5, 2, 64) };
    }

    private void OnTick(in TickInfo _)
    {
        if (disposed) return;
        uint currentWorld = Kiln.Client.ClientWorldSession;
        if (currentWorld != world)
        {
            ClearMaterial();
            Model.ClearWorld(); world = currentWorld; nextWalls = nextMaterial = 0;
        }
        bool permitted = session.Connected && session.Grant.CanUse && session.Grant.Props && (session.Grant.Tabs & ShaperTabs.Props) != 0;
        var tool = Model.Tool;
        bool playing = permitted && currentWorld != 0 && Ui.Screens.Current.Kind == ScreenKind.InGame && !Ui.MenuOpen;
        var local = Kiln.Client.LocalPlayer;
        bool alive = PlayerStates.Available && PlayerStates.Check(local, PlayerStateId.Dead) == false;
        bool hammer = alive && HammerHeld(local);
        bool mode = playing && alive && modeActive();
        var camera = Render.Camera;
        WorldPosition? target = null;
        Vector3 normal = Vector3.UnitY;
        if (mode && camera.Valid)
        {
            WorldPosition? hit = null;
            if (Crosshair.Available && Crosshair.TryGet(out var crosshair)) { hit = crosshair.Position; normal = crosshair.Normal ?? Vector3.UnitY; }
            try
            {
                var p = PropGeometry.AirTarget(camera.Position, camera.Forward, tool.Distance);
                p = PropGeometry.Snap(p, tool.Snap, Model.Snapshot.Origin, Model.Snapshot.CellSize, hit);
                target = new WorldPosition(p.X, p.Y + tool.Height, p.Z);
                PropGeometry.Validate(target.Value);
            }
            catch (ArgumentException) { target = null; }
        }
        Model.Target(target, normal);
        cursor.Update(mode && tool.FreeHammer && target is not null, hammer, currentWorld, target ?? default, normal);
        long now = Environment.TickCount64;
        showWalls = permitted && alive && (mode || tool.AlwaysShowWalls);
        if (showWalls && now >= nextWalls)
        {
            Model.Send("props-walls"); nextWalls = now + 1000;
        }
        if (mode && hammer && tool.Material != 0)
        {
            if (now >= nextMaterial)
            {
                session.Send("props-hammer", new ShaperArgs().Set("material", tool.Material));
                materialSent = true; nextMaterial = now + 1000;
            }
        }
        else ClearMaterial();
    }

    private static bool HammerHeld(EntityId player)
    {
        if (!PlayerStates.Available || PlayerStates.EquipmentOf(player) is not { } equipment) return false;
        var item = new ItemId(equipment.Held.Id);
        var shown = Items.ShownAs(item);
        return new PlayerItem(shown.Value).Name.StartsWith("Tool_Quickbuilder_Hammer", StringComparison.Ordinal);
    }
    private void ClearMaterial()
    {
        if (!materialSent) return;
        if (session.Connected) session.Send("props-hammer", new ShaperArgs().Set("material", 0));
        materialSent = false; nextMaterial = 0;
    }
    private void OnFrame(RenderFrameEvent frame)
    {
        if (disposed || !showWalls || !frame.World.Ready) return;
        foreach (var wall in Model.Snapshot.Walls) DrawOutline(frame.World, wall.Position, wall.Rotation, wall.Size, Color.Cyan);
    }
    public static void DrawOutline(WorldDraw draw, WorldPosition center, Quaternion rotation, Vector3 size, Color color)
    {
        WorldPosition[] points = new WorldPosition[8];
        for (int i = 0; i < 8; i++)
        {
            var p = Vector3.Transform(new Vector3((i & 1) == 0 ? -.5f : .5f, (i & 2) == 0 ? -.5f : .5f, (i & 4) == 0 ? -.5f : .5f) * size, rotation);
            points[i] = new(center.X + p.X, center.Y + p.Y, center.Z + p.Z);
        }
        for (int i = 0; i < 8; i++) foreach (int bit in new[] { 1, 2, 4 }) if ((i & bit) == 0) draw.Line(points[i], points[i | bit], color);
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Kiln.Client.Tick -= OnTick; drawing.Dispose(); cursor.Dispose(); ClearMaterial();
        Model.Dispose(); PropsClientModels.Remove(session);
    }
}
