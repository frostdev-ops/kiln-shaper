using System.Numerics;
using System.Reflection;
using Kiln;

namespace KilnShaper.Preview;

/// <summary>One line on the ground: where a ball of <paramref name="Radius"/> metres around the rings' middle meets it.</summary>
internal readonly record struct GroundRing(double Radius, Color Colour, float Width);

/// <summary>Kiln's rings on the scene, as <see cref="GroundRings"/> needs them; a fake in tests. Any call may throw.</summary>
internal interface IGroundRingBackend
{
    /// <summary>The running Kiln and this game can lay rings on the ground at all.</summary>
    bool Available { get; }
    IGroundRingBatch Create(ReadOnlySpan<GroundRing> rings, WorldPosition middle);
}

internal interface IGroundRingBatch : IDisposable
{
    /// <summary>The last frame could draw it.</summary>
    bool CanDraw { get; }
    /// <summary>It can still come back (it ends with the client world).</summary>
    bool Live { get; }
    void Set(ReadOnlySpan<GroundRing> rings);
    void Place(WorldPosition middle, bool hidden);
}

/// <summary>The brush's rings laid on the ground itself, over every bump, where the game can: <see cref="Show"/> says whether they
/// are on screen, and the caller draws its own circle while they are not (an older Kiln, a game without an upscaler, the first
/// frame). Rings nobody asked for in a frame are hidden by <see cref="EndFrame"/>, and by <see cref="Tick"/> when no frames come.
/// Render thread; <see cref="Tick"/> and <see cref="Dispose"/> on any.</summary>
internal sealed class GroundRings(IGroundRingBackend backend, Func<long>? clock = null, Action<string, Exception>? warn = null) : IDisposable
{
    /// <summary>How long after a batch ended, or could not be made, the next one is tried.</summary>
    internal const long RetryMs = 1000;
    /// <summary>How long rings that just appeared may take: Kiln says whether it can draw them a frame or two later, and a circle for
    /// that moment would flash.</summary>
    internal const long WarmUpMs = 80;
    /// <summary>How long rings stay without a frame that asks for them.</summary>
    internal const long StaleMs = 1000;

    private readonly Lock gate = new();
    private IGroundRingBatch? batch;
    private GroundRing[] shown = [];
    private WorldPosition at;
    private long retryAt = long.MinValue, askedAt, appearedAt;
    private bool hidden, asked, off, drew = true; // drew: the last ones were drawn, or there were none yet

    /// <summary>Lays <paramref name="rings"/> around <paramref name="middle"/> for this frame. False while they can't be drawn: draw
    /// something else then.</summary>
    public bool Show(WorldPosition middle, ReadOnlySpan<GroundRing> rings)
    {
        lock (gate)
        {
            if (off) return false;
            try
            {
                long now = Now;
                if (batch is null)
                {
                    if (now < retryAt) return false;
                    retryAt = now + RetryMs;
                    if (!backend.Available) return false;
                    batch = backend.Create(rings, middle);
                    (shown, at, hidden, appearedAt) = (rings.ToArray(), middle, false, now);
                }
                else
                {
                    if (!rings.SequenceEqual(shown))
                    {
                        batch.Set(rings);
                        shown = rings.ToArray();
                    }
                    if (hidden) appearedAt = now;
                    if (hidden || at != middle)
                    {
                        batch.Place(middle, hidden: false);
                        (at, hidden) = (middle, false);
                    }
                }
                (asked, askedAt) = (true, now);
                if (batch.CanDraw) return drew = true;
                if (!batch.Live) Drop();
                else if (drew && now - appearedAt < WarmUpMs) return true;
                else drew = false;
            }
            catch (Exception e) when (e is not OutOfMemoryException) { GiveUp(e); }
            return false;
        }
    }

    /// <summary>After each frame's drawing, also one that drew no brush: rings not asked for go.</summary>
    public void EndFrame()
    {
        lock (gate)
        {
            bool keep = asked;
            asked = false;
            if (!keep) Hide();
        }
    }

    /// <summary>Each client tick: Kiln turns off a frame handler that stalls or throws too often, and would keep its last rings on
    /// screen.</summary>
    public void Tick()
    {
        lock (gate)
        {
            if (Now - askedAt >= StaleMs) Hide();
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            off = true;
            Drop();
        }
    }

    private long Now => clock?.Invoke() ?? Environment.TickCount64;

    private void Hide()
    {
        if (hidden || batch is null) return;
        try
        {
            batch.Place(at, hidden: true);
            hidden = true;
        }
        catch (Exception e) when (e is not OutOfMemoryException) { GiveUp(e); }
    }

    // The circle does the same job, so a fault here costs the ring's fit and never a frame.
    private void GiveUp(Exception e)
    {
        off = true;
        try { Drop(); }
        catch (Exception again) when (again is not OutOfMemoryException) { batch = null; }
        warn?.Invoke("the brush's ring can't lie on the ground; it is drawn as a circle", e);
    }

    private void Drop()
    {
        var was = batch;
        batch = null;
        was?.Dispose();
    }
}

/// <summary>Kiln's <c>Render.CreateRings</c> (since Kiln 0.2.0-dev.33.27, mod API 0.2.73). Shaper builds against 33.7 and runs on
/// every Kiln since, so it is looked up by name, once; an older Kiln has none and <see cref="Available"/> is false there.</summary>
internal sealed class KilnRingBackend : IGroundRingBackend
{
    // Over the hologram's faces: the ring is the edge of what they show.
    internal const int Priority = HologramLook.Priority + 1;

    private static readonly IGroundRingBackend? found = Find(typeof(Render));

    public bool Available => found?.Available == true;
    public IGroundRingBatch Create(ReadOnlySpan<GroundRing> rings, WorldPosition middle) =>
        found?.Create(rings, middle) ?? throw new NotSupportedException("this Kiln lays no rings on the ground");

    /// <summary>The rings of <paramref name="render"/>, or null unless everything used here is there with the types it needs. Never
    /// throws.</summary>
    internal static IGroundRingBackend? Find(Type render)
    {
        try
        {
            if (render.GetProperty("RingsAvailable", typeof(bool))?.GetMethod is not { IsStatic: true } available ||
                render.GetMethod("CreateRings", BindingFlags.Public | BindingFlags.Static) is not { } create ||
                create.GetParameters() is not [var records, var options, var name] || name.ParameterType != typeof(string) ||
                !records.ParameterType.IsGenericType || records.ParameterType.GetGenericTypeDefinition() != typeof(ReadOnlySpan<>)) return null;
            var made = typeof(Bound<,,>).MakeGenericType(records.ParameterType.GenericTypeArguments[0], options.ParameterType, create.ReturnType);
            return (IGroundRingBackend?)Activator.CreateInstance(made, available, create);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return null; }
    }

    // A span can't go through MethodInfo.Invoke, so the calls that take one are delegates over the running Kiln's own types.
    private sealed class Bound<TRing, TOptions, TBatch> : IGroundRingBackend where TRing : struct where TOptions : class where TBatch : class, IDisposable
    {
        private delegate TBatch CreateCall(ReadOnlySpan<TRing> rings, TOptions? options, string? name);
        private delegate WorldFaceBatchReason SetCall(TBatch batch, ReadOnlySpan<TRing> rings);

        private readonly Func<bool> available;
        private readonly CreateCall create;
        private readonly SetCall setRings;
        private readonly Func<TBatch, TOptions, WorldFaceBatchReason> setOptions;
        private readonly Func<TBatch, bool> canDraw;
        private readonly Func<TBatch, WorldFaceBatchState> state;
        private readonly ConstructorInfo ring;
        private readonly PropertyInfo origin, hidden, priority;

        public Bound(MethodInfo available, MethodInfo create)
        {
            this.available = available.CreateDelegate<Func<bool>>();
            this.create = create.CreateDelegate<CreateCall>();
            setRings = Method("SetRings", typeof(ReadOnlySpan<TRing>)).CreateDelegate<SetCall>();
            setOptions = Method("SetOptions", typeof(TOptions)).CreateDelegate<Func<TBatch, TOptions, WorldFaceBatchReason>>();
            canDraw = Getter<bool>("CanDraw");
            state = Getter<WorldFaceBatchState>("State");
            ring = typeof(TRing).GetConstructor([typeof(Vector3), typeof(float), typeof(Color), typeof(float), typeof(float)]) ?? throw new MissingMethodException();
            (origin, hidden, priority) = (Option<WorldPosition>("Origin"), Option<bool>("Hidden"), Option<int>("Priority"));
            // Tried now, so a Kiln with other rules is found out here and not in a frame.
            Rings([new(1, new Color(255, 255, 255, 255), 2)]);
            Options(default, hide: true);
        }

        public bool Available => available();
        public IGroundRingBatch Create(ReadOnlySpan<GroundRing> rings, WorldPosition middle) =>
            new Batch(this, create(Rings(rings), Options(middle, hide: false), "Shaper brush"));

        private static MethodInfo Method(string name, Type argument) =>
            typeof(TBatch).GetMethod(name, [argument]) ?? throw new MissingMethodException(typeof(TBatch).Name, name);
        private static Func<TBatch, T> Getter<T>(string name) =>
            typeof(TBatch).GetProperty(name, typeof(T))?.GetMethod?.CreateDelegate<Func<TBatch, T>>() ?? throw new MissingMemberException(typeof(TBatch).Name, name);
        private static PropertyInfo Option<T>(string name) =>
            typeof(TOptions).GetProperty(name, typeof(T)) is { CanWrite: true } p ? p : throw new MissingMemberException(typeof(TOptions).Name, name);

        private TRing[] Rings(ReadOnlySpan<GroundRing> rings)
        {
            var made = new TRing[rings.Length];
            for (int i = 0; i < made.Length; i++)
                made[i] = (TRing)ring.Invoke([Vector3.Zero, (float)rings[i].Radius, rings[i].Colour, rings[i].Width, 0f]);
            return made;
        }

        private TOptions Options(WorldPosition middle, bool hide)
        {
            var made = Activator.CreateInstance<TOptions>();
            origin.SetValue(made, middle);
            hidden.SetValue(made, hide);
            priority.SetValue(made, Priority);
            return made;
        }

        private sealed class Batch(Bound<TRing, TOptions, TBatch> calls, TBatch batch) : IGroundRingBatch
        {
            public bool CanDraw => calls.canDraw(batch);
            public bool Live => calls.state(batch) == WorldFaceBatchState.Live;
            public void Set(ReadOnlySpan<GroundRing> rings) => calls.setRings(batch, calls.Rings(rings));
            public void Place(WorldPosition middle, bool hidden) => calls.setOptions(batch, calls.Options(middle, hidden));
            public void Dispose() => batch.Dispose();
        }
    }
}
