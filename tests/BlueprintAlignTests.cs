using System.Numerics;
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

/// <summary>Big copies and blueprints: the box that shows where one stands, and "Line up with the last piece".</summary>
public sealed class BlueprintAlignTests
{
    private static readonly CellBox Piece10 = new(20, 10, 30, 10, 8, 6); // X:[20..29], Y:[10..17], Z:[30..35]
    private static readonly CellBox Cube = new(0, 0, 0, 100, 100, 100);  // 50 m
    private static readonly ShaperGrid Grid = new(.5, default);
    private static readonly ShaperSelectionState NoSelection = new(0, null, null, null, 0);

    /// <summary>A panel with a copy in the hand, a clock of its own and a server that answers.</summary>
    private sealed class Rig : IDisposable
    {
        public readonly PanelSessionTests.Session Session;
        public readonly ShaperPanel Panel;
        public long Now = 1_000;
        public Rig(CellBox copy, bool lineUp = true)
        {
            Session = new() { Copy = copy, LineUpPieces = lineUp };
            Panel = new(Session) { Clock = () => Now, EscapeToast = _ => { }, WedgeLook = () => ShaperFace.South };
            Panel.SetGrid(.5, default);
            Assert.True(Panel.Choose("copy", "copy.paste"));
        }
        public void Dispose() => Panel.Dispose();

        public IShaperTool Tool => Panel.ArmedTool!;
        public AimToolState Look => ((IAimLookTool)Tool).AimLook;
        /// <summary>Where the ghost stands with the crosshair on a cell.</summary>
        public CellBox? Ghost(CellPos aim) => Look.Shape!.Value.Box(aim);
        public CellBox? Standing => Panel.PreviewInHand is { OfHand: true, Box: { } box } ? box : null;
        public (uint Id, string Op, ShaperArgs Args, RequestFlags Flags, SelectionWire? Selection, long Seed) Last => Session.Sent[^1];
        public bool Asked => Last.Flags.HasFlag(RequestFlags.Preview);
        public CellPos SentAt => ShaperArgs.TryParseCell(Last.Args.GetString("at"), out var at) ? at : throw new InvalidOperationException();

        public void Click(CellPos at, WorldPosition? eye = null, bool inAir = false)
        {
            AimRay? ray = null;
            if (eye is { } e)
            {
                var to = Grid.CenterOf(at);
                ray = new(e, Vector3.Normalize(new((float)(to.X - e.X), (float)(to.Y - e.Y), (float)(to.Z - e.Z))));
            }
            Tool.Primary(new(at, inAir, KeyMods.None, false) { Ray = ray });
        }
        /// <summary>The preview's answer, looked at for as long as a click on it needs.</summary>
        public void Answer(ShaperArgs? data = null)
        {
            uint id = Last.Id;
            Session.Surface(id, 1);
            Session.AnswerWith(id, "paste", "Ready", (data ?? new()).Set("preview.token", "plan-" + id));
            Panel.Tick();
            Assert.Equal(PreviewPhase.Ready, Panel.State.Phase);
            Now += ShaperPanel.SeenMs;
        }
        public void SetDown(CellPos at) { Click(at); Answer(); }
        public CellBox Place(CellPos at, long journal)
        {
            SetDown(at);
            var box = Standing!.Value;
            Assert.True(Panel.Apply());
            Done("paste", journal);
            return box;
        }
        public void Done(string op, long journal) { Session.AnswerAs(Last.Id, op, journal, "Done."); Panel.Tick(); }
        /// <summary>An undo or a redo with the keys, which the panel only hears the answer of.</summary>
        public void Step(string op, long reached) { Session.AnswerAs(9_000, op, reached, "Done."); Panel.Tick(); }
        public void Lift(int cells) => Assert.True(Tool.TryWheel(cells, KeyMods.None, vertical: true));

        /// <summary>How many lines of the set-down box the frame draws, and of the server's own.</summary>
        public (int SetDown, int Server) Marks()
        {
            var sink = new RecordingSink();
            Panel.DrawPreviewMarks(CanvasOf(sink, From(new(-80, 60, -80), new(25, 25, 25))));
            var server = SurfacePreview.Colour(PreviewColour.Added).WithAlpha(220);
            return (sink.Lines.Count(l => l.Color == TargetLook.SetDown), sink.Lines.Count(l => l.Color == server));
        }
    }

    private static CameraVisualSnapshot From(WorldPosition eye, WorldPosition focus) =>
        new(CameraPose.LookAt(eye, focus, Vector3.UnitY), 60, 16f / 9f, .1f, 500, 10, 10, 1, TimeSpan.FromMilliseconds(2));

    private static WorldCanvas CanvasOf(IPlanDrawSink sink, CameraVisualSnapshot view) =>
        new(sink, ViewLens.Of(view, PlanViewport.Full(1920, 1080)), 1);

    private static AimFrame Frame(AimToolState tool, CellPos? aim) =>
        new(1_000, Grid, aim is { } cell ? new(cell, false, null) : null, tool, NoSelection, false, false, false, 0, 0, null, 0, null);

    private sealed class RecordingSink : IPlanDrawSink
    {
        public List<(Vector2 A, Vector2 B, Color Color, float Thickness)> Lines { get; } = [];
        public int Dots, Texts;
        public void Line(Vector2 a, Vector2 b, Color color, float thickness = 1.5f) => Lines.Add((a, b, color, thickness));
        public void Rect(float x0, float y0, float x1, float y1, Color color, float thickness = 1.5f, float rounding = 0) { }
        public void FillRect(float x0, float y0, float x1, float y1, Color color, float rounding = 0) => Dots++;
        public void FillPolygon(ReadOnlySpan<Vector2> points, Color color) { }
        public void Circle(float x, float y, float radius, Color color, float thickness = 1.5f, int segments = 24) { }
        public void FillCircle(float x, float y, float radius, Color color, int segments = 20) { }
        public void Text(float x, float y, string text, Color color, float size, TextAlign align = TextAlign.Left, TextStyle style = TextStyle.Shadow, bool middle = false) => Texts++;
        public float MeasureTextWidth(string text, float size) => text.Length * size * 0.55f;
    }

    // ---- where the next piece goes ----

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
        var shape = AimShape.OfCopy(new(0, 0, 0, 10, 8, 6), ShaperFace.West, lift: 5) with { AlignTo = Piece10 };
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
        var aligned = AimShape.OfCopy(copy, ShaperFace.South, lift: 2) with { AlignTo = Piece10 };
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
        var shape = AimShape.OfCopy(new(0, 0, 0, 10, 8, 6), ShaperFace.South, lift: 0) with { AlignTo = Piece10 };
        var box = shape.Box(new(ax, ay, az), out var side);
        Assert.Equal(ShaperFace.Up, side);
        Assert.Equal(new CellBox(20, 18, 30, 10, 8, 6), box);
    }

    [Fact]
    public void Aiming_under_the_last_piece_places_freely()
    {
        var copy = new CellBox(0, 0, 0, 10, 8, 6);
        var aligned = AimShape.OfCopy(copy, ShaperFace.South, lift: 0) with { AlignTo = Piece10 };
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
        var shape = AimShape.OfCopy(new(0, 0, 0, size, 4, size), ShaperFace.South, lift: 0) with { AlignTo = last };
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
        var shape = AimShape.OfCopy(new(0, 0, 0, 4, 4, 4), ShaperFace.South, lift: 0) with { AlignTo = last };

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
        var shape = AimShape.OfCopy(new(0, 0, 0, 6, 4, 10), ShaperFace.South, lift: 0) with { AlignTo = last };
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
        var shape = AimShape.OfCopy(turned, ShaperFace.East, lift: 0) with { AlignTo = last };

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
        var shape = AimShape.OfCopy(bigCopy, ShaperFace.South, lift: 0) with { AlignTo = nearMax };
        // East placement would overflow x + sx > int.MaxValue -> returns null, never throws.
        Assert.Null(shape.Box(new(int.MaxValue - 1, 0, 1), out var side));
        Assert.Null(side);

        var nearMin = new CellBox(int.MinValue + 2, 0, 0, 8, 4, 4);
        var minShape = AimShape.OfCopy(bigCopy, ShaperFace.South, lift: 0) with { AlignTo = nearMin };
        // West placement would underflow x < int.MinValue -> returns null, never throws.
        Assert.Null(minShape.Box(new(int.MinValue, 0, 1), out var minSide));
        Assert.Null(minSide);
    }

    // ---- a click on it places it ----

    [Theory]
    [InlineData(0, 110, 40, 50, 118, 40, 47, false, 100, 100, 0)]    // beside it, the ground 30 m below its bottom
    [InlineData(0, 110, 230, 50, 118, 231, 47, false, 100, 100, 0)]  // beside it, the ground above its top
    [InlineData(0, 50, 100, 50, 60, 101, 44, false, 0, 200, 0)]      // on top: 50 m over the crosshair
    [InlineData(10, 110, 100, 50, 118, 100, 47, false, 100, 110, 0)] // lifted off the ground
    [InlineData(0, 50, 120, 50, 58, 121, 50, true, 0, 200, 0)]       // on top, aimed in the air
    public void A_second_click_beside_the_last_piece_places_what_stands_there(int lift, int x, int y, int z, int x2, int y2, int z2, bool inAir, int bx, int by, int bz)
    {
        using var rig = new Rig(Cube);
        Assert.Equal(new CellBox(0, 100, 0, 100, 100, 100), rig.Place(new(49, 100, 0), 1));
        rig.Lift(lift);
        var eye = Grid.CenterOf(new(90, y + 3, 50)); // on the ground, inside the last piece
        rig.Click(new(x, y, z), eye, inAir);
        rig.Answer();
        Assert.Equal(new CellBox(bx, by, bz, 100, 100, 100), rig.Standing);

        // The hand is never still: another cell, the same place.
        Assert.True(rig.Panel.PreviewInHand.IsAimedAt(new(x2, y2, z2), null, Grid, inAir));
        rig.Click(new(x2, y2, z2), eye, inAir);
        Assert.False(rig.Asked);
        Assert.Equal(new CellPos(bx, by, bz), rig.SentAt);
        rig.Done("paste", 2);

        // And the next one lines up with that one.
        Assert.Equal(new CellBox(bx, by + 100, bz, 100, 100, 100), rig.Ghost(new(bx + 50, by, bz + 50)));
    }

    [Fact]
    public void A_click_that_would_line_it_up_elsewhere_moves_it()
    {
        using var rig = new Rig(new(0, 0, 0, 10, 8, 10));
        var last = rig.Place(new(4, 100, 0), 1);
        Assert.Equal(new CellBox(0, 100, 0, 10, 8, 10), last);
        rig.SetDown(new(12, 40, 5));
        rig.Click(new(-3, 40, 5)); // the other side
        Assert.True(rig.Asked);
        Assert.Equal(new CellPos(-10, 100, 0), rig.SentAt);
        rig.Answer();
        rig.Click(new(30, 40, 30)); // nowhere near: free
        Assert.True(rig.Asked);
        Assert.Equal(40, rig.SentAt.Y);
    }

    [Fact]
    public void With_the_switch_off_nothing_lines_up()
    {
        using var rig = new Rig(new(0, 0, 0, 10, 8, 6), lineUp: false);
        rig.Place(new(24, 10, 30), 1);
        Assert.Null(rig.Look.Shape!.Value.AlignTo);
        rig.Lift(3);
        rig.Click(new(31, 10, 32));
        Assert.Equal(new CellPos(27, 13, 32), rig.SentAt); // held by the middle of its near side, as ever
        rig.Answer();
        rig.Click(new(33, 5, 32)); // a cell beside the piece, but off the preview
        Assert.True(rig.Asked);
        // The pieces placed meanwhile count once it is on.
        rig.Panel.SetLineUpPieces(true);
        Assert.Equal(Piece10, rig.Look.Shape!.Value.AlignTo);
    }

    // ---- the lift ----

    [Fact]
    public void A_lift_that_is_in_the_last_piece_already_does_not_count_twice()
    {
        using var rig = new Rig(new(0, 0, 0, 6, 4, 6));
        rig.Lift(4);
        var first = rig.Place(new(20, 10, 30), 1);
        Assert.Equal(14, first.Y);
        var beside = new CellPos(first.X + 7, 10, first.Z + 2);
        Assert.Equal(14, rig.Ghost(beside)!.Value.Y);
        Assert.Equal(14, rig.Ghost(new(200, 10, 200))!.Value.Y); // free: the lift is the tool's as before
        rig.Lift(2);
        Assert.Equal(16, rig.Ghost(beside)!.Value.Y);
        // The switch turned off and on again changes nothing.
        rig.Panel.SetLineUpPieces(false);
        rig.Panel.SetLineUpPieces(true);
        Assert.Equal(16, rig.Ghost(beside)!.Value.Y);

        var second = rig.Place(beside, 2);
        Assert.Equal(16, second.Y);
        var next = new CellPos(second.X + 7, 10, second.Z + 2);
        Assert.Equal(16, rig.Ghost(next)!.Value.Y);
        // Undone, the ghost is back where it was when that one was placed.
        rig.Step("undo", 2);
        Assert.Equal(second, rig.Ghost(beside));

        // A new tool isn't lifted yet, whatever the one before it was.
        Assert.True(rig.Panel.PickUpCopy());
        Assert.Equal(14, rig.Ghost(beside)!.Value.Y);
        rig.Lift(3);
        Assert.Equal(17, rig.Ghost(beside)!.Value.Y);
    }

    [Fact]
    public void What_was_set_down_stays_with_the_piece_it_was_lined_up_with()
    {
        using var rig = new Rig(new(0, 0, 0, 6, 4, 6));
        var first = rig.Place(new(2, 10, 0), 1);
        var second = rig.Place(new(first.X + 7, 0, 2), 2);
        rig.SetDown(new(second.X + 7, 0, 2));
        var stands = rig.Standing!.Value;
        Assert.Equal(new CellBox(12, 10, 0, 6, 4, 6), stands);

        // The last piece is undone (by a typed command, so the preview stays) and the switch turned: it doesn't move, and Q + wheel moves
        // it by what was turned.
        rig.Step("undo", 2);
        Assert.Equal(first, rig.Look.Shape!.Value.AlignTo);
        Assert.Equal(stands, rig.Standing);
        foreach (bool on in new[] { false, true })
        {
            rig.Panel.SetLineUpPieces(on);
            rig.Now += 1_000;
            rig.Lift(1);
            Assert.True(rig.Asked);
            stands = stands with { Y = stands.Y + 1 };
            Assert.Equal(stands.Min, rig.SentAt);
            Assert.Equal(stands, rig.Standing);
            rig.Answer();
        }
        // Turned with R it stays against the same side.
        rig.Session.Copy = new(0, 0, 0, 4, 4, 8);
        Assert.True(rig.Panel.ClipboardTurned());
        Assert.Equal(new CellPos(12, 12, 0), rig.SentAt);
    }

    [Fact]
    public void What_was_set_down_freely_stays_free_when_the_switch_is_turned_on()
    {
        using var rig = new Rig(new(0, 0, 0, 6, 4, 6), lineUp: false);
        rig.Place(new(2, 10, 0), 1);
        rig.SetDown(new(9, 7, 2));
        var stands = rig.Standing!.Value;
        rig.Panel.SetLineUpPieces(true);
        rig.Now += 1_000;
        rig.Lift(1);
        Assert.Equal(stands with { Y = 8 }, rig.Standing);
        Assert.Equal(new CellPos(stands.X, 8, stands.Z), rig.SentAt);
    }

    // ---- which piece is the last ----

    [Fact]
    public void Undo_goes_back_to_the_piece_before_and_redo_forth_again()
    {
        var pieces = new PlacedPieces();
        PlacedPiece Piece(long id) => new(new((int)id * 10, 0, 0, 4, 4, 4), this, 0, id);
        void Made(long id) { pieces.Follow("paste", id); pieces.Add(Piece(id)); }
        Made(1); Made(3); Made(4);
        pieces.Follow("undo", 4); Assert.Equal(Piece(3), pieces.Last);
        pieces.Follow("undo", 2); Assert.Equal(Piece(1), pieces.Last);  // over another change
        pieces.Follow("undo", 1); Assert.Null(pieces.Last);
        pieces.Follow("redo", 2); Assert.Equal(Piece(1), pieces.Last);
        pieces.Follow("redo", 4); Assert.Equal(Piece(4), pieces.Last);  // several at once
        pieces.Follow("undo", 0); Assert.Equal(Piece(4), pieces.Last);  // a preview, or nothing done

        // What a newer change took off the server's list never comes back.
        pieces.Follow("undo", 3); Assert.Equal(Piece(1), pieces.Last);
        pieces.Follow("raise", 5); pieces.Follow("undo", 1); pieces.Follow("redo", 5);
        Assert.Equal(Piece(1), pieces.Last);
        // Also when that change never said its number (a brush stroke).
        Made(6); pieces.Follow("undo", 6); pieces.Follow("undo", 7); pieces.Follow("redo", 7);
        Assert.Equal(Piece(1), pieces.Last);
    }

    [Fact]
    public void A_piece_without_a_number_stands_and_only_the_newest_are_kept()
    {
        var pieces = new PlacedPieces();
        for (int i = 1; i <= PlacedPieces.Most + 16; i++) pieces.Add(new(new(i, 0, 0, 1, 1, 1), this, 0, i));
        pieces.Follow("undo", 17);
        Assert.Null(pieces.Last);
        pieces.Add(new(new(5, 0, 0, 1, 1, 1), this, 0));
        pieces.Follow("undo", 1);
        Assert.Equal(5, pieces.Last?.Box.X);
    }

    [Fact]
    public void Undo_by_key_or_button_is_followed_without_asking_for_the_history()
    {
        using var rig = new Rig(new(0, 0, 0, 4, 4, 4));
        var first = rig.Place(new(10, 5, 10), 101);
        var second = rig.Place(new(40, 5, 10), 102);
        CellBox? LinesUpWith() => rig.Look.Shape!.Value.AlignTo;
        int sent = rig.Session.Sent.Count;
        rig.Step("undo", 102);
        Assert.Equal(first, LinesUpWith());
        rig.Step("redo", 102);
        Assert.Equal(second, LinesUpWith());
        Assert.Equal(sent, rig.Session.Sent.Count);

        // The button is a change of the panel's own. It places nothing.
        Assert.True(rig.Panel.StepHistory("undo"));
        rig.Done("undo", 102);
        Assert.Equal(first, LinesUpWith());
    }

    [Fact]
    public void Only_what_the_hand_placed_is_a_last_piece()
    {
        using var rig = new Rig(new(0, 0, 0, 4, 4, 4));
        var placed = rig.Place(new(10, 5, 10), 1);
        CellBox? LinesUpWith()
        {
            Assert.True(rig.Panel.PickUpCopy());
            return rig.Look.Shape!.Value.AlignTo;
        }
        // Refused, taken up again, typed, and another tool.
        rig.SetDown(new(50, 5, 50));
        Assert.True(rig.Panel.Apply());
        rig.Session.Refuse(rig.Last.Id);
        rig.Panel.Tick();
        Assert.Equal(placed, LinesUpWith());
        rig.SetDown(new(50, 5, 50));
        rig.Tool.Secondary(new(new(50, 5, 50), false, KeyMods.None, false));
        Assert.Equal(placed, LinesUpWith());
        Assert.True(rig.Panel.Stage(new("paste", Parameters: new Dictionary<string, string> { ["at"] = "90,5,90" })));
        rig.Answer();
        Assert.True(rig.Panel.Apply());
        rig.Done("paste", 2);
        Assert.Equal(placed, LinesUpWith());
        Assert.True(rig.Panel.Choose("shapes", "shapes.sphere"));
        rig.SetDown(new(80, 5, 80));
        Assert.True(rig.Panel.Apply());
        rig.Done("sphere", 3);
        Assert.Equal(placed, LinesUpWith());

        rig.Session.Connected = false;
        rig.Session.GrantChange();
        rig.Panel.Tick();
        rig.Session.Connected = true;
        Assert.Null(LinesUpWith()); // another world has none
    }

    [Fact]
    public void Fitted_to_the_ground_it_lines_up_as_well()
    {
        using var rig = new Rig(new(0, 0, 0, 6, 4, 6));
        rig.Panel.SetSiteFit(true);
        var first = rig.Place(new(20, 10, 30), 50);
        rig.Click(new(first.X + 7, 8, first.Z + 2));
        Assert.Equal("1", rig.Last.Args.Get("site"));
        Assert.Equal(new CellPos(first.X + 6, first.Y, first.Z), rig.SentAt);
    }

    // ---- the other tools ----

    [Theory]
    [InlineData("sphere"), InlineData("cylinder"), InlineData("walls"), InlineData("wedge"), InlineData("arch"), InlineData("line"), InlineData("clearcube"), InlineData("raise")]
    public void A_lift_in_the_rule_is_the_same_as_a_lift_in_the_cell(string operation)
    {
        // Every tool is now sent by the ghost's rule with its lift; before, the lift was added to the cell first.
        var settings = new Dictionary<string, string> { ["radius"] = "3", ["height"] = "7", ["thickness"] = "3", ["size"] = "6" };
        CellPos at = new(-12, 40, 9), lifted = new(-12, 35, 9);
        foreach (var look in new ShaperFace?[] { null, ShaperFace.South, ShaperFace.West })
            foreach (bool old in new[] { false, true })
            {
                AimShape Rule(int lift)
                {
                    var rule = AimShape.Of(operation, settings, lift, look) with { Start = operation == "line" ? new(-20, 38, 0) : null };
                    return old ? rule.OnOldServer(new(1, 2, 3), null) : rule;
                }
                Assert.Equal(Rule(0).Box(lifted), Rule(-5).Box(at));
                Assert.Equal(Rule(0).Shown(lifted), Rule(-5).Shown(at));
                Assert.Equal(Rule(0).Front, Rule(-5).Front);
            }
    }

    // ---- the box round what was set down ----

    [Fact]
    public void The_box_is_there_as_long_as_the_preview_and_the_servers_own_gives_way()
    {
        var marker = new ShaperArgs().Set("preview", "box").Set("x", 25).Set("y", 25).Set("z", 25).Set("sizeX", 40).Set("sizeY", 40).Set("sizeZ", 40);
        using var rig = new Rig(Cube);
        Assert.Equal((0, 0), rig.Marks());
        rig.Click(new(49, 0, 0));
        Assert.Equal(PreviewPhase.Loading, rig.Panel.State.Phase);
        Assert.Equal((24, 0), rig.Marks()); // three strokes at each corner
        rig.Answer(marker);
        Assert.Equal(PreviewMarkerKind.Box, rig.Panel.Marker!.Kind);
        Assert.Equal((24, 0), rig.Marks());
        // Asked for once more in the same place: it stays.
        rig.Now += ShaperPanel.RenewAfterMs + 100;
        rig.Panel.Tick();
        rig.Session.Surface(rig.Last.Id, 2);
        rig.Session.AnswerWith(rig.Last.Id, "paste", "Ready", new ShaperArgs().Set("preview.token", "again"));
        rig.Panel.Tick();
        Assert.Equal((24, 0), rig.Marks());
        rig.Now += ShaperPanel.SeenMs;
        Assert.True(rig.Panel.Apply());
        Assert.Equal((24, 0), rig.Marks()); // while it is being placed
        rig.Done("paste", 1);
        Assert.Equal((0, 0), rig.Marks());

        // Every other way it ends.
        void Ends(Action how)
        {
            Assert.True(rig.Panel.PickUpCopy());
            rig.SetDown(new(300, 0, 0));
            Assert.Equal((24, 0), rig.Marks());
            how();
            rig.Panel.Tick();
            Assert.Equal((0, 0), rig.Marks());
        }
        Ends(() => { Assert.True(rig.Panel.Apply()); rig.Session.Refuse(rig.Last.Id); });
        Ends(() => rig.Tool.Secondary(new(new(300, 0, 0), false, KeyMods.None, false)));
        Ends(() => rig.Panel.Drop());
        Ends(() => rig.Panel.Disarm());
        Ends(() => rig.Panel.Choose("shapes", "shapes.sphere"));
        Ends(() => { rig.Session.Connected = false; rig.Session.GrantChange(); });

        // What has no box of its own keeps the server's.
        rig.Session.Connected = true;
        Assert.True(rig.Panel.Stage(new("paste", Parameters: new Dictionary<string, string> { ["at"] = "0,0,0" })));
        rig.Answer(marker);
        Assert.Equal((0, 12), rig.Marks());
    }

    [Fact]
    public void The_box_follows_the_wheel_before_its_new_preview_is_there()
    {
        using var rig = new Rig(new(0, 0, 0, 40, 40, 40));
        rig.SetDown(new(19, 0, 0));
        rig.Lift(1); // asked for at once
        rig.Lift(5); // has to wait
        var sink = new RecordingSink();
        var canvas = CanvasOf(sink, From(new(-30, 20, -30), new(10, 10, 10)));
        rig.Panel.DrawPreviewMarks(canvas);
        var there = sink.Lines.ToList();
        sink.Lines.Clear();
        AimDrawer.SetDownBox(canvas, Grid, new(0, 6, 0, 40, 40, 40));
        Assert.Equal(sink.Lines, there);
    }

    [Fact]
    public void Only_a_big_copy_has_longer_corners_with_dots()
    {
        (List<float> Lengths, int Dots) Corners(CellBox copy)
        {
            // From far away, so that a metre is as long everywhere.
            var sink = new RecordingSink();
            new AimDrawer().DrawWorld(CanvasOf(sink, From(new(-4_000, 25, 25), new(0, 25, 25))), Frame(AimToolState.ForShape(AimShape.OfCopy(copy, ShaperFace.South, 0)), new(0, 0, 0)));
            var level = sink.Lines.Where(l => l.Color == TargetLook.Gold && l.Thickness != TargetLook.AimedLine).ToList();
            return ([.. level.Select(l => (l.B - l.A).Length() / 1080 * 2 * 4_000 * MathF.Tan(MathF.PI / 6)).Where(l => l > .2f)], sink.Dots);
        }
        var small = Corners(new(0, 0, 0, 20, 20, 20)); // 10 m: as every other ghost
        Assert.All(small.Lengths, l => Assert.Equal(TargetLook.BracketMaxMetres, l, .1));
        var big = Corners(Cube);
        Assert.Contains(big.Lengths, l => Math.Abs(l - 9) < .2);
        Assert.True(big.Dots >= small.Dots + 8);
    }

    [Fact]
    public void The_last_piece_shows_and_its_side_lights_up_only_where_the_next_one_lines_up()
    {
        var shape = AimShape.OfCopy(Cube, ShaperFace.South, 0) with { AlignTo = Cube };
        (int Last, int Side) Drawn(AimToolState tool, CellPos? aim)
        {
            var sink = new RecordingSink();
            new AimDrawer().DrawWorld(CanvasOf(sink, From(new(-80, 60, -80), new(25, 25, 25))), Frame(tool, aim));
            Assert.Equal(0, sink.Texts);
            return (sink.Lines.Count(l => l.Color == TargetLook.LastPiece), sink.Lines.Count(l => l.Color == TargetLook.SharedSide));
        }
        var held = AimToolState.ForShape(shape);
        Assert.Equal((24, 4), Drawn(held, new(102, 0, 50)));
        Assert.Equal((24, 0), Drawn(held, new(300, 0, 300)));
        Assert.Equal((24, 0), Drawn(held, null)); // nothing in the crosshair
        Assert.Equal((24, 0), Drawn(held with { Down = (shape, new(102, 0, 50)), OnPreview = true }, new(102, 0, 50)));
        Assert.Equal((0, 0), Drawn(AimToolState.ForShape(shape with { AlignTo = null }), new(102, 0, 50)));
    }

    [Fact]
    public void A_line_leads_from_the_crosshair_to_a_ghost_far_above_or_below_it()
    {
        int Upright(CellPos aim)
        {
            var sink = new RecordingSink();
            var shape = AimShape.OfCopy(Cube, ShaperFace.South, 7) with { AlignTo = Cube };
            new AimDrawer().DrawWorld(CanvasOf(sink, From(new(-80, 60, -80), new(25, 25, 25))), Frame(AimToolState.ForShape(shape), aim));
            return sink.Lines.Count(l => l.Color == TargetLook.Gold && l.Thickness == TargetLook.AimedLine);
        }
        Assert.Equal(1, Upright(new(50, 0, 50)));    // it goes on top
        Assert.Equal(1, Upright(new(110, -40, 50))); // beside, over a valley
        Assert.Equal(0, Upright(new(110, 20, 50)));  // beside, at its height
        Assert.Equal(0, Upright(new(400, 0, 400)));  // free
    }

    [Fact]
    public void Drawing_and_asking_every_frame_allocate_nothing()
    {
        using var rig = new Rig(Cube);
        rig.Place(new(49, 0, 0), 1);
        rig.SetDown(new(110, 0, 50));
        var canvas = CanvasOf(new SilentSink(), From(new(-60, 45, -60), new(25, 25, 25)));
        var drawer = new AimDrawer();
        var frame = Frame(AimToolState.ForShape(AimShape.OfCopy(Cube, ShaperFace.South, 0) with { AlignTo = Cube }), new(102, 0, 50));
        long least = long.MaxValue;
        for (int round = 0; round < 6; round++) // the first one compiles
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; i++)
            {
                drawer.DrawWorld(canvas, frame with { Now = 2_000 + i * 16 });
                rig.Panel.DrawPreviewMarks(canvas);
                _ = rig.Look;
                _ = rig.Panel.PreviewInHand;
            }
            least = Math.Min(least, GC.GetAllocatedBytesForCurrentThread() - before);
        }
        Assert.Equal(0, least);
    }

    private sealed class SilentSink : IPlanDrawSink
    {
        public void Line(Vector2 a, Vector2 b, Color color, float thickness = 1.5f) { }
        public void Rect(float x0, float y0, float x1, float y1, Color color, float thickness = 1.5f, float rounding = 0) { }
        public void FillRect(float x0, float y0, float x1, float y1, Color color, float rounding = 0) { }
        public void FillPolygon(ReadOnlySpan<Vector2> points, Color color) { }
        public void Circle(float x, float y, float radius, Color color, float thickness = 1.5f, int segments = 24) { }
        public void FillCircle(float x, float y, float radius, Color color, int segments = 20) { }
        public void Text(float x, float y, string text, Color color, float size, TextAlign align = TextAlign.Left, TextStyle style = TextStyle.Shadow, bool middle = false) { }
        public float MeasureTextWidth(string text, float size) => 0;
    }

    // ---- the setting ----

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
}
