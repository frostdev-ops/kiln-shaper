using Kiln;
using KilnShaper.Client;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using Xunit;
namespace KilnShaper.Tests;
public sealed class PanelSessionTests
{
    internal sealed class Session : IShaperSession, KilnShaper.Tools.IShaperBrushHost
    {
        /// <summary>s3-brush: settings a forwarded //brush gave the Shaper Brush.</summary>
        public List<KilnShaper.Ops.BrushPreset> Brushes = [];
        /// <summary>The numbers those were for.</summary>
        public List<int> BrushNumbers = [];
        public void UseBrush(int number, KilnShaper.Ops.BrushPreset preset) { BrushNumbers.Add(number); Brushes.Add(preset); }
        public int BrushInHand { get; set; }
        public bool Connected { get; set; } = true;
        public ServerCan ServerCan { get; set; } = ServerCan.All;
        public ShaperGrant Grant { get; set; } = new(true, true, "admin", ShaperTabs.All, 4_000_000, 100, 10, false, true, true, true, true, false, 64, "Ready");
        public ShaperSelectionState Selection { get; set; } = new(1, new(SelectionShape.Cuboid, new(0, 0, 0, 2, 2, 2), 1, []), new(0, 0, 0), new(1, 1, 1), 8);
        public bool Temporary { get; set; }
        public bool ShowBlockGrid { get; set; }
        public bool LineUpPieces { get; set; }
        /// <summary>1.5.1: R or M is on its way to the server (a paste preview must not be applied meanwhile).</summary>
        public bool ClipboardTurnPending { get; set; }
        public CellPos? Aim { get; set; }
        public KilnShaper.Selections.AreaView Area { get; set; } = KilnShaper.Selections.AreaView.Default;
        public ShaperTarget? Target { get; set; }
        public CellBox? Copy { get; set; }
        public List<(uint Id, string Op, ShaperArgs Args, RequestFlags Flags, SelectionWire? Selection, long Seed)> Sent = [];
        public List<uint> Cancelled = [];
        public uint Send(string op, ShaperArgs? args = null, RequestFlags flags = RequestFlags.None, SelectionWire? selection = null, long seed = 0)
        { uint id = (uint)Sent.Count + 1; Sent.Add((id, op, args ?? ShaperArgs.Empty, flags | (Temporary ? RequestFlags.Temporary : 0), selection, seed)); return id; }
        public void Cancel(uint id) => Cancelled.Add(id);
        /// <summary>hotfix-101: Kiln's tick thread (null: at once, as before; the harness's tick in the tick-thread tests).</summary>
        public Action<Action>? Tick { get; set; }
        public void PostToTick(Action work) => (Tick ?? (a => a()))(work);
        public event Action<ShaperGrant>? GrantChanged;
        public event Action<ShaperSelectionState>? SelectionChanged;
        public event Action<ShaperProgress>? Progress;
        public event Action<ShaperResult>? Result;
        public event Action<ShaperRefusal>? Refusal;
        public event Action<ShaperPreview>? Preview;
        public int ResultListeners => Result?.GetInvocationList().Length ?? 0;
        public int RefusalListeners => Refusal?.GetInvocationList().Length ?? 0;
        public void Answer(uint id, bool ok = true, ShaperArgs? data = null) => Result?.Invoke(new(id, "set", ok, 8, 1, "Done", data ?? ShaperArgs.Empty));
        /// <summary>audit-ring: the answer with its own operation, undo entry and words.</summary>
        public void AnswerAs(uint id, string op, long journal, string text) => Result?.Invoke(new(id, op, true, 8, journal, text, ShaperArgs.Empty));
        public void Surface(uint id, int count = 0) => Preview?.Invoke(new(id, PreviewKind.Repainted, .5, default, Enumerable.Repeat(new BuildSurfaceFace(new(0, 0, 0), BuildFaceDirection.PositiveY, 1, BuildBlockKind.Terrain), count).ToArray(), false, count));
        public void Changed() => SelectionChanged?.Invoke(Selection);
        public void GrantChange() => GrantChanged?.Invoke(Grant);
        public void Advance(uint id) => Progress?.Invoke(new(id, ShaperJobState.Running, 5, 10, "Filling"));
        public void Refuse(uint id) => Refusal?.Invoke(new(id, "set", RefusalCode.Base, "You cannot build here."));
        public void Refuse(uint id, RefusalCode code, string text, ShaperArgs? data = null) => Refusal?.Invoke(new(id, "set", code, text, Data: data));
        public void RefuseAs(uint id, string op, RefusalCode code, string text, ShaperArgs? data) => Refusal?.Invoke(new(id, op, code, text, Data: data));
        public void AnswerWith(uint id, string op, string text, ShaperArgs data) => Result?.Invoke(new(id, op, true, 8, 1, text, data));
    }
    [Fact] public void Panel_previews_then_sends_the_frozen_selection_seed_and_switch_only_once()
    {
        var session = new Session(); using var p = new ShaperPanel(session);
        p.SetGrid(.5, default); Assert.True(p.Stage(new("set", true, 42)));
        var preview = Assert.Single(session.Sent); Assert.True(preview.Flags.HasFlag(RequestFlags.Preview));
        Assert.False(p.Apply()); session.Answer(preview.Id); p.Tick(); Assert.True(p.Apply()); Assert.False(p.Apply());
        Assert.Equal(preview.Selection, session.Sent[1].Selection); Assert.Equal(42, session.Sent[1].Seed);
        Assert.True(session.Sent[1].Flags.HasFlag(RequestFlags.Temporary)); Assert.False(session.Sent[1].Flags.HasFlag(RequestFlags.Preview));
        session.Advance(2); p.Tick(); Assert.Equal(.5f, p.Job.Fraction); Assert.True(p.CancelJob()); Assert.False(p.CancelJob());
        Assert.Equal(new uint[] { 2 }, session.Cancelled); session.Answer(2); p.Tick(); Assert.Equal(PreviewPhase.Empty, p.State.Phase);
    }
    [Fact] public void A_preview_dropped_before_its_answer_stops_on_the_server()
    {
        var session = new Session(); using var p = new ShaperPanel(session); p.SetGrid(.5, default);
        p.Stage(new("smooth")); p.Drop(); p.Drop();
        Assert.Equal(new uint[] { 1 }, session.Cancelled);
        p.Stage(new("smooth")); p.Stage(new("smooth")); // another takes its place
        Assert.Equal(new uint[] { 1, 2 }, session.Cancelled);
        session.Changed(); p.Tick(); // another area
        Assert.Equal(new uint[] { 1, 2, 3 }, session.Cancelled);
        // Answered, with its picture still to come; ready; and turned down.
        p.Stage(new("smooth")); session.Answer(4); p.Tick(); p.Drop();
        p.Stage(new("smooth")); session.Answer(5); session.Surface(5); p.Tick(); Assert.Equal(PreviewPhase.Ready, p.State.Phase); p.Drop();
        p.Stage(new("smooth")); session.Refuse(6); p.Tick(); Assert.Equal(PreviewPhase.Empty, p.State.Phase);
        Assert.Equal(new uint[] { 1, 2, 3 }, session.Cancelled);
    }
    [Fact] public void The_number_of_cells_that_comes_later_leaves_the_preview()
    {
        var area = new SelectionWire(SelectionShape.Ellipsoid, new(0, 0, 0, 9, 9, 9), 1, []);
        var session = new Session { Selection = new(2, area, null, null, 0) }; using var p = new ShaperPanel(session); p.SetGrid(.5, default);
        session.Changed(); p.Tick();
        p.Stage(new("smooth"));
        session.Selection = session.Selection with { Cells = 389 }; session.Changed(); p.Tick();
        Assert.Equal(PreviewPhase.Loading, p.State.Phase); Assert.Empty(session.Cancelled);
        session.Changed(); p.Tick(); // anything else that comes is a change
        Assert.Equal(PreviewPhase.Empty, p.State.Phase);
    }
    [Fact] public void Cell_dependent_operation_waits_for_surface_even_if_result_arrives_first()
    {
        var session = new Session(); using var p = new ShaperPanel(session); p.SetGrid(.5, default);
        p.Stage(new("replace")); session.Answer(1); p.Tick(); Assert.False(p.Apply());
        session.Surface(1); p.Tick(); Assert.True(p.Apply());
    }
    [Fact] public void Drop_or_selection_change_rejects_late_surface_and_result()
    {
        var session = new Session(); using var p = new ShaperPanel(session); p.SetGrid(.5, default);
        p.Stage(new("replace")); p.Drop(); session.Surface(1); session.Answer(1); p.Tick(); Assert.False(p.Apply());
        p.Stage(new("set")); session.Changed(); p.Tick(); session.Answer(2); p.Tick(); Assert.False(p.Apply());
    }
    [Fact] public void Chest_point_only_result_is_ready_and_binds_the_resolved_chest()
    {
        var session = new Session(); using var p = new ShaperPanel(session);
        p.Stage(new("chest")); session.Answer(1, data: new ShaperArgs().Set("chest", 41).Set("name", "Wooden chest").Set("x", 1).Set("y", 2).Set("z", 3));
        p.Tick(); Assert.True(p.Apply()); Assert.Equal(41, session.Sent[1].Args.GetLong("expected"));
    }
    [Fact] public void Explicit_zone_marker_only_result_is_ready_without_surface()
    {
        var session = new Session(); using var p = new ShaperPanel(session);
        p.Stage(new("zone")); session.Answer(1, data: new ShaperArgs().Set("preview", "sphere").Set("x", 1).Set("y", 2).Set("z", 3).Set("radius", 5));
        p.Tick(); Assert.True(p.Apply());
    }
    [Fact] public void M1_can_find_the_exact_panel_constructor_and_lifecycle_interface()
    {
        Assert.True(typeof(IShaperPanel).IsAssignableFrom(typeof(ShaperPanel)));
        Assert.NotNull(typeof(ShaperPanel).GetConstructor([typeof(IShaperSession)]));
    }
    [Fact] public void History_summary_can_preview_without_inventing_surface_geometry()
    {
        var session = new Session(); using var p = new ShaperPanel(session);
        p.Stage(new("undo")); session.Answer(1, data: new ShaperArgs().Set("steps", 2).Set("cells", 40).Set("to", 30));
        p.Tick(); Assert.True(p.Apply()); Assert.Equal(30, session.Sent[1].Args.GetLong("to"));
    }
    [Fact] public void Disconnect_forgets_an_in_flight_job_before_the_next_world()
    {
        var session = new Session(); using var p = new ShaperPanel(session); p.SetGrid(.5, default);
        p.Stage(new("set")); session.Answer(1); p.Tick(); p.Apply();
        session.Connected = false; session.Grant = ShaperGrant.None; session.GrantChange(); p.Tick();
        Assert.False(p.Job.Active); Assert.Equal(PreviewPhase.Empty, p.State.Phase);
        session.Connected = true; session.Grant = new Session().Grant; Assert.True(p.Stage(new("set")));
    }
    [Fact] public void Rejected_surface_layer_never_leaves_an_incomplete_preview_ready()
    {
        var session = new Session(); using var p = new ShaperPanel(session);
        p.Stage(new("replace")); session.Surface(1); session.Surface(1, 50_001); session.Answer(1); p.Tick();
        Assert.Equal(PreviewPhase.Empty, p.State.Phase); Assert.False(p.Apply());
    }
    [Fact] public void Refusal_clears_preview_and_revoked_grant_prevents_requests()
    {
        var session = new Session(); using var p = new ShaperPanel(session); p.SetGrid(.5, default);
        p.Stage(new("set")); session.Refuse(1); p.Tick(); Assert.Equal("You cannot build here.", p.Message); Assert.False(p.Apply());
        session.Grant = ShaperGrant.None; session.GrantChange(); p.Tick(); Assert.False(p.Stage(new("set")));
    }
}
