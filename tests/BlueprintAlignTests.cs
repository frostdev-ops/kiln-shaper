using System.Numerics;
using System.Reflection;
using Kiln;
using Kiln.TestKit;
using KilnShaper.Client;
using KilnShaper.Panel;
using KilnShaper.PlanView;
using KilnShaper.Preview;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>Helpers for large copies and blueprints: always-visible box with scaled corners, and lining up the next piece
/// beside or on top of the one placed last.</summary>
public sealed class BlueprintAlignTests
{
    private static readonly CellBox Piece10 = new(20, 10, 30, 10, 8, 6); // X:[20..29], Y:[10..17], Z:[30..35]
    private static readonly ShaperGrid Grid = new(.5, default);
    private static readonly ShaperSelectionState NoSelection = new(0, null, null, null, 0);

    private static ShaperPanel Panel(PanelSessionTests.Session session, Func<long>? clock = null, Func<ShaperFace?>? look = null) =>
        new(session) { Clock = clock ?? (() => 1_000), EscapeToast = _ => { }, WedgeLook = look ?? (() => ShaperFace.South) };

    private static AimToolState Look(ShaperPanel panel) => ((IAimLookTool)panel.ArmedTool!).AimLook;

    private static void Click(ShaperPanel panel, CellPos at) =>
        panel.ArmedTool!.Primary(new(at, false, KeyMods.None, false));

    private static void ReadyPaste(PanelSessionTests.Session session, ShaperPanel panel, uint id, bool inParts = false)
    {
        if (!inParts) session.Surface(id, 1);
        var data = new ShaperArgs().Set("preview.token", "plan-" + id);
        if (inParts) data.Set("parts", 4);
        session.AnswerWith(id, "paste", "Ready", data);
        panel.Tick();
        Assert.Equal(PreviewPhase.Ready, panel.State.Phase);
    }

    private static uint PlacePiece(PanelSessionTests.Session session, ShaperPanel panel, CellPos at, long journalId, ref long now)
    {
        Click(panel, at);
        uint previewId = session.Sent[^1].Id;
        ReadyPaste(session, panel, previewId);
        now += ShaperPanel.SeenMs;
        Assert.True(panel.Apply());
        uint applyId = session.Sent[^1].Id;
        session.AnswerAs(applyId, "paste", journalId, "Pasted.");
        panel.Tick();
        return applyId;
    }

    private static CameraVisualSnapshot CameraLookingAt(WorldPosition eye, WorldPosition focus) =>
        new(CameraPose.LookAt(eye, focus, Vector3.UnitY), 60, 16f / 9f, .1f, 500, 10, 10, 1, TimeSpan.FromMilliseconds(2));

    private static WorldCanvas CanvasOf(IPlanDrawSink sink, CameraVisualSnapshot view) =>
        new(sink, ViewLens.Of(view, PlanViewport.Full(1920, 1080)), 1);

    private sealed class RecordingSink : IPlanDrawSink
    {
        public List<(Vector2 A, Vector2 B, Color Color)> Lines { get; } = [];
        public List<(PlanRect Rect, Color Color, bool Filled)> Rects { get; } = [];
        public List<(Vector2[] Points, Color Color)> Polygons { get; } = [];
        public List<(Vector2 Pos, string Text, Color Color)> Texts { get; } = [];
        public void Line(Vector2 a, Vector2 b, Color color, float thickness = 1.5f) => Lines.Add((a, b, color));
        public void Rect(float x0, float y0, float x1, float y1, Color color, float thickness = 1.5f, float rounding = 0) => Rects.Add((new(x0, y0, x1 - x0, y1 - y0), color, false));
        public void FillRect(float x0, float y0, float x1, float y1, Color color, float rounding = 0) => Rects.Add((new(x0, y0, x1 - x0, y1 - y0), color, true));
        public void FillPolygon(ReadOnlySpan<Vector2> points, Color color) => Polygons.Add((points.ToArray(), color));
        public void Circle(float x, float y, float radius, Color color, float thickness = 1.5f, int segments = 24) { }
        public void FillCircle(float x, float y, float radius, Color color, int segments = 20) { }
        public void Text(float x, float y, string text, Color color, float size, TextAlign align = TextAlign.Left, TextStyle style = TextStyle.Shadow, bool middle = false) => Texts.Add((new(x, y), text, color));
        public float MeasureTextWidth(string text, float size) => text.Length * size * 0.55f;
    }

    private sealed class DummyBatch(WorldFaceOptions options) : IPreviewFaceBatch
    {
        public bool Live => !Disposed;
        public bool Disposed { get; private set; }
        public bool Hidden { get; private set; } = options.Hidden;
        public void Hide(bool hidden) => Hidden = hidden;
        public void Dispose() => Disposed = true;
    }

    private sealed class DummyBackend(bool available = false) : IPreviewFaceBackend
    {
        public bool Available { get; set; } = available;
        public IPreviewFaceBatch Create(IReadOnlyList<WorldFace> faces, WorldFaceOptions options) => new DummyBatch(options);
    }

    // ---- Helper 2: pure alignment rule ----

    [Fact]
    public void Switch_off_matches_free_placement_exactly()
    {
        var copy = new CellBox(0, 0, 0, 10, 8, 6);
        var aim = new CellPos(31, 10, 32); // right beside Piece10 on East
        var off = AimShape.OfCopy(copy, ShaperFace.South, lift: 3);
        var expected = AimShape.OfCopy(copy, ShaperFace.South, lift: 3, alignTo: null, alignLift: 99);
        Assert.Equal(off.Box(aim), expected.Box(aim));
        Assert.Equal(new CellBox(27, 13, 32, 10, 8, 6), off.Box(aim, out var side));
        Assert.Null(side);
    }

    [Theory]
    [InlineData(19, 25, 32, ShaperFace.West, 10, 10, 30)]  // 1 cell west (aim Y=25 ignored -> L.Y=10)
    [InlineData(8, 2, 30, ShaperFace.West, 10, 10, 30)]    // exact S+2 = 12 cells west of X=20
    [InlineData(30, 5, 33, ShaperFace.East, 30, 10, 30)]   // 1 cell east
    [InlineData(41, 40, 35, ShaperFace.East, 30, 10, 30)]  // exact S+2 = 12 cells east of X=29 (29+12=41)
    [InlineData(24, 1, 29, ShaperFace.South, 20, 10, 24)]  // 1 cell south
    [InlineData(20, 99, 22, ShaperFace.South, 20, 10, 24)] // exact S+2 = 8 cells south of Z=30
    [InlineData(29, 0, 36, ShaperFace.North, 20, 10, 36)]  // 1 cell north
    [InlineData(25, 10, 43, ShaperFace.North, 20, 10, 36)] // exact S+2 = 8 cells north of Z=35 (35+8=43)
    public void Aiming_beside_any_of_the_four_sides_touches_without_gap_or_overlap_and_ignores_aim_Y(
        int ax, int ay, int az, ShaperFace expectedSide, int ex, int ey, int ez)
    {
        var shape = AimShape.OfCopy(new(0, 0, 0, 10, 8, 6), ShaperFace.West, lift: 5, alignTo: Piece10, alignLift: 0);
        var box = shape.Box(new(ax, ay, az), out var side);
        Assert.Equal(expectedSide, side);
        Assert.Equal(new CellBox(ex, ey, ez, 10, 8, 6), box);
    }

    [Theory]
    [InlineData(7, 10, 32)]  // S+3 = 13 west of X=20
    [InlineData(42, 10, 32)] // S+3 = 13 east of X=29
    [InlineData(24, 10, 21)] // S+3 = 9 south of Z=30
    [InlineData(24, 10, 44)] // S+3 = 9 north of Z=35
    [InlineData(19, 10, 29)] // diagonal SW
    [InlineData(30, 10, 36)] // diagonal NE
    [InlineData(19, 10, 36)] // diagonal NW
    [InlineData(30, 10, 29)] // diagonal SE
    public void Past_the_side_reach_or_on_a_diagonal_falls_back_to_free_placement(int ax, int ay, int az)
    {
        var copy = new CellBox(0, 0, 0, 10, 8, 6);
        var aligned = AimShape.OfCopy(copy, ShaperFace.South, lift: 2, alignTo: Piece10, alignLift: 0);
        var free = AimShape.OfCopy(copy, ShaperFace.South, lift: 2);
        var box = aligned.Box(new(ax, ay, az), out var side);
        Assert.Null(side);
        Assert.Equal(free.Box(new(ax, ay, az)), box);
    }

    [Theory]
    [InlineData(20, 10, 30)] // bottom corner (aim.Y == L.Y)
    [InlineData(25, 17, 33)] // top surface
    [InlineData(29, 40, 35)] // high above top
    public void Aiming_at_the_last_piece_at_or_above_its_bottom_sets_the_next_piece_on_top(int ax, int ay, int az)
    {
        var shape = AimShape.OfCopy(new(0, 0, 0, 10, 8, 6), ShaperFace.South, lift: 0, alignTo: Piece10, alignLift: 0);
        var box = shape.Box(new(ax, ay, az), out var side);
        Assert.Equal(ShaperFace.Up, side);
        Assert.Equal(new CellBox(20, 18, 30, 10, 8, 6), box);
    }

    [Fact]
    public void Aiming_under_the_last_piece_places_freely()
    {
        var copy = new CellBox(0, 0, 0, 10, 8, 6);
        var aligned = AimShape.OfCopy(copy, ShaperFace.South, lift: 0, alignTo: Piece10, alignLift: 0);
        var free = AimShape.OfCopy(copy, ShaperFace.South, lift: 0);
        var aim = new CellPos(24, 9, 32); // aim.Y < L.Y (10)
        Assert.Equal(free.Box(aim), aligned.Box(aim, out var side));
        Assert.Null(side);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(100)]
    public void Equal_sizes_always_snap_fully_along_the_shared_side_for_odd_and_even_widths(int size)
    {
        var last = new CellBox(10, 0, 20, size, 4, size);
        var shape = AimShape.OfCopy(new(0, 0, 0, size, 4, size), ShaperFace.South, lift: 0, alignTo: last, alignLift: 0);
        foreach (int offset in new[] { 0, size / 2, size - 1 })
        {
            var east = shape.Box(new(10 + size, 0, 20 + offset), out var eastSide);
            Assert.Equal(ShaperFace.East, eastSide);
            Assert.Equal(new CellBox(10 + size, 0, 20, size, 4, size), east);

            var top = shape.Box(new(10 + offset, 0, 20 + size - 1 - offset), out var topSide);
            Assert.Equal(ShaperFace.Up, topSide);
            Assert.Equal(new CellBox(10, 4, 20, size, 4, size), top);
        }
    }

    [Fact]
    public void Smaller_piece_snaps_near_either_end_and_slides_freely_in_the_middle()
    {
        // L along Z is [10..29] (size 20). New piece has s=4 (lo=10, hi=26, half=2, free=aim-1).
        var last = new CellBox(0, 0, 10, 8, 4, 20);
        var shape = AimShape.OfCopy(new(0, 0, 0, 4, 4, 4), ShaperFace.South, lift: 0, alignTo: last, alignLift: 0);

        Assert.Equal(10, shape.Box(new(8, 0, 10), out _)!.Value.Z); // free=9, dist to lo=1 <= 2 -> snaps to 10
        Assert.Equal(10, shape.Box(new(8, 0, 13), out _)!.Value.Z); // free=12, dist to lo=2 <= 2 -> snaps to 10
        Assert.Equal(13, shape.Box(new(8, 0, 14), out _)!.Value.Z); // free=13, dist to lo=3 > 2 -> free=13
        Assert.Equal(19, shape.Box(new(8, 0, 20), out _)!.Value.Z); // middle -> free=19
        Assert.Equal(23, shape.Box(new(8, 0, 24), out _)!.Value.Z); // free=23, dist to hi=3 > 2 -> free=23
        Assert.Equal(26, shape.Box(new(8, 0, 25), out _)!.Value.Z); // free=24, dist to hi=2 <= 2 -> snaps to 26
        Assert.Equal(26, shape.Box(new(8, 0, 29), out _)!.Value.Z); // free=28, dist to hi=2 <= 2 -> snaps to 26
    }

    [Fact]
    public void Larger_piece_against_a_small_last_piece_snaps_to_nearer_end_and_breaks_ties_low()
    {
        // L along Z is [10..13] (size 4). New piece has s=10 (lo=10, hi=4, half=5, free=aim-4).
        var last = new CellBox(0, 0, 10, 4, 4, 4);
        var shape = AimShape.OfCopy(new(0, 0, 0, 6, 4, 10), ShaperFace.South, lift: 0, alignTo: last, alignLift: 0);
        // aim=10 -> free=6, dLo=4, dHi=2 -> snaps to hi=4 (flush on high end 13)
        Assert.Equal(4, shape.Box(new(4, 0, 10), out _)!.Value.Z);
        // aim=11 -> free=7, dLo=3, dHi=3 (exact tie!) -> snaps to lo=10
        Assert.Equal(10, shape.Box(new(4, 0, 11), out _)!.Value.Z);
        // aim=13 -> free=9, dLo=1, dHi=5 -> snaps to lo=10 (flush on low end 10)
        Assert.Equal(10, shape.Box(new(4, 0, 13), out _)!.Value.Z);
    }

    [Fact]
    public void Negative_coordinates_and_turned_copies_align_cleanly()
    {
        var last = new CellBox(-30, -12, -20, 10, 6, 4); // X:[-30..-21], Y:[-12..-7], Z:[-20..-17]
        var turned = new CellBox(0, 0, 0, 4, 6, 10);     // rotated 90 degrees: sx=4, sz=10
        var shape = AimShape.OfCopy(turned, ShaperFace.East, lift: 0, alignTo: last, alignLift: 0);

        // West reach is sx+2 = 6 cells west of -30 -> [-36..-31]
        Assert.Equal(new CellBox(-34, -12, -20, 4, 6, 10), shape.Box(new(-36, -50, -17), out var westSide));
        Assert.Equal(ShaperFace.West, westSide);
        shape.Box(new(-37, -12, -17), out var westFar);
        Assert.Null(westFar);

        // North reach is sz+2 = 12 cells north of -17 -> [-16..-5]
        var north = shape.Box(new(-30, -12, -5), out var northSide);
        Assert.Equal(ShaperFace.North, northSide);
        Assert.Equal(new CellBox(-30, -12, -16, 4, 6, 10), north);

        // On top at negative Y
        var top = shape.Box(new(-25, -12, -18), out var topSide);
        Assert.Equal(ShaperFace.Up, topSide);
        Assert.Equal(-6, top!.Value.Y);
    }

    [Fact]
    public void Int_range_edges_never_wrap_or_throw()
    {
        var nearMax = new CellBox(int.MaxValue - 10, 0, 0, 8, 4, 4); // lx1 = int.MaxValue - 2
        var bigCopy = new CellBox(0, 0, 0, 10, 4, 4);
        var shape = AimShape.OfCopy(bigCopy, ShaperFace.South, lift: 0, alignTo: nearMax, alignLift: 0);
        // East placement would overflow x + sx > int.MaxValue -> returns null, never throws.
        Assert.Null(shape.Box(new(int.MaxValue - 1, 0, 1), out var side));
        Assert.Null(side);

        var nearMin = new CellBox(int.MinValue + 2, 0, 0, 8, 4, 4);
        var minShape = AimShape.OfCopy(bigCopy, ShaperFace.South, lift: 0, alignTo: nearMin, alignLift: 0);
        // West placement would underflow x < int.MinValue -> returns null, never throws.
        Assert.Null(minShape.Box(new(int.MinValue, 0, 1), out var minSide));
        Assert.Null(minSide);
    }

    // ---- Lift, session history, undo/redo, and consistency ----

    [Fact]
    public void Lift_does_not_double_count_and_a_new_tool_starts_at_baseline_zero()
    {
        long now = 1_000;
        var session = new PanelSessionTests.Session { Copy = new(0, 0, 0, 6, 4, 6), LineUpPieces = true };
        using var panel = Panel(session, () => now);
        Assert.True(panel.Choose("copy", "copy.paste"));
        var tool = panel.ArmedTool!;

        // Lift +4 and place piece 1 at ground Y=10 -> lands at Y=14.
        Assert.True(tool.TryWheel(4, KeyMods.None, vertical: true));
        PlacePiece(session, panel, new(20, 10, 30), journalId: 101, ref now);
        var first = panel.LastPlacedPiece!.Value;
        Assert.Equal(14, first.Y);

        // Aiming beside piece 1 with the SAME tool keeps lift=4 (not reset) but aligns at Y=14 (not 18!).
        var besideAim = new CellPos(first.X + first.SizeX + 1, 10, first.Z + 2);
        var ghost = Look(panel).Shape!.Value.Box(besideAim, out var side)!.Value;
        Assert.Equal(ShaperFace.East, side);
        Assert.Equal(14, ghost.Y);
        // Aiming far away still uses the carried lift (+4 -> 10 + 4 = 14).
        var farGhost = Look(panel).Shape!.Value.Box(new(200, 10, 200), out var farSide)!.Value;
        Assert.Null(farSide);
        Assert.Equal(14, farGhost.Y);

        // Turning Q+wheel +2 more (lift=6) shifts the aligned piece up +2 from piece 1 (Y=16).
        Assert.True(tool.TryWheel(2, KeyMods.None, vertical: true));
        Assert.Equal(16, Look(panel).Shape!.Value.Box(besideAim)!.Value.Y);

        // Picking up a fresh Paste tool starts from baseline 0 -> aligns at Y=14 with lift=0, and +3 lift shifts to Y=17.
        Assert.True(panel.PickUpCopy());
        Assert.Equal(14, Look(panel).Shape!.Value.Box(besideAim)!.Value.Y);
        Assert.True(panel.ArmedTool!.TryWheel(3, KeyMods.None, vertical: true));
        Assert.Equal(17, Look(panel).Shape!.Value.Box(besideAim)!.Value.Y);
    }

    [Fact]
    public void Ghost_sent_corner_preview_box_and_remembered_piece_agree_and_set_down_keeps_its_place()
    {
        long now = 1_000;
        var session = new PanelSessionTests.Session { Copy = new(0, 0, 0, 8, 6, 4), LineUpPieces = true };
        using var panel = Panel(session, () => now);
        Assert.True(panel.Choose("copy", "copy.paste"));
        PlacePiece(session, panel, new(20, 10, 30), journalId: 10, ref now);
        var first = panel.LastPlacedPiece!.Value;

        // Aim beside first on North side; ghost, sent "at", and PreviewInHand.Box must all match.
        var aim = new CellPos(first.X + 3, 2, first.Z + first.SizeZ + 2);
        var ghost = Look(panel).Shape!.Value.Box(aim, out var side)!.Value;
        Assert.Equal(ShaperFace.North, side);
        Click(panel, aim);
        uint previewId = session.Sent[^1].Id;
        Assert.Equal(ShaperArgs.FormatCell(ghost.Min), session.Sent[^1].Args.Get("at"));
        Assert.Equal(ghost, panel.PreviewInHand.Box);
        Assert.True(panel.TestRenderer.HasCorners);
        ReadyPaste(session, panel, previewId);

        // Flipping the switch OFF while set down leaves the set-down preview untouched!
        panel.SetLineUpPieces(false);
        Assert.Equal(previewId, panel.State.PreviewId);
        Assert.Equal(PreviewPhase.Ready, panel.State.Phase);
        Assert.Equal(ghost, panel.PreviewInHand.Box);

        // Clicking on the preview accepts it at that frozen place and remembers it as the new last piece.
        now += ShaperPanel.SeenMs;
        Click(panel, ghost.Min);
        uint applyId = session.Sent[^1].Id;
        Assert.Equal(ShaperArgs.FormatCell(ghost.Min), session.Sent[^1].Args.Get("at"));
        session.AnswerAs(applyId, "paste", 11, "Pasted.");
        panel.Tick();
        Assert.Equal(ghost, panel.LastPlacedPiece);
        Assert.False(panel.TestRenderer.HasCorners);
    }

    [Fact]
    public void R_or_M_restages_a_set_down_aligned_preview_from_the_same_aimed_cell_with_its_new_size()
    {
        long now = 1_000;
        var session = new PanelSessionTests.Session { Copy = new(0, 0, 0, 10, 6, 4), LineUpPieces = true };
        using var panel = Panel(session, () => now);
        Assert.True(panel.Choose("copy", "copy.paste"));
        PlacePiece(session, panel, new(20, 10, 30), journalId: 1, ref now);
        var first = panel.LastPlacedPiece!.Value; // X:[16..25], Y:[10..15], Z:[30..33]

        // Set down on the West side of first.
        var aim = new CellPos(first.X - 2, 10, first.Z + 1);
        Click(panel, aim);
        Assert.Equal(new CellBox(first.X - 10, first.Y, first.Z, 10, 6, 4), panel.PreviewInHand.Box);

        // Turn 90 degrees (size becomes 4x6x10) and restage via ClipboardTurned().
        session.Copy = new(0, 0, 0, 4, 6, 10);
        Assert.True(panel.ClipboardTurned());
        var expected = AimShape.OfCopy(session.Copy, ShaperFace.South, 0, first, 0).Box(aim)!.Value;
        Assert.Equal(first.X - 4, expected.X);
        Assert.Equal(ShaperArgs.FormatCell(expected.Min), session.Sent[^1].Args.Get("at"));
        Assert.Equal(expected, panel.PreviewInHand.Box);
    }

    [Fact]
    public void Undo_redo_multi_step_and_cleared_redo_stack_keep_last_piece_in_sync()
    {
        long now = 1_000;
        var session = new PanelSessionTests.Session { Copy = new(0, 0, 0, 4, 4, 4), LineUpPieces = true };
        using var panel = Panel(session, () => now);
        Assert.True(panel.Choose("copy", "copy.paste"));

        PlacePiece(session, panel, new(10, 5, 10), journalId: 101, ref now);
        var p1 = panel.LastPlacedPiece!.Value;
        PlacePiece(session, panel, new(40, 5, 10), journalId: 102, ref now);
        var p2 = panel.LastPlacedPiece!.Value;
        Assert.NotEqual(p1, p2);

        // Ctrl+Z (not panel's applyId!) undoes p2 immediately, even before history refresh replies.
        session.AnswerAs(901, "undo", 102, "Undid Paste.");
        panel.Tick();
        Assert.Equal(p1, panel.LastPlacedPiece);
        // Quiet history refresh was requested for Ctrl+Z.
        Assert.Equal("history", session.Sent[^1].Op);
        uint histReq = session.Sent[^1].Id;
        session.AnswerWith(histReq, "history", "History", new ShaperArgs()
            .Set("offset", 0).Set("undo", 1).Set("undo.0.id", 101).Set("undo.0.label", "Paste").Set("undo.0.cells", 64)
            .Set("redo", 1).Set("redo.0.id", 102).Set("redo.0.label", "Paste").Set("redo.0.cells", 64));
        panel.Tick();
        Assert.Equal(p1, panel.LastPlacedPiece);

        // Ctrl+Y brings p2 back.
        session.AnswerAs(902, "redo", 102, "Redid Paste.");
        panel.Tick();
        Assert.Equal(p2, panel.LastPlacedPiece);

        // Undo p2 again, then place p3 (wiping p2 from server's redo stack), then undo p3 -> must step back to p1, not p2!
        session.AnswerAs(903, "undo", 102, "Undid Paste.");
        panel.Tick();
        Assert.Equal(p1, panel.LastPlacedPiece);

        PlacePiece(session, panel, new(70, 5, 10), journalId: 103, ref now);
        var p3 = panel.LastPlacedPiece!.Value;
        Assert.Equal(p3, panel.LastPlacedPiece);
        // Server history now only has [103 (undo), 101 (undo)] — 102 is gone.
        uint histAfterP3 = session.Sent.Last(x => x.Op == "history").Id;
        session.AnswerWith(histAfterP3, "history", "History", new ShaperArgs()
            .Set("offset", 0).Set("undo", 2)
            .Set("undo.0.id", 103).Set("undo.0.label", "Paste").Set("undo.0.cells", 64)
            .Set("undo.1.id", 101).Set("undo.1.label", "Paste").Set("undo.1.cells", 64)
            .Set("redo", 0));
        panel.Tick();

        // Now undo p3 -> skips vanished-undone p2 and lands on p1!
        session.AnswerAs(904, "undo", 103, "Undid Paste.");
        panel.Tick();
        Assert.Equal(p1, panel.LastPlacedPiece);

        // Multi-step undo to before p1 via history refresh -> LastPlacedPiece becomes null.
        uint histFinal = session.Sent[^1].Id;
        session.AnswerWith(histFinal, "history", "History", new ShaperArgs()
            .Set("offset", 0).Set("undo", 0)
            .Set("redo", 2)
            .Set("redo.0.id", 101).Set("redo.0.label", "Paste").Set("redo.0.cells", 64)
            .Set("redo.1.id", 103).Set("redo.1.label", "Paste").Set("redo.1.cells", 64));
        panel.Tick();
        Assert.Null(panel.LastPlacedPiece);
    }

    [Fact]
    public void Unknown_undo_state_counts_as_standing_and_refused_dropped_typed_or_other_tools_leave_last_piece_alone()
    {
        long now = 1_000;
        var session = new PanelSessionTests.Session { Copy = new(0, 0, 0, 4, 4, 4), LineUpPieces = true };
        using var panel = Panel(session, () => now);
        Assert.True(panel.Choose("copy", "copy.paste"));

        // Piece with JournalId 0 (unknown undo state) still counts as standing.
        PlacePiece(session, panel, new(10, 5, 10), journalId: 0, ref now);
        var standing = panel.LastPlacedPiece!.Value;

        // Refused paste does not overwrite standing.
        Click(panel, new(50, 5, 50));
        ReadyPaste(session, panel, session.Sent[^1].Id);
        now += ShaperPanel.SeenMs;
        Assert.True(panel.Apply());
        session.Refuse(session.Sent[^1].Id);
        panel.Tick();
        Assert.Equal(standing, panel.LastPlacedPiece);

        // Dropped paste does not overwrite standing.
        Click(panel, new(50, 5, 50));
        panel.Drop();
        Assert.Equal(standing, panel.LastPlacedPiece);

        // Typed //paste or PasteBack (staged without PanelTool) does not overwrite standing.
        Assert.True(panel.Stage(new("paste", Parameters: new Dictionary<string, string> { ["at"] = "90,5,90" })));
        ReadyPaste(session, panel, session.Sent[^1].Id);
        now += ShaperPanel.SeenMs;
        Assert.True(panel.Apply());
        session.AnswerAs(session.Sent[^1].Id, "paste", 200, "Pasted.");
        panel.Tick();
        Assert.Equal(standing, panel.LastPlacedPiece);

        // Another tool (Ball) does not overwrite standing.
        Assert.True(panel.Choose("shapes", "shapes.sphere"));
        Click(panel, new(80, 5, 80));
        session.Surface(session.Sent[^1].Id, 1);
        session.Answer(session.Sent[^1].Id);
        panel.Tick();
        now += ShaperPanel.SeenMs;
        Assert.True(panel.Apply());
        session.AnswerAs(session.Sent[^1].Id, "sphere", 201, "Ball.");
        panel.Tick();
        Assert.Equal(standing, panel.LastPlacedPiece);

        // Disconnect forgets all placed pieces.
        session.Connected = false;
        session.GrantChange();
        panel.Tick();
        Assert.Null(panel.LastPlacedPiece);
    }

    [Fact]
    public void Placed_pieces_cap_at_64_entries()
    {
        var stack = new PlacedPieces();
        IReadOnlyList<PanelHistoryEntry> empty = [];
        for (int i = 1; i <= 80; i++)
            stack.Record(new PlacedPiece(new CellBox(i * 10, 0, 0, 4, 4, 4), i, 1, 0), empty);
        Assert.Equal(PlacedPieces.MaxEntries, stack.Count);
        Assert.Equal(80, stack.Current(empty)!.Value.JournalId);
        // Undoing the newest 64 empties the stack (entries 1..16 were evicted).
        for (int i = 17; i <= 80; i++) stack.MarkStep(i, undone: true);
        Assert.Null(stack.Current(empty));
    }

    [Fact]
    public void Site_fit_paste_still_aligns_and_remembers_the_piece_s_real_box()
    {
        long now = 1_000;
        var session = new PanelSessionTests.Session { Copy = new(0, 0, 0, 6, 4, 6), LineUpPieces = true };
        using var panel = Panel(session, () => now);
        Assert.True(panel.Choose("copy", "copy.paste"));
        panel.SetSiteFit(true);
        PlacePiece(session, panel, new(20, 10, 30), journalId: 50, ref now);
        var first = panel.LastPlacedPiece!.Value;
        Assert.Equal((6, 4, 6), (first.SizeX, first.SizeY, first.SizeZ));

        // Second piece beside first gets aligned "at" AND keeps site=yes.
        var aim = new CellPos(first.X + first.SizeX + 1, 8, first.Z + 2);
        Click(panel, aim);
        var sent = session.Sent[^1];
        Assert.Equal("1", sent.Args.Get("site"));
        Assert.Equal(ShaperArgs.FormatCell(new(first.X + first.SizeX, first.Y, first.Z)), sent.Args.Get("at"));
    }

    // ---- Helper 1: always-visible box with scaled corners ----

    [Fact]
    public void Small_copy_brackets_match_existing_rule_and_50m_copy_brackets_grow_with_corner_marks()
    {
        // Small copy: 6x4x10 cells = 3x2x5 m -> identical on all 3 axes to Brackets (2 * 0.30 = 0.60 m), no dots.
        WorldPosition sMin = default, sMax = new(3, 2, 5);
        Assert.False(AimDrawer.CopyBig(sMin, sMax));
        Assert.Equal((0.6, 0.6, 0.6), AimDrawer.CopyBracketLengths(sMin, sMax));
        Assert.Equal(TargetLook.BracketLine, AimDrawer.CopyBracketThickness(sMin, sMax));

        // 50 m cube (100x100x100 cells): 9 m arms on each axis, thicker brackets, corner markers.
        WorldPosition bMin = default, bMax = new(50, 50, 50);
        Assert.True(AimDrawer.CopyBig(bMin, bMax));
        Assert.Equal((9.0, 9.0, 9.0), AimDrawer.CopyBracketLengths(bMin, bMax));
        Assert.Equal(TargetLook.CopyBracketLine, AimDrawer.CopyBracketThickness(bMin, bMax));

        // Flat wide copy (50 m x 1 m x 50 m): grows horizontally to 9 m, stays within 30% vertically (0.30 m).
        WorldPosition fMin = default, fMax = new(50, 1, 50);
        Assert.True(AimDrawer.CopyBig(fMin, fMax));
        var (fx, fy, fz) = AimDrawer.CopyBracketLengths(fMin, fMax);
        Assert.Equal(9.0, fx, 6);
        Assert.Equal(0.3, fy, 6);
        Assert.Equal(9.0, fz, 6);
    }

    [Fact]
    public void Set_down_copy_shows_cornered_box_while_loading_ready_in_parts_and_after_renewal_and_never_draws_twice()
    {
        long now = 1_000;
        var session = new PanelSessionTests.Session { Copy = new(0, 0, 0, 100, 100, 100) };
        using var panel = Panel(session, () => now);
        panel.SetGrid(.5, default);
        Assert.True(panel.Choose("copy", "copy.paste"));

        // Click to set down -> Loading, HasCorners immediately true.
        Click(panel, new(0, 0, 0));
        uint previewId = session.Sent[^1].Id;
        Assert.Equal(PreviewPhase.Loading, panel.State.Phase);
        Assert.True(panel.TestRenderer.HasCorners);

        // AimDrawer skips the building ghost for a copy (so the box is never drawn twice while loading).
        var sink = new RecordingSink();
        var canvas = CanvasOf(sink, CameraLookingAt(new(-60, 45, -60), new(0, 25, 25)));
        var aimDrawer = new AimDrawer();
        var downLook = Look(panel) with { OnPreview = true };
        Assert.True(downLook.Building);
        aimDrawer.DrawWorld(canvas, new AimFrame(now, Grid, new(new(0, 0, 0), false, null), downLook,
            NoSelection, false, false, false, 0, 0, null, 0, null));
        Assert.Empty(sink.Lines);

        // PreviewRenderer draws the 50 m box (12 edges + 24 corner arms = 36 lines) + 8 square corner markers (16 filled rects with rims) in Plan View too!
        panel.TestRenderer.Draw(canvas, hudShown: true);
        Assert.Equal(36, sink.Lines.Count);
        Assert.Equal(16, sink.Rects.Count(r => r.Filled)); // 8 corners x (rim + fill)

        // Hides when HUD is hidden.
        sink.Lines.Clear(); sink.Rects.Clear();
        panel.TestRenderer.Draw(canvas, hudShown: false);
        Assert.Empty(sink.Lines);
        Assert.Empty(sink.Rects);

        // Ready even when previewInParts is true and no selection is marked (must not overwrite HasCorners!).
        session.Selection = NoSelection;
        ReadyPaste(session, panel, previewId, inParts: true);
        Assert.True(panel.TestRenderer.HasCorners);

        // Renewal that replaces the preview (!same) keeps the cornered box.
        now += ShaperPanel.RenewAfterMs + 100;
        panel.Tick();
        uint renewId = session.Sent[^1].Id;
        Assert.NotEqual(previewId, renewId);
        session.Surface(renewId, 2);
        session.AnswerWith(renewId, "paste", "Renewed", new ShaperArgs().Set("preview.token", "plan-2"));
        panel.Tick();
        Assert.True(panel.TestRenderer.HasCorners);

        // Right-click (pick up) clears the box.
        Assert.True(panel.ArmedTool!.Secondary(new(new(0, 0, 0), false, KeyMods.None, false)));
        Assert.False(panel.TestRenderer.HasCorners);
    }

    [Fact]
    public void Last_piece_draws_quiet_box_with_corners_and_lights_up_the_shared_face_when_aligned()
    {
        var last = new CellBox(0, 0, 0, 20, 12, 20);
        var copy = new CellBox(0, 0, 0, 20, 12, 20);
        var camera = CameraLookingAt(new(-25, 22, -25), new(5, 3, 5));
        var drawer = new AimDrawer();

        // Aimed beside last -> last piece box + 4 shared-face lines + 1 shared-face fill + held copy box (no label!).
        var alignedSink = new RecordingSink();
        var alignedShape = AimShape.OfCopy(copy, ShaperFace.South, 0, alignTo: last, alignLift: 0);
        drawer.DrawWorld(CanvasOf(alignedSink, camera), new AimFrame(1_000, Grid, new(new(22, 0, 10), false, null),
            AimToolState.ForShape(alignedShape), NoSelection, false, false, false, 0, 0, null, 0, null));
        Assert.Empty(alignedSink.Texts); // no new label
        Assert.Contains(alignedSink.Polygons, p => p.Color == TargetLook.LineUpFaceFill);
        Assert.Contains(alignedSink.Lines, l => l.Color == TargetLook.LineUpFace);
        Assert.Contains(alignedSink.Lines, l => l.Color == TargetLook.Fade(TargetLook.LastPiece, TargetLook.LastPieceEdgeShare));

        // Aimed far away -> last piece still draws quietly, but NO shared-face highlight.
        var freeSink = new RecordingSink();
        drawer.DrawWorld(CanvasOf(freeSink, camera), new AimFrame(1_100, Grid, new(new(200, 0, 200), false, null),
            AimToolState.ForShape(alignedShape), NoSelection, false, false, false, 0, 0, null, 0, null));
        Assert.DoesNotContain(freeSink.Polygons, p => p.Color == TargetLook.LineUpFaceFill);
        Assert.Contains(freeSink.Lines, l => l.Color == TargetLook.Fade(TargetLook.LastPiece, TargetLook.LastPieceEdgeShare));
    }

    // ---- Setting persistence ----

    [Fact]
    public void Line_up_setting_defaults_off_and_persists_across_sessions()
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var config = Config.Register<ShaperClientSettings>(ConfigKind.Client, "kiln-shaper");
            Assert.False(config.Value.LineUpPieces);
            var session = new PanelSessionTests.Session();
            using (var panel = new ShaperPanel(session))
            {
                panel.SetLineUpPieces(true);
                Assert.True(session.LineUpPieces);
                Assert.True(config.Value.LineUpPieces);
                panel.SetLineUpPieces(false);
                Assert.False(session.LineUpPieces);
                Assert.False(config.Value.LineUpPieces);
                panel.SetLineUpPieces(true);
                Assert.True(config.Value.LineUpPieces);
            }
            Assert.True(Config.Find("kiln-shaper-client") is ModConfig<ShaperClientSettings> { Value.LineUpPieces: true });
        });
    }

    // ---- Render-thread zero allocation ----

    private sealed class SilentSink : IPlanDrawSink
    {
        public int Calls;
        public void Line(Vector2 a, Vector2 b, Color color, float thickness = 1.5f) => Calls++;
        public void Rect(float x0, float y0, float x1, float y1, Color color, float thickness = 1.5f, float rounding = 0) => Calls++;
        public void FillRect(float x0, float y0, float x1, float y1, Color color, float rounding = 0) => Calls++;
        public void FillPolygon(ReadOnlySpan<Vector2> points, Color color) => Calls++;
        public void Circle(float x, float y, float radius, Color color, float thickness = 1.5f, int segments = 24) => Calls++;
        public void FillCircle(float x, float y, float radius, Color color, int segments = 20) => Calls++;
        public void Text(float x, float y, string text, Color color, float size, TextAlign align = TextAlign.Left, TextStyle style = TextStyle.Shadow, bool middle = false) => Calls++;
        public float MeasureTextWidth(string text, float size) => 0;
    }

    [Fact]
    public void Drawing_50m_copy_preview_and_last_piece_and_reading_current_piece_allocate_nothing()
    {
        var sink = new SilentSink();
        var canvas = CanvasOf(sink, CameraLookingAt(new(-60, 45, -60), new(25, 25, 25)));
        var drawer = new AimDrawer();
        var last = new CellBox(0, 0, 0, 100, 100, 100);
        var shape = AimShape.OfCopy(new(0, 0, 0, 100, 100, 100), ShaperFace.South, 0, alignTo: last, alignLift: 0);
        var frame = new AimFrame(1_000, Grid, new(new(102, 0, 50), false, null), AimToolState.ForShape(shape),
            NoSelection, false, false, false, 0, 0, null, 0, null);
        using var renderer = new PreviewRenderer(new DummyBackend());
        renderer.Begin(1);
        renderer.ShowBox(new(0, 0, 0), new(50, 50, 50), TargetLook.Fade(TargetLook.PreviewBox, TargetLook.PreviewBoxEdgeShare), TargetLook.PreviewBox);
        var pieces = new PlacedPieces();
        IReadOnlyList<PanelHistoryEntry> history = [new(1, "Paste", 100, false), new(2, "Paste", 100, true)];
        pieces.Record(new(last, 1, 1, 0), history);
        pieces.Record(new(last, 2, 1, 0), history);

        for (int i = 0; i < 40; i++)
        {
            drawer.DrawWorld(canvas, frame with { Now = 1_000 + i * 16 });
            renderer.Draw(canvas, hudShown: true);
            _ = pieces.Current(history);
        }

        long least = long.MaxValue;
        for (int w = 0; w < 5; w++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; i++)
            {
                drawer.DrawWorld(canvas, frame with { Now = 2_000 + i * 16 });
                renderer.Draw(canvas, hudShown: true);
                _ = pieces.Current(history);
            }
            least = Math.Min(least, GC.GetAllocatedBytesForCurrentThread() - before);
        }
        Assert.Equal(0, least);
        Assert.True(sink.Calls > 0);
    }
}
