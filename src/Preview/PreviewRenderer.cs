using System.Numerics;
using Kiln;
using KilnShaper.Protocol;

namespace KilnShaper.Preview;

/// <summary>Thin render seam: TestKit has no K4 fake, so host tests record these calls instead of claiming GPU coverage.</summary>
public interface IPreviewFaceBatch : IDisposable
{
    /// <summary>It still draws. Costs a call into Kiln: not for every frame.</summary>
    bool Live { get; }
    /// <summary>Costs a call into Kiln, and nothing at all once disposed.</summary>
    void Hide(bool hidden);
}
public interface IPreviewFaceBackend
{
    bool Available { get; }
    IPreviewFaceBatch Create(IReadOnlyList<WorldFace> faces, WorldFaceOptions options);
}
public sealed class KilnFaceBackend : IPreviewFaceBackend
{
    public bool Available => Render.FacesAvailable;
    public IPreviewFaceBatch Create(IReadOnlyList<WorldFace> faces, WorldFaceOptions options) =>
        new Batch(Render.CreateFaces(faces as WorldFace[] ?? faces.ToArray(), options));
    private sealed class Batch(WorldFaceBatch batch) : IPreviewFaceBatch
    {
        public bool Live => batch.State == WorldFaceBatchState.Live;
        public void Hide(bool hidden)
        {
            // The owner may have released it since this frame took its layers.
            try { batch.SetOptions(batch.Options with { Hidden = hidden }); }
            catch (ObjectDisposedException) { }
        }
        public void Dispose() => batch.Dispose();
    }
}

/// <summary>One preview, up to four colours and 50k faces altogether. Replacement and Esc always release the old GPU batches.
/// <para>The pages of a preview arrive a colour at a time. Each colour becomes a batch of its own, once: a later one never touches
/// the earlier ones. The owner builds and clears on its own thread; <see cref="Frame"/> runs on the render thread and takes the
/// finished layers as they are, so a frame never waits while 50k faces are being made.</para></summary>
public sealed class PreviewRenderer(IPreviewFaceBackend backend, Func<long>? clock = null) : IDisposable
{
    /// <summary>How often a frame asks whether a batch still draws (it ends with the client world).</summary>
    internal const long LiveCheckMs = 500;
    // How far a face may lie from its batch's origin (kiln.render keeps faces as floats).
    private const double NativeReach = 65536;

    // One colour's faces and their batch. The render thread alone uses what isn't readonly.
    private sealed class Layer(PreviewKind kind, WorldFace[] faces, IReadOnlyList<BuildSurfaceFace> cells, ulong mark, WorldPosition origin, WorldPosition grid, double cellSize,
        IPreviewFaceBatch? batch, bool hidden)
    {
        private bool hidden = hidden, ended = batch is null;
        private long checkAt;
        private volatile bool released; // by the owner, maybe while a frame still has this layer

        public PreviewKind Kind => kind;
        public WorldFace[] Faces => faces;
        /// <summary>The cell and the side of each face.</summary>
        public IReadOnlyList<BuildSurfaceFace> Cells => cells;
        /// <summary>What it shows, as one number (<see cref="Shows"/>).</summary>
        public ulong Mark => mark;
        public WorldPosition Origin => origin;
        public WorldPosition Grid => grid;
        public double CellSize => cellSize;

        /// <summary>Shows or hides the batch; true when the faces have to be drawn another way.</summary>
        public bool NeedsDrawing(bool hide, long now)
        {
            if (ended) return true;
            if (hide != hidden) batch!.Hide(hidden = hide);
            if (now >= checkAt)
            {
                checkAt = now + LiveCheckMs;
                ended = !batch!.Live && !released;
            }
            return ended;
        }

        public void Release()
        {
            released = true;
            batch?.Dispose();
        }
    }

    private sealed record Outline(WorldPosition Min, WorldPosition Max, Color Colour, Color Corners, bool WithCorners);

    private readonly Func<long> clock = clock ?? (static () => Environment.TickCount64);
    private volatile Layer[] layers = []; // in the order of their colours; replaced whole
    private volatile Outline? box;
    private volatile bool hidden;         // what the last frame asked for: a batch made while a menu is open starts hidden

    public uint Id { get; private set; }
    public int FaceCount
    {
        get
        {
            int n = 0;
            foreach (var layer in layers) n += layer.Faces.Length;
            return n;
        }
    }
    public int FallbackBudget { get; set; } = 2_000;
    /// <summary>Optional colour for each kind (s5-holo: the brush hologram's blue and red). Null: <see cref="SurfacePreview.Colour"/>.</summary>
    public Func<PreviewColour, Color>? Colours { get; init; }
    /// <summary>Optional change to the GPU batches' options (s5-holo: see-through where buried, its own priority). Null: the defaults.</summary>
    public Func<WorldFaceOptions, WorldFaceOptions>? Style { get; init; }
    public void Begin(uint id)
    {
        Clear(); Id = id;
    }
    /// <summary>Whether the preview currently draws a box with marked corners (a set-down copy or blueprint).</summary>
    internal bool HasCorners => box is { WithCorners: true };

    public void ShowBox(WorldPosition min, WorldPosition max, Color colour) => box = new(min, max, colour, default, false);

    /// <summary>Shows the preview's box with marked corners (a copy or blueprint).</summary>
    public void ShowBox(WorldPosition min, WorldPosition max, Color colour, Color corners) => box = new(min, max, colour, corners, true);
    public bool Add(ShaperPreview preview)
    {
        double size = preview.CellSize;
        var grid = preview.Origin;
        var given = preview.Faces;
        if (Id == 0 || preview.Id != Id || !Enum.IsDefined(preview.Kind) || !double.IsFinite(size) || size <= 0 || size > 1024 ||
            !Valid(grid.X) || !Valid(grid.Y) || !Valid(grid.Z)) return false;
        var now = layers;
        int others = 0;
        foreach (var layer in now)
        {
            if (layer.Grid != grid || layer.CellSize != size) return false;
            if (layer.Kind != preview.Kind) others += layer.Faces.Length;
        }
        if (given.Count > SurfacePreview.FaceLimit - others) return false;

        // Near its first face, so far-out worlds keep whole millimetres.
        var near = given.Count > 0 ? given[0].Cell : default;
        var origin = new WorldPosition(grid.X + near.X * size, grid.Y + near.Y * size, grid.Z + near.Z * size);
        if (!Valid(origin.X) || !Valid(origin.Y) || !Valid(origin.Z)) return false;
        var colour = Colours?.Invoke((PreviewColour)preview.Kind) ?? SurfacePreview.Colour((PreviewColour)preview.Kind);
        var faces = new WorldFace[given.Count];
        double reach = 0;
        for (int i = 0; i < faces.Length; i++)
        {
            var f = given[i];
            if ((uint)f.Direction > (uint)BuildFaceDirection.PositiveZ) return false;
            double x = ((long)f.Cell.X - near.X) * size, y = ((long)f.Cell.Y - near.Y) * size, z = ((long)f.Cell.Z - near.Z) * size;
            reach = Math.Max(reach, Math.Max(Math.Abs(x), Math.Max(Math.Abs(y), Math.Abs(z))));
            faces[i] = WorldFace.CellSide(new Vector3((float)x, (float)y, (float)z), (float)size, (WorldCellSide)f.Direction, colour);
        }

        bool hide = hidden;
        IPreviewFaceBatch? batch = null;
        if (faces.Length > 0 && reach + size <= NativeReach && backend.Available)
        {
            var options = new WorldFaceOptions { Depth = WorldFaceDepth.TestedOrPlain, Priority = 50 };
            options = Style?.Invoke(options) ?? options;
            // Where colours lie over each other the later kind is on top, whichever came first.
            batch = backend.Create(faces, options with { Origin = origin, Hidden = hide, Priority = options.Priority + (int)preview.Kind });
            if (!batch.Live) { batch.Dispose(); batch = null; }
        }
        Layer[] next = [.. now.Where(l => l.Kind != preview.Kind), new Layer(preview.Kind, faces, given, MarkOf(given), origin, grid, size, batch, hide)];
        layers = [.. next.OrderBy(l => l.Kind)];
        foreach (var layer in now)
            if (layer.Kind == preview.Kind) layer.Release();
        return true;
    }
    /// <summary>Whether <paramref name="colours"/> would draw the picture that is there already.</summary>
    internal bool Shows(IReadOnlyList<ShaperPreview> colours)
    {
        var now = layers;
        int left = 0;
        foreach (var layer in now) if (layer.Faces.Length > 0) left++;
        foreach (var colour in colours)
        {
            if (colour.Faces.Count == 0) continue;
            bool found = false;
            foreach (var layer in now)
                found |= layer.Kind == colour.Kind && layer.Grid == colour.Origin && layer.CellSize == colour.CellSize &&
                    layer.Faces.Length == colour.Faces.Count && layer.Mark == MarkOf(colour.Faces);
            if (!found) return false;
            left--;
        }
        return left == 0;
    }
    private static ulong MarkOf(IReadOnlyList<BuildSurfaceFace> faces)
    {
        ulong mark = 14695981039346656037;
        for (int i = 0; i < faces.Count; i++)
        {
            var f = faces[i];
            mark = (mark ^ (uint)f.Cell.X) * 1099511628211;
            mark = (mark ^ (uint)f.Cell.Y) * 1099511628211;
            mark = (mark ^ (uint)f.Cell.Z) * 1099511628211;
            mark = (mark ^ (uint)f.Direction) * 1099511628211;
        }
        return mark;
    }
    private static bool Valid(double v) => double.IsFinite(v) && Math.Abs(v) <= 1e9;

    /// <summary>Shows or hides the batches and hands the faces no batch draws to <paramref name="draw"/>, evenly thinned to
    /// <see cref="FallbackBudget"/>.</summary>
    internal int DrawFallback<T>(T state, Action<T, WorldFace, WorldPosition> draw, bool hudShown = true)
    {
        var shown = layers;
        bool hide = hidden = !hudShown;
        if (shown.Length == 0) return 0;
        long now = clock();
        int total = 0;
        foreach (var layer in shown)
            if (layer.NeedsDrawing(hide, now)) total += layer.Faces.Length;
        if (!hudShown || total == 0) return 0;
        int n = Math.Min(Math.Clamp(FallbackBudget, 0, SurfacePreview.FaceLimit), total), drawn = 0, before = 0;
        foreach (var layer in shown)
        {
            if (!layer.NeedsDrawing(hide, now)) continue;
            for (; drawn < n && (int)((long)drawn * total / n) - before is var i && i < layer.Faces.Length; drawn++)
                draw(state, layer.Faces[i], layer.Origin);
            before += layer.Faces.Length;
        }
        return drawn;
    }

    /// <summary>Render thread, without the owner's lock.</summary>
    public void Frame(RenderFrameEvent frame) => Draw(WorldCanvas.Of(frame), frame.PlayHudShown);

    internal void Draw(WorldCanvas world, bool hudShown)
    {
        if (world.Overhead) DrawOverhead(world, hudShown);
        else DrawFallback(world, static (canvas, face, origin) => canvas.Fill(face, origin), hudShown);
        if (box is { } b && hudShown)
        {
            if (b.WithCorners)
                AimDrawer.CopyBox(world, b.Min, b.Max, b.Colour, b.Corners, TargetLook.PreviewBoxLine,
                    AimDrawer.CopyBracketThickness(b.Min, b.Max), AimDrawer.CopyBig(b.Min, b.Max) ? TargetLook.CopyCornerDot : 0);
            else world.Box(b.Min, b.Max, b.Colour);
        }
    }

    // ---- over Plan View's picture ----

    private const int NoRow = int.MinValue;
    private volatile int groundRow = NoRow;
    /// <summary>The row of cells the player aimed at or marked. Over Plan View's picture, where the ground hides nothing, what lies below
    /// it is drawn faintly. Null: nothing is.</summary>
    public int? GroundRow { get => groundRow is var row && row == NoRow ? null : row; set => groundRow = value ?? NoRow; }

    // The faces that look at the camera, the farthest first, in their shades. Made again for another preview and when the camera has
    // clearly moved. The render thread alone uses it.
    private (WorldFace Face, WorldPosition Origin)[] ordered = [];
    private double[] depths = [];
    private int orderedCount, orderedRow, orderedBudget;
    private Layer[]? orderedOf;
    private WorldPosition orderedFrom;
    private double orderedReach; // how far the camera may move until then
    /// <summary>How often the faces were put in order (tests).</summary>
    internal int Orderings { get; private set; }

    /// <summary>Kiln's batches look through the player's own camera, so here the faces are drawn by hand: from far to near, so what is on
    /// top covers what is below it, and the sides darker than the tops.</summary>
    private void DrawOverhead(WorldCanvas world, bool hudShown)
    {
        var shown = layers;
        hidden = true;
        long now = clock();
        foreach (var layer in shown) layer.NeedsDrawing(hide: true, now);
        if (shown.Length == 0) { orderedOf = null; orderedCount = 0; }
        if (!hudShown || shown.Length == 0 || !world.Eye(out var eye)) return;
        int row = groundRow, budget = Math.Clamp(FallbackBudget, 0, SurfacePreview.FaceLimit);
        if (!ReferenceEquals(orderedOf, shown) || row != orderedRow || budget != orderedBudget || Apart(eye, orderedFrom) > orderedReach * orderedReach)
            Order(shown, eye, row, budget);
        for (int i = 0; i < orderedCount; i++) world.Fill(ordered[i].Face, ordered[i].Origin);
    }

    private void Order(Layer[] shown, WorldPosition eye, int row, int budget)
    {
        (orderedOf, orderedFrom, orderedRow, orderedBudget) = (shown, eye, row, budget);
        Orderings++;
        int total = 0;
        foreach (var layer in shown)
            for (int i = 0; i < layer.Faces.Length; i++)
                if (LooksAt(layer, i, eye, out _)) total++;
        int n = Math.Min(budget, total), seen = 0;
        if (ordered.Length < n) { ordered = new (WorldFace, WorldPosition)[n]; depths = new double[n]; }
        orderedCount = 0;
        double nearest = double.PositiveInfinity;
        for (int l = 0; l < shown.Length; l++)
        {
            var layer = shown[l];
            for (int i = 0; i < layer.Faces.Length; i++)
            {
                if (!LooksAt(layer, i, eye, out double away)) continue;
                // Evenly thinned to the budget.
                bool take = (long)seen * n / total != (long)(seen + 1) * n / total;
                seen++;
                if (!take) continue;
                nearest = Math.Min(nearest, away);
                // Where two colours lie on one side, the later kind is on top.
                depths[orderedCount] = l * 1e-7 - away;
                var f = layer.Faces[i];
                ordered[orderedCount++] = (new(f.Corner, f.EdgeU, f.EdgeV, Shade(f.Color, layer.Cells[i], row)), layer.Origin);
            }
        }
        Array.Sort(depths, ordered, 0, orderedCount);
        orderedReach = orderedCount == 0 ? 0 : Math.Sqrt(nearest) * TargetLook.PlanCameraShare;
    }

    /// <summary>The face's front is toward the camera; <paramref name="away"/>: how far off its middle is, squared.</summary>
    private static bool LooksAt(Layer layer, int i, WorldPosition eye, out double away)
    {
        var f = layer.Faces[i];
        var middle = f.Corner + (f.EdgeU + f.EdgeV) / 2;
        double x = eye.X - layer.Origin.X - middle.X, y = eye.Y - layer.Origin.Y - middle.Y, z = eye.Z - layer.Origin.Z - middle.Z;
        away = x * x + y * y + z * z;
        return layer.Cells[i].Direction switch
        {
            BuildFaceDirection.NegativeX => x < 0, BuildFaceDirection.PositiveX => x > 0,
            BuildFaceDirection.NegativeY => y < 0, BuildFaceDirection.PositiveY => y > 0,
            BuildFaceDirection.NegativeZ => z < 0, _ => z > 0,
        };
    }

    internal static Color Shade(Color colour, in BuildSurfaceFace face, int row)
    {
        float light = face.Direction switch
        {
            BuildFaceDirection.PositiveY => 1,
            BuildFaceDirection.NegativeX or BuildFaceDirection.PositiveX => TargetLook.PlanSideX,
            BuildFaceDirection.NegativeZ or BuildFaceDirection.PositiveZ => TargetLook.PlanSideZ,
            _ => TargetLook.PlanUnder,
        };
        float strength = face.Cell.Y < row ? TargetLook.PlanStrength * TargetLook.PlanBelow : TargetLook.PlanStrength;
        return new((byte)(colour.R * light), (byte)(colour.G * light), (byte)(colour.B * light), (byte)Math.Clamp(colour.A * strength, 0, 255));
    }

    private static double Apart(WorldPosition a, WorldPosition b)
    {
        double x = a.X - b.X, y = a.Y - b.Y, z = a.Z - b.Z;
        return x * x + y * y + z * z;
    }

    public void Clear()
    {
        var old = layers;
        layers = []; box = null; Id = 0;
        foreach (var layer in old) layer.Release();
    }
    public void Dispose() => Clear();
}
