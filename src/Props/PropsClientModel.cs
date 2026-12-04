using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Protocol;

namespace KilnShaper.Props;

public sealed record PropsToolSettings(PropTemplate? Template = null, double Distance = 6, double Height = 0,
    double Yaw = 0, double Pitch = 0, double Roll = 0, bool FreeRotation = false, PropSnap Snap = PropSnap.Free,
    bool FreeHammer = false, bool AlwaysShowWalls = false, bool Refund = false, int Material = 0);
public sealed record PropsClientSnapshot(PropTemplate[] Choices, string[] Categories, PropHammerMaterial[] Materials,
    PropWallOutline[] Walls, WorldPosition? Target, Vector3 Normal, int Next = -1, int Offset = 0, int Total = 0,
    int Selected = 0, double CellSize = .5, WorldPosition Origin = default, string Status = "Choose a prop from the pictures.");

/// <summary>One client's intent and immutable snapshots. Runtime ticks/results run on the client thread; the tab reads
/// snapshots on render. Sends are always marshaled to the client thread (tests may inject an immediate dispatcher).</summary>
public sealed class PropsClientModel : IDisposable
{
    private readonly IShaperSession session;
    private readonly Action<Action> dispatch;
    private readonly object gate = new();
    private PropsToolSettings tool = new();
    private PropsClientSnapshot state = new([], ["All"], [], [], null, Vector3.UnitY);
    private bool disposed;
    private uint listRequest, wallRequest, selectionRequest;
    private readonly HashSet<uint> materialRequests = [];
    public PropsClientModel(IShaperSession session, Action<Action>? dispatch = null)
    {
        this.session = session;
        this.dispatch = dispatch ?? (action => Kiln.Client.Post(action));
        session.Result += OnResult;
        session.Refusal += OnRefusal;
    }
    public PropsToolSettings Tool { get { lock (gate) return tool; } set { lock (gate) tool = value; } }
    public PropsClientSnapshot Snapshot { get { lock (gate) return state; } }
    public void Target(WorldPosition? target, Vector3 normal) { lock (gate) state = state with { Target = target, Normal = normal }; }
    public void ClearWorld()
    {
        lock (gate)
        {
            tool = tool with { Template = null, FreeHammer = false, Refund = false, Material = 0 };
            state = new([], ["All"], [], [], null, Vector3.UnitY);
            listRequest = wallRequest = selectionRequest = 0; materialRequests.Clear();
        }
    }
    public void Load(string search = "", string category = "All", int offset = 0)
    {
        dispatch(() =>
        {
            if (disposed) return;
            var args = new ShaperArgs().Set("search", search).Set("offset", offset);
            if (category != "All") args.Set("category", category);
            uint id = session.Send("props-list", args);
            lock (gate) { listRequest = id; state = state with { Status = "Loading props…" }; }
        });
    }
    public void LoadMaterials(int offset = 0) => dispatch(() =>
    {
        if (disposed) return;
        uint id = session.Send("props-materials", new ShaperArgs().Set("offset", offset));
        lock (gate) if (id != 0) materialRequests.Add(id);
    });
    public void Send(string op, ShaperArgs? args = null) => dispatch(() =>
    {
        if (disposed) return;
        uint id = session.Send(op, args);
        lock (gate)
        {
            if (op == "props-walls") wallRequest = id;
            if (op == "props-select") selectionRequest = id;
        }
    });
    private void OnResult(ShaperResult result)
    {
        lock (gate)
        {
            if (disposed || !result.Ok) return;
            var data = result.Data;
            if (result.Op == "props-list" && result.Id == listRequest)
            {
                var rows = data.Items.Where(p => p.Key.Length > 1 && p.Key[0] == 'p' && int.TryParse(p.Key.AsSpan(1), out _))
                    .Select(p => PropChoiceWire.Decode(p.Value)).OfType<PropTemplate>().ToArray();
                string[] categories;
                try { categories = JsonSerializer.Deserialize<string[]>(data.GetString("categories")) ?? []; }
                catch (JsonException) { categories = []; }
                state = state with { Choices = rows, Categories = new[] { "All" }.Concat(categories.Where(s => s is { Length: > 0 and <= 64 })).Distinct().ToArray(),
                    Offset = data.GetInt("offset"), Next = data.GetInt("next", -1), Total = data.GetInt("total"),
                    CellSize = data.GetDouble("cellSize", .5), Origin = new(data.GetDouble("originX"), data.GetDouble("originY"), data.GetDouble("originZ")), Status = result.Text };
            }
            else if (result.Op == "props-materials" && materialRequests.Remove(result.Id))
            {
                var rows = new List<PropHammerMaterial>();
                foreach (var pair in data.Items.Where(p => p.Key.StartsWith('m')))
                {
                    try
                    {
                        var m = JsonSerializer.Deserialize<PropHammerMaterial>(pair.Value);
                        if (m is { Material: > 0 and <= 255, DisplayName.Length: > 0 and <= 256 }) rows.Add(m);
                    }
                    catch (JsonException) { }
                }
                state = state with { Materials = state.Materials.Concat(rows).DistinctBy(m => m.Material).ToArray() };
                int next = data.GetInt("next", -1);
                if (next >= 0 && next <= 255) LoadMaterials(next);
            }
            else if (result.Op == "props-walls" && result.Id == wallRequest && wallRequest != 0)
                state = state with { Walls = data.Items.Where(p => p.Key.StartsWith('w')).Select(p => PropWallOutline.Decode(p.Value)).OfType<PropWallOutline>().ToArray() };
            else if (result.Op == "props-select" && result.Id == selectionRequest && selectionRequest != 0)
                state = state with { Selected = data.GetInt("count"), Status = result.Text };
            else if (result.Op.StartsWith("prop-", StringComparison.Ordinal)) state = state with { Status = result.Text };
            else if (KilnShaper.Panel.ShaperToolIds.ShapeTools.Contains(result.Op) || result.Op is "brush" or "paste" or "move" or "stack")
                tool = tool with { Template = null, FreeHammer = false };
        }
    }
    private void OnRefusal(ShaperRefusal refusal) { lock (gate) { if (!disposed) state = state with { Status = refusal.Text }; } }
    public void Dispose()
    {
        lock (gate) { if (disposed) return; disposed = true; }
        session.Result -= OnResult; session.Refusal -= OnRefusal;
    }
}

internal static class PropsClientModels
{
    private static readonly ConditionalWeakTable<IShaperSession, PropsClientModel> models = new();
    public static PropsClientModel For(IShaperSession session) => models.GetValue(session, s => new(s));
    public static void Remove(IShaperSession session) => models.Remove(session);
}
