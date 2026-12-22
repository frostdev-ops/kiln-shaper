using Kiln;
using KilnShaper.Client;
using KilnShaper.Ops;
using KilnShaper.Protocol;
using KilnShaper.Tools;

namespace KilnShaper.Preview;

/// <summary>The held brush as the hologram sees it: <see cref="HeldBrush"/> in the game, a fake in tests. Read on the client
/// main thread.</summary>
internal interface IHeldBrushView
{
    /// <summary>Takes this tick's moment: every member below reads it until the next <see cref="Take"/>.</summary>
    void Take();

    /// <summary>The brush is in hand and usable (T mode off, input taken).</summary>
    bool Active { get; }

    /// <summary>The left button is down, or a dab waits for its answer.</summary>
    bool Dabbing { get; }

    /// <summary>Grows whenever Active, the brush's settings or its lift change.</summary>
    long Version { get; }

    /// <summary>This tick's aim, with the view ray.</summary>
    ShaperToolClick? Aim { get; }

    /// <summary>The server's cell grid: turns the answer's cells into metres.</summary>
    ShaperGrid Grid { get; }

    /// <summary>The hologram is on screen (ShaperClient leaves out its aim box then).</summary>
    bool HologramShowing { get; set; }

    /// <summary>Exactly what a dab at <paramref name="aim"/> would send; null when there would be no dab.</summary>
    ShaperArgs? DabArgs(ShaperToolClick aim);
}

/// <summary>The game's held brush (s3-brush's <see cref="HeldBrush"/> hub), the only place that reads it: one
/// <see cref="HeldBrush.Snapshot"/> per tick, so the aim, the settings and <see cref="HeldBrushState.DabArgs"/> all come from
/// the same moment.</summary>
internal sealed class KilnHeldBrushView : IHeldBrushView
{
    private HeldBrushState now = HeldBrush.Snapshot();

    public void Take() => now = HeldBrush.Snapshot();
    public bool Active => now.Active;
    public bool Dabbing => now.Dabbing;
    public long Version => now.Version;
    public ShaperToolClick? Aim => now.Aim;
    public ShaperGrid Grid => now.Grid;
    public bool HologramShowing { get => HeldBrush.HologramShowing; set => HeldBrush.HologramShowing = value; }
    public ShaperArgs? DabArgs(ShaperToolClick aim) => now.DabArgs(aim);
}

/// <summary>The thin ring at the spot a dab would land, as wide as the brush reaches. The server answers in cells
/// (<see cref="BrushAim.LandedKey"/> <c>landed=x,y,z</c>, the centre cell, lift included; <see cref="BrushAim.RadiusKey"/>
/// <c>radius</c>, from that cell's middle); the ring is in metres on the server's grid.</summary>
/// <param name="Centre">The middle of the cell the dab would land on, in metres.</param>
/// <param name="Radius">How far it reaches, in metres (at least half a cell, so a size 0 brush still shows one).</param>
/// <param name="Colour">Red for dig, blue for the rest.</param>
public readonly record struct HologramRing(WorldPosition Centre, double Radius, Color Colour)
{
    /// <summary>Which way the surface there faces, over the brush's size (<see cref="BrushAim.FacingKey"/>); null when the server
    /// didn't say.</summary>
    public System.Numerics.Vector3? Facing { get; init; }

    /// <summary>The ring from a preview's answer for a brush of <paramref name="kind"/> on <paramref name="grid"/>; null
    /// without a usable landing.</summary>
    public static HologramRing? Read(ShaperArgs data, string kind, ShaperGrid grid)
    {
        if (data.GetCell(BrushAim.LandedKey) is not { } cell || !data.TryGetDouble(BrushAim.RadiusKey, out double radius) ||
            !double.IsFinite(radius) || radius < 0 || radius > 4096 || !double.IsFinite(grid.CellSize) || grid.CellSize <= 0)
            return null;
        var centre = grid.CenterOf(cell);
        if (!Valid(centre.X) || !Valid(centre.Y) || !Valid(centre.Z)) return null;
        return new HologramRing(centre, Math.Max(radius * grid.CellSize, grid.CellSize / 2), HologramLook.RingColour(kind))
        {
            Facing = PlanView.PlanPickKeys.TryParseVector(data.Get(BrushAim.FacingKey), out var facing) ? facing : null,
        };
    }

    private static bool Valid(double v) => double.IsFinite(v) && Math.Abs(v) <= 1e9;
}

/// <summary>How the hologram looks: see-through glowing blue for what a dab adds or repaints, red for what it takes away,
/// and faint where the ground covers it, so a dig's cells inside the ground still show.</summary>
public static class HologramLook
{
    /// <summary>Added (and anything else that isn't a removal).</summary>
    public static readonly Color Blue = new(80, 175, 255, 90);

    /// <summary>Repainted: a paler blue, so Paint and Replace read as a coat, not new ground.</summary>
    public static readonly Color PaleBlue = new(125, 200, 255, 80);

    /// <summary>Removed.</summary>
    public static readonly Color Red = new(255, 80, 70, 95);

    /// <summary>How much of a face's colour shows where the ground covers it.</summary>
    public const float BuriedAlpha = .35f;

    /// <summary>Under the panel's own preview (50).</summary>
    public const int Priority = 40;

    /// <summary>A preview colour's hologram colour.</summary>
    public static Color Colour(PreviewColour kind) => kind switch
    {
        PreviewColour.Removed => Red,
        PreviewColour.Repainted => PaleBlue,
        _ => Blue,
    };

    /// <summary>The ring's colour for a brush of <paramref name="kind"/>: red for dig, blue for the rest.</summary>
    public static Color RingColour(string kind) => kind == "dig" ? Red.WithAlpha(210) : Blue.WithAlpha(210);

    /// <summary>The hologram's batch options: see-through where buried, under the panel's preview.</summary>
    public static WorldFaceOptions Style(WorldFaceOptions options) => options with { OccludedAlpha = BuriedAlpha, Priority = Priority };
}

/// <summary>s5-holo: the held Shaper Brush shows the real shape of its next dab as a hologram: the cells it would change, from
/// the server's own preview of exactly that dab (<see cref="HeldBrush.DabArgs"/>), plus a thin ring at where it lands and how
/// far it reaches. It asks once the aim has been still for <see cref="QuietMs"/> (and at most three times a second, the
/// server's automatic-preview pace; the server keeps only the latest), never while dabbing, and hides while a stroke runs.
/// A miss or any refusal clears it quietly. It never changes the world and never takes the mouse. Client main thread, except
/// <see cref="Frame"/> and <see cref="Ring"/> (render thread).</summary>
public sealed class BrushHologram : IShaperClientFeature
{
    /// <summary>How long the aim (or the brush's settings) must stay put before asking.</summary>
    public const long QuietMs = 200;

    /// <summary>The switch's key in <c>kiln-shaper-client.json</c> (<see cref="ShaperClientSettings.ShowBrushHologram"/>).</summary>
    public const string SettingKey = "showBrushHologram";

    /// <summary>Saves the player's switch in the client settings file (the panel's Settings tab). False with
    /// <paramref name="error"/> in plain words when it could not be saved.</summary>
    public static bool SaveSetting(ConfigFile? config, bool show, out string error)
    {
        if (config is null)
        {
            error = ShaperLocale.Get("panel.settings.file_not_loaded");
            return false;
        }
        return config.TrySet(SettingKey, show, out error);
    }

    /// <summary>The shortest time between two asks: the server computes three automatic previews a second.</summary>
    public const long MinGapMs = 334;

    private const double OriginStep = .25, DirectionStep = 1.0 / 1024;

    private readonly object gate = new();
    private readonly IShaperSession session;
    private readonly IHeldBrushView held;
    private readonly PreviewRenderer renderer;
    private readonly Func<long> clock;
    private readonly Func<ShaperClientSettings?> settings;
    /// <summary>One seed for every ask, so a mixed-material pattern doesn't shimmer from one hologram to the next. Real dabs
    /// take a fresh seed each time, so where a mix's materials land can't match the dab anyway; the cells it changes do.</summary>
    private readonly long seed = Random.Shared.NextInt64();
    private readonly IDisposable hooks;
    private AimKey? lastKey, sentKey, shownKey; // shownKey: the aim the cells on screen are for
    private bool haveKey, retried, disposed;
    private long changedAt, lastSentAt = long.MinValue / 4;
    private uint asking, broken;
    private string askingKind = "add";
    // The render thread reads it every frame: whole, and without the gate a big hologram is built under.
    private volatile System.Runtime.CompilerServices.StrongBox<HologramRing>? ring;

    /// <summary>Built by Shaper's client-feature discovery.</summary>
    public BrushHologram(ModContext context, IShaperSession session, Func<bool> modeActive)
        : this(session, new KilnHeldBrushView(), new KilnFaceBackend(), () => Environment.TickCount64, GameSettings(), GameHooks)
    {
        _ = context; _ = modeActive; // HeldBrush.Active already says T mode is off
        tickGuard = TickGuard.For(context);
    }

    /// <summary>Tests: <paramref name="settings"/> stands in for the player's settings file (null: unreadable), and
    /// <paramref name="game"/> attaches the game's tick and frame (null: the test drives <see cref="Tick"/>).</summary>
    internal BrushHologram(IShaperSession session, IHeldBrushView held, IPreviewFaceBackend backend, Func<long> clock,
        Func<ShaperClientSettings?> settings, Func<BrushHologram, IDisposable>? game = null)
    {
        this.session = session;
        this.held = held;
        this.clock = clock;
        this.settings = settings;
        renderer = new PreviewRenderer(backend) { Colours = HologramLook.Colour, Style = HologramLook.Style };
        // All or nothing: a hook that fails takes the ones before it back off.
        hooks = Attach(
            Hook(() => session.Preview += OnPreview, () => session.Preview -= OnPreview),
            Hook(() => session.Result += OnResult, () => session.Result -= OnResult),
            Hook(() => session.Refusal += OnRefusal, () => session.Refusal -= OnRefusal),
            () => game?.Invoke(this) ?? new Undo(null));
    }

    private static IDisposable GameHooks(BrushHologram h) => Attach(
        Hook(() => Kiln.Client.Tick += h.OnTick, () => Kiln.Client.Tick -= h.OnTick),
        () => Events.On<RenderFrameEvent>(h.Frame));

    /// <summary>The player's settings, looked for at most once a second until found (null while missing).</summary>
    private static Func<ShaperClientSettings?> GameSettings()
    {
        var lookup = new SettingsLookup<ModConfig<ShaperClientSettings>>(
            () => Config.Find("kiln-shaper-client") as ModConfig<ShaperClientSettings>, () => Environment.TickCount64);
        return () => lookup.Current?.Value;
    }

    /// <summary>The projected-face budget without GPU faces (the player's <c>FallbackFaceBudget</c>).</summary>
    internal int FallbackBudget { get { lock (gate) return renderer.FallbackBudget; } }

    /// <summary>Runs each hook in order and returns one undo for them all (latest first, once). When a hook throws, the ones
    /// before it are undone and the exception goes on.</summary>
    internal static IDisposable Attach(params Func<IDisposable>[] steps)
    {
        var done = new List<IDisposable>(steps.Length);
        try
        {
            foreach (var step in steps) done.Add(step());
        }
        catch
        {
            UndoAll(done);
            throw;
        }
        return new Undo(() => UndoAll(done));
    }

    private static void UndoAll(List<IDisposable> done)
    {
        for (int i = done.Count - 1; i >= 0; i--)
        {
            try { done[i].Dispose(); }
            catch (Exception e) when (e is not OutOfMemoryException) { }
        }
        done.Clear();
    }

    private static Func<IDisposable> Hook(Action on, Action off) => () =>
    {
        on();
        return new Undo(off);
    };

    private sealed class Undo(Action? undo) : IDisposable
    {
        private Action? undo = undo;

        public void Dispose() => Interlocked.Exchange(ref undo, null)?.Invoke();
    }


    /// <summary>The cells or the ring are on screen.</summary>
    public bool Showing { get { lock (gate) return renderer.FaceCount > 0 || ring is not null; } }

    /// <summary>Faces of the cells on screen.</summary>
    public int FaceCount { get { lock (gate) return renderer.FaceCount; } }

    /// <summary>The request whose cells are on screen (0: none).</summary>
    public uint ShownId { get { lock (gate) return renderer.Id; } }

    /// <summary>The ring on screen, if any.</summary>
    public HologramRing? Ring => ring?.Value;

    // hotfix-101: a failure is logged once and never makes Kiln drop the handler.
    private void OnTick(in TickInfo _) => tickGuard.Run("brush hologram", Tick);
    private TickGuard tickGuard = TickGuard.For(null);

    /// <summary>Once per client tick: reads the held brush and asks for a new hologram when the aim has settled.</summary>
    internal void Tick()
    {
        lock (gate)
        {
            if (disposed) return;
            long now = clock();
            bool on;
            try
            {
                held.Take();
                var s = settings();
                if (s is not null) renderer.FallbackBudget = Math.Clamp(s.FallbackFaceBudget, 100, 10000);
                // A group without the brush tab would only be refused: ask nothing.
                on = (s?.ShowBrushHologram ?? true) && session.Connected && session.Grant is { CanUse: true } g && (g.Tabs & ShaperTabs.Brush) != 0 && held.Active;
            }
            catch (Exception e) when (e is not OutOfMemoryException) { on = false; }
            if (!on)
            {
                Stop();
                return;
            }
            if (held.Dabbing)
            {
                // Hidden for the stroke, so nothing flickers; the ground changes under it, so ask afresh after.
                ClearDrawing();
                asking = 0;
                sentKey = null;
                changedAt = now;
                return;
            }
            var aim = held.Aim;
            var key = KeyOf(aim, held.Version);
            if (!haveKey || key != lastKey)
            {
                haveKey = true;
                lastKey = key;
                changedAt = now;
                retried = false;
                // An answer still on its way is for a spot the player has left: it won't be drawn, and coming back asks again.
                asking = 0;
                sentKey = null;
                // The cells don't stay behind where the brush was. One cell aside (a little sway) they do, until the next answer.
                if (shownKey is { } at && !(key is { } to && Beside(at, to))) ClearDrawing();
            }
            if (now - changedAt < QuietMs) return;
            if (key is null)
            {
                // Nowhere a dab would land: nothing to show.
                ClearDrawing();
                asking = 0;
                sentKey = null;
                return;
            }
            if (key == sentKey || now - lastSentAt < MinGapMs) return;
            var args = held.DabArgs(aim!.Value);
            if (args is null)
            {
                ClearDrawing();
                asking = 0;
                sentKey = key;
                return;
            }
            var request = new ShaperArgs();
            foreach (var (k, v) in args.Items) request.Set(k, v);
            request.Set(Panel.ShaperPanel.AutoPreviewKey, "1");
            lastSentAt = now;
            uint id = session.Send("brush", request, RequestFlags.Preview, seed: seed);
            if (id == 0) return; // tried again after the gap
            asking = id;
            sentKey = key;
            askingKind = args.Get(Panel.ShaperToolIds.Kind) ?? "add";
        }
    }

    private void OnPreview(ShaperPreview p)
    {
        lock (gate)
        {
            if (disposed || p.Id == 0 || p.Id != asking || p.Id == broken) return;
            // The old hologram stays until the new one's first colour is here; then its cells and its ring go together.
            if (renderer.Id != p.Id)
            {
                renderer.Begin(p.Id);
                ring = null;
                shownKey = sentKey;
            }
            if (!renderer.Add(p))
            {
                // Rather nothing than a part of it: no cells, no ring.
                renderer.Clear();
                ring = null;
                broken = p.Id;
            }
            Publish();
        }
    }

    private void OnResult(ShaperResult r)
    {
        lock (gate)
        {
            if (disposed || r.Id == 0 || r.Id != asking) return;
            if (!r.Ok)
            {
                ClearDrawing();
                asking = 0;
                return;
            }
            retried = false;
            if (r.Id == broken)
            {
                Publish();
                return;
            }
            ring = HologramRing.Read(r.Data, askingKind, held.Grid) is { } landed ? new(landed) : null;
            // An answer before its pages: the old cells don't stay under the new ring (its pages still come to this id).
            if (renderer.Id != r.Id) renderer.Begin(r.Id);
            shownKey = sentKey;
            Publish();
        }
    }

    private void OnRefusal(ShaperRefusal r)
    {
        lock (gate)
        {
            if (disposed || r.Id == 0 || r.Id != asking) return;
            asking = 0;
            if (r.Code == RefusalCode.Busy && !retried)
            {
                // A newer automatic preview (the panel's) replaced this one: not news. Ask once more after the pause.
                retried = true;
                sentKey = null;
                changedAt = clock();
                return;
            }
            // A miss (Nothing), nothing to change, a base, a limit: clear quietly, no toast.
            ClearDrawing();
        }
    }

    /// <summary>Each frame (render thread): the cells. ui-target: the ring is no longer drawn here; Shaper's brush footprint
    /// (<see cref="AimDrawer"/>) draws one ring for every brush, and takes this <see cref="Ring"/>'s landing (the server's own)
    /// to place it, so the hologram and the footprint never show two rings. Not under the gate: the tick may be building a big
    /// hologram there.</summary>
    internal void Frame(RenderFrameEvent frame) => renderer.Frame(frame);

    private void Stop()
    {
        ClearDrawing();
        asking = 0;
        sentKey = lastKey = null;
        haveKey = retried = false;
    }

    private void ClearDrawing()
    {
        renderer.Clear();
        ring = null;
        shownKey = null;
        broken = 0;
        Publish();
    }

    private void Publish()
    {
        bool showing = !disposed && (renderer.FaceCount > 0 || ring is not null);
        try
        {
            if (held.HologramShowing != showing) held.HologramShowing = showing;
        }
        catch (Exception e) when (e is not OutOfMemoryException) { }
    }

    /// <summary>What counts as moving the aim: the ground cell the crosshair meets, or past its reach the view ray itself
    /// (to a quarter metre and about a twentieth of a degree, so a little sway isn't a move); and the brush's version.</summary>
    internal readonly record struct AimKey(long Version, CellPos? Solid, CellPos? Outside, CellPos? Cell, long Ox, long Oy, long Oz,
        long Dx, long Dy, long Dz);

    internal static AimKey? KeyOf(ShaperToolClick? aim, long version)
    {
        if (aim is not { } a) return null;
        if (a.Ray is { } ray)
        {
            if (ray.Solid is not null || ray.Outside is not null) return new(version, ray.Solid, ray.Outside, null, 0, 0, 0, 0, 0, 0);
            return new(version, null, null, null, Step(ray.Origin.X, OriginStep), Step(ray.Origin.Y, OriginStep), Step(ray.Origin.Z, OriginStep),
                Step(ray.Direction.X, DirectionStep), Step(ray.Direction.Y, DirectionStep), Step(ray.Direction.Z, DirectionStep));
        }
        return a.InAir ? null : new(version, null, null, a.Cell, 0, 0, 0, 0, 0, 0);
    }

    // The same brush, at most one cell further on every axis.
    private static bool Beside(in AimKey a, in AimKey b)
    {
        if (a.Version != b.Version) return false;
        return a == b || Near(a.Solid, b.Solid) || Near(a.Outside, b.Outside) || Near(a.Cell, b.Cell);
        static bool Near(CellPos? a, CellPos? b) => a is { } p && b is { } q &&
            Math.Abs((long)p.X - q.X) <= 1 && Math.Abs((long)p.Y - q.Y) <= 1 && Math.Abs((long)p.Z - q.Z) <= 1;
    }

    private static long Step(double value, double step) => double.IsFinite(value) ? (long)Math.Clamp(Math.Round(value / step), -1e15, 1e15) : 0;

    /// <inheritdoc/>
    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            renderer.Clear();
            ring = null;
            disposed = true;
            asking = 0;
            try { held.HologramShowing = false; }
            catch (Exception e) when (e is not OutOfMemoryException) { }
        }
        hooks.Dispose();
    }
}

/// <summary>Finds something once and keeps it; while it is missing, looks again at most once per <see cref="RetryMs"/>
/// (the settings file, looked for on every client tick).</summary>
internal sealed class SettingsLookup<T>(Func<T?> find, Func<long> clock) where T : class
{
    /// <summary>How long a miss is trusted.</summary>
    public const long RetryMs = 1000;

    private T? found;
    private long nextTry = long.MinValue;

    /// <summary>What was found, or null while missing.</summary>
    public T? Current
    {
        get
        {
            if (found is not null) return found;
            long now = clock();
            if (now < nextTry) return null;
            nextTry = now + RetryMs;
            try { found = find(); }
            catch (Exception e) when (e is not OutOfMemoryException) { found = null; }
            return found;
        }
    }
}
