using System.Collections.Concurrent;
using System.IO.Compression;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Kiln;
using Kiln.TestKit;
using KilnShaper.Client;
using KilnShaper.Operations;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using FakeWorld = KilnShaper.Tests.Fakes.FakeWorld;

namespace KilnShaper.Tests.ScreenPictures;

/// <summary>The offline drawing library (build-shim.sh): Kiln's real kiln.ui, kiln.ui.theme/widgets/chrome and kiln.render code
/// on real Dear ImGui, drawn to pixels in memory. One window size per process.</summary>
internal static unsafe class ScreenLibrary
{
    private static nint lib;
    private static delegate* unmanaged[Cdecl]<int, byte*> frame;
    private static delegate* unmanaged[Cdecl]<float, float, int, void> mouse;
    private static delegate* unmanaged[Cdecl]<int> ready;
    private static delegate* unmanaged[Cdecl]<byte*, int, int> windows;
    private static delegate* unmanaged[Cdecl]<double, double, double, float, float, float, float, float, double, int, int, void> camera;
    public static int Width { get; private set; }
    public static int Height { get; private set; }

    private static nint Export(string name) => NativeLibrary.GetExport(lib, name);

    /// <summary>Opens the library and gives its tables to Kiln (the test kit's backend), before a harness or Kiln.Ui asks.</summary>
    public static void Open(string path, int width, int height)
    {
        (Width, Height) = (width, height);
        lib = NativeLibrary.Load(path);
        frame = (delegate* unmanaged[Cdecl]<int, byte*>)Export("kiln_preview_frame");
        mouse = (delegate* unmanaged[Cdecl]<float, float, int, void>)Export("kiln_preview_mouse");
        ready = (delegate* unmanaged[Cdecl]<int>)Export("kiln_preview_theme_ready");
        windows = (delegate* unmanaged[Cdecl]<byte*, int, int>)Export("shaper_windows");
        camera = (delegate* unmanaged[Cdecl]<double, double, double, float, float, float, float, float, double, int, int, void>)Export("shaper_camera");
        // no game data: a free serif at the game's text widths and grey stand-ins for the game's art
        ((delegate* unmanaged[Cdecl]<byte*, int>)Export("kiln_preview_theme_data"))(null);
        var ui = ((delegate* unmanaged[Cdecl]<int, int, float, byte*, byte*, nint>)Export("kiln_preview_open"))(width, height, 1, null, null);
        var service = (delegate* unmanaged[Cdecl]<byte*, nint>)Export("kiln_preview_service");
        var kit = Kit("Kiln.TestKit.KitBackend").GetProperty("Instance", Any)!.GetValue(null)!;
        void Register(string name, nint table) => kit.GetType().GetMethod("RegisterTable", Any)!.Invoke(kit, [name, table]);
        Register("kiln.ui", ui);
        foreach (string name in new[] { "kiln.ui.theme", "kiln.ui.widgets", "kiln.ui.chrome" })
            fixed (byte* p = Encoding.UTF8.GetBytes(name + "\0"))
                if (service(p) is var t && t != 0) Register(name, t);
        Register("kiln.client", ClientTable.Make());
        UiType("UiNative").GetMethod("ResetForTests", Any)!.Invoke(null, null);
        // the kit has a fake kiln.render that draws nothing: Kiln.Ui's own lookup is pointed at the real one instead
        nint render = ((delegate* unmanaged[Cdecl]<nint>)Export("shaper_render_table"))();
        UiType("RenderNative").GetField("_tableAddress", Any)!.SetValue(null, new Lazy<nint>(() => render));
    }

    public const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    public static Type UiType(string name) => typeof(Ui).Assembly.GetType("Kiln." + name, throwOnError: true)!;
    private static Type Kit(string name) => typeof(KilnHarness).Assembly.GetType(name, throwOnError: true)!;

    public static byte* Frame() => frame(0);
    public static void Mouse(float x, float y, bool left) => mouse(x, y, left ? 1 : 0);
    public static bool Ready => ready() != 0;

    public static void Camera(Vector3 at, Vector3 to, float fovDegrees, double ground)
    {
        var f = Vector3.Normalize(to - at);
        float yaw = MathF.Atan2(f.X, f.Z), pitch = -MathF.Asin(f.Y);
        var q = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, pitch);
        camera(at.X, at.Y, at.Z, q.X, q.Y, q.Z, q.W, fovDegrees * MathF.PI / 180, ground, Width, Height);
    }

    public static string Windows()
    {
        var buf = new byte[65536];
        fixed (byte* p = buf) return Encoding.UTF8.GetString(buf, 0, windows(p, buf.Length));
    }

    public static void WritePng(string path, byte* rgba, int w, int h)
    {
        using var file = File.Create(path);
        file.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        void Chunk(string type, ReadOnlySpan<byte> data)
        {
            var body = new byte[4 + data.Length];
            Encoding.ASCII.GetBytes(type, body);
            data.CopyTo(body.AsSpan(4));
            Span<byte> n = stackalloc byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(n, data.Length); file.Write(n);
            file.Write(body);
            uint crc = 0xFFFFFFFF;
            foreach (byte b in body) { crc ^= b; for (int i = 0; i < 8; i++) crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1; }
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(n, ~crc); file.Write(n);
        }
        Span<byte> head = stackalloc byte[13];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(head, w);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(head[4..], h);
        head[8] = 8; head[9] = 2; // 8-bit RGB
        Chunk("IHDR", head);
        var rows = new byte[h * (1 + w * 3)];
        for (int y = 0, o = 0; y < h; y++)
        {
            rows[o++] = 0;
            byte* s = rgba + (long)y * w * 4;
            for (int x = 0; x < w; x++, s += 4) { rows[o++] = s[0]; rows[o++] = s[1]; rows[o++] = s[2]; }
        }
        using var packed = new MemoryStream();
        using (var z = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true)) z.Write(rows);
        Chunk("IDAT", packed.ToArray());
        Chunk("IEND", []);
    }
}

/// <summary>kiln.client as a hosting player's game answers it: a client in its own world. The stage steps its tick.</summary>
internal static unsafe class ClientTable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct State { public uint Size, Side, Session, Generation, LocalPlayer, Flags, ClientSession, ServerSession; public ulong ClientSteps, ServerSteps; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Tick { public uint Size, WorldKind; public ulong Step; public uint Clock, ClockDelta; public long ClockPeriod; public double WallDeltaMs; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Table
    {
        public uint Size, Version;
        public delegate* unmanaged[Cdecl]<State*, int> State;
        public delegate* unmanaged[Cdecl]<ulong, int, delegate* unmanaged[Cdecl]<Tick*, void*, void>, void*, ulong*, int> SubscribeTick;
        public delegate* unmanaged[Cdecl]<ulong, int> Unsubscribe;
        public delegate* unmanaged[Cdecl]<ulong, delegate* unmanaged[Cdecl]<void*, void>, void*, int> Post;
        public delegate* unmanaged[Cdecl]<byte> OnClientThread;
        public delegate* unmanaged[Cdecl]<nuint> ClientWorld;
    }

    public const uint Player = 7;
    private static readonly List<(nint Fn, nint User)> ticks = [];
    private static ulong steps;

    public static nint Make()
    {
        var t = (Table*)NativeMemory.AllocZeroed((nuint)sizeof(Table));
        *t = new Table { Size = (uint)sizeof(Table), Version = 1, State = &ReadState, SubscribeTick = &Subscribe, Unsubscribe = &Unsubscribe,
            Post = &Post, OnClientThread = &OnClientThread, ClientWorld = &ClientWorld };
        return (nint)t;
    }

    public static void Step()
    {
        var t = new Tick { Size = (uint)sizeof(Tick), WorldKind = 1, Step = ++steps, Clock = (uint)(steps * 16), ClockDelta = 16, ClockPeriod = 1000, WallDeltaMs = 16.7 };
        foreach (var (fn, user) in ticks.ToArray()) ((delegate* unmanaged[Cdecl]<Tick*, void*, void>)fn)(&t, (void*)user);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int ReadState(State* s)
    {
        *s = new State { Size = (uint)sizeof(State), Side = 1, Session = 2, Generation = 1, LocalPlayer = Player, Flags = 1, ClientSession = 1, ServerSession = 1, ClientSteps = steps, ServerSteps = steps };
        return 0;
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int Subscribe(ulong owner, int phase, delegate* unmanaged[Cdecl]<Tick*, void*, void> fn, void* user, ulong* handle)
    {
        ticks.Add(((nint)fn, (nint)user));
        if (handle != null) *handle = (ulong)ticks.Count;
        return 0;
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int Unsubscribe(ulong handle) => 0;
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int Post(ulong owner, delegate* unmanaged[Cdecl]<void*, void> fn, void* user) { fn(user); return 0; }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte OnClientThread() => 1;
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nuint ClientWorld() => 0;
}

/// <summary>Shaper's real request pipeline and operations over the tests' pretend world: it answers the client as a server
/// would, one tick later. <see cref="Script"/> answers what only the game knows (its materials, its props).</summary>
internal sealed class ScreenServer : IShaperTransport, IShaperReplies
{
    public static readonly EntityId Me = new(ClientTable.Player);
    public FakeWorld World { get; } = new();
    public FakeGuard Guard { get; } = new();
    public FakeLocator Locator { get; } = new();
    public FakeWater Water { get; } = new();
    public ShaperServerSettings Settings { get; } = new();
    public OperationRegistry Registry { get; } = new();
    public ShaperServices Services { get; }
    public RequestPipeline Pipeline { get; }
    public Func<ShaperRequest, object?>? Script { get; set; }
    /// <summary>More in an operation's answer: what the pretend world has none of (chests with items).</summary>
    public Func<ShaperRequest, ShaperArgs, ShaperArgs>? Also { get; set; }
    public List<string> Log { get; } = [];
    private void Note(string line) { lock (Log) Log.Add(line); }
    private readonly ConcurrentQueue<ShaperRequest> asked = new();
    private readonly ConcurrentQueue<object> answers = new();

    public ScreenServer()
    {
        Services = new ShaperServices(World, Guard, Locator, () => Settings, Registry, log: Note) { Water = Water };
        KilnShaper.Adapters.CoreSelection.Register(); // as the mod does when it loads: every area shape, not just boxes
        var nodes = new FakePermissions();
        nodes.Grant(Me, [.. ShaperNodes.All.Select(n => n.Node)]);
        Pipeline = new RequestPipeline(Services, new ShaperPolicy(nodes, () => Settings), this);
        Registry.Discover(Services, failed: (t, e) => Note($"{t.Name}: {e.Message}"));
        ShaperStubs.RegisterMissing(Registry);
    }

    public bool CanSend => true;
    public void Language(string language) => Pipeline.SetLanguage(Me, language);
    public void Hello(ShaperHello hello) => answers.Enqueue(new ShaperWelcome(ShaperProtocol.Version, Pipeline.Grant(Me), World.CellSize, World.Origin));
    public void Request(ShaperRequest request) => asked.Enqueue(request);
    public void Cancel(uint id) => Pipeline.Cancel(Me, id);
    public void Progress(EntityId player, ShaperProgress progress) => answers.Enqueue(progress);
    public void Preview(EntityId player, ShaperPreviewPage page) => answers.Enqueue(page);
    public void Selection(EntityId player, ShaperSelectionState state) => answers.Enqueue(state);
    public void Say(object answer) => answers.Enqueue(answer);
    public bool Idle => asked.IsEmpty && answers.IsEmpty;

    public void Pump(ShaperClient client)
    {
        while (answers.TryDequeue(out var a)) client.Receive(a);
        while (asked.TryDequeue(out var r))
        {
            if (Script?.Invoke(r) is { } said) answers.Enqueue(said);
            else _ = Answer(r);
        }
    }

    private async Task Answer(ShaperRequest r)
    {
        try
        {
            var o = await Pipeline.Submit(new ShaperCaller(Me, "Ada", 7), r);
            Note($"{r.Op} {r.Flags}: {(o.Ok ? "ok" : o.Code.ToString())} {o.Text}");
            var data = o.Ok ? WithCopySize(Also is { } also ? also(r, o.Data ?? new()) : o.Data) : o.Data;
            answers.Enqueue(o.Ok ? new ShaperResult(r.Id, r.Op, true, o.CellsChanged, o.JournalId, o.Text, data ?? ShaperArgs.Empty)
                : new ShaperRefusal(r.Id, r.Op, o.Code, o.Text, Data: data));
        }
        catch (Exception e) { Note($"{r.Op}: {e}"); }
    }

    // Mirrors ShaperServer.WithCopySize so the client learns the copy's real box in screen pictures too.
    private ShaperArgs? WithCopySize(ShaperArgs? data)
    {
        if (!Pipeline.TryGetState(Me, out var state)) return data;
        string size = (state.Clipboard as KilnShaper.Ops.ClipboardStore)?.Value is { Bounds: var b }
            ? ShaperArgs.FormatCell(new(b.SizeX, b.SizeY, b.SizeZ)) : "none";
        if (size == (state.CopySizeSaid ?? "none")) return data;
        state.CopySizeSaid = size;
        var said = new ShaperArgs();
        if (data is not null) foreach (var (key, value) in data.Items) said.Set(key, value);
        return said.Set(ShaperProtocol.CopySizeKey, size);
    }
}

/// <summary>Shaper mode's input without the game: a picture presses the keys.</summary>
internal sealed class ScreenInput(ToolInputOptions options) : IModeInput
{
    public ToolInputOptions Options { get; } = options;
    public HashSet<uint> Down { get; } = [];
    public bool Ok => true;
    public string? Reason => null;
    public bool Active { get; private set; } = true;
    public bool IsDown(uint code) => Active && Down.Contains(code);
    public void Dispose() { if (!Active) return; Active = false; Down.Clear(); Options.OnEnd?.Invoke(ToolInputEnd.Closed); }
    public void Key(uint key, bool down)
    {
        if (down) Down.Add(key); else Down.Remove(key);
        Options.OnKey?.Invoke(new KeyPress(key, 0, KeyMods.None, down, false, false, false));
    }
}
