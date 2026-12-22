using System.Globalization;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Ops;
using KilnShaper.Protocol;
using KilnShaper.Selections;

namespace KilnShaper.Panel;

public sealed partial class ShaperPanel : IPreviewHost
{
    private IShaperTool? armedTool;
    private readonly HashSet<BrushDabGate> pendingBrushDabs = [];
    private bool toolRequested; // a refused material can be corrected; Esc explicitly clears this intent
    private ShaperTabs armedTab;
    public bool HasPreview => State.Phase is PreviewPhase.Loading or PreviewPhase.Ready;
    public IShaperTool? ArmedTool => armedTool;
    public string? Stoppable
    {
        get
        {
            lock (gate)
                return !Job.Active || !Job.CanCancel ? null : State.Draft is not { } draft ? HandWords.Place
                    : HandWords.IdOf(draft.Operation, draft.Parameters?.GetValueOrDefault(ShaperToolIds.Material), draft.Parameters?.GetValueOrDefault("fragments"));
        }
    }
    public void StopChange() => CancelJob();
    /// <summary>Puts the tool away, and its preview with it: Enter must not make what is no longer in the hand.</summary>
    public void Disarm()
    {
        lock (gate)
        {
            if (armedTool is PanelTool { OwnPreviewShown: true }) Drop();
            armedTool = null; toolRequested = false; armedTab = ShaperTabs.None;
        }
    }
    public bool ArmTool(PanelDraft draft, string? name = null, double repeatsPerSecond = 0)
    {
        lock (gate)
        {
            if (disposed || !session.Connected || !session.Grant.CanUse) return false;
            session.PutOtherToolsAway();
            // An external draft (//brush) owns its settings. An old card must not describe it or rebuild it as a shape.
            job = null;
            ForgetOtherToolsMessage(null);
            debounce.Cancel();
            return Arm(draft, name, repeatsPerSecond, close: true);
        }
    }
    /// <summary>Arms a tool for the world. Brushes are the direct dab tool (they shape while held, no Enter); everything else
    /// is set down by the first click and made by a click on its preview or by Enter. <paramref name="close"/> hands the world back.</summary>
    private bool Arm(PanelDraft draft, string? name, double repeatsPerSecond, bool close)
    {
        lock (gate)
        {
            if (disposed || !session.Connected || !session.Grant.CanUse) return false;
            armedTab = VariantOf(job)?.Tab ?? (draft.Operation == "brush" ? ShaperTabs.Brush : ShaperTabs.None);
            if (armedTab != ShaperTabs.None && (session.Grant.Tabs & armedTab) == 0) { Disarm(); return false; }
            toolRequested = true;
            // Water only fills a marked area (Fill): an aimed tool or brush never takes it, nor keeps an older material.
            if (draft.Parameters?.GetValueOrDefault(ShaperToolIds.Material) == "water") { armedTool = null; Message = WaterOnlyFill; return false; }
            Drop();
            var snapshot = Snapshot(draft);
            armedTool = draft.Operation == "brush"
                ? PanelBrushTools.Create(session, snapshot, name, Clock, DabRefused, dabs =>
                {
                    pendingBrushDabs.Add(dabs);
                    // level-grass: a dab with the sampled Paint means the switch was wanted. sample-review: this runs inside the
                    // dab gate's lock on the client thread, so it doesn't take the panel's (the panel's Tick takes them the other
                    // way round); one reference write, read under the panel's lock.
                    Volatile.Write(ref sampleReturn, null);
                })
                : new PanelTool(this, snapshot, name ?? PlainOperation(draft.Operation), repeatsPerSecond, job?.Id == "blueprints");
            if (close) Close();
            Signals.Raise(UiSignal.ToolArmed, Clock(), name);
            Message = draft.Operation == "brush" ? ShaperLocale.Get("panel.messages.brush_armed")
                : ShaperLocale.Get("panel.messages.tool_armed", ShaperLocale.Key("confirm"));
            return true;
        }
    }
    /// <summary>R or M turned or mirrored the clipboard on the server (<see cref="IShaperPanel.ClipboardTurned"/>): a paste
    /// preview on screen was built from the old clipboard, and Enter would place that frozen plan unturned. The armed Paste
    /// tool (a blueprint placed from Blueprints, or Paste) previews again at its spot; a staged Ctrl+V paste is staged again.</summary>
    public bool ClipboardTurned()
    {
        lock (gate)
        {
            if (disposed || Job.Active || State.Phase is not (PreviewPhase.Loading or PreviewPhase.Ready) || State.Draft is not { Operation: "paste" } draft)
                return false;
            if (armedTool is PanelTool tool && tool.Restage()) return true;
            return StageAt(draft, frozenSelection);
        }
    }
    /// <summary>The preview on screen is out of date and Enter, a click or the Apply button must not place it: a paste preview
    /// while R or M is turning the clipboard (<see cref="IShaperSession.ClipboardTurnPending"/>), or a preview the wheel or R
    /// has changed whose rebuild is still waiting.</summary>
    private bool PreviewStale() =>
        State.Draft is { Operation: "paste" } && session.ClipboardTurnPending || armedTool is PanelTool { RebuildPending: true } ||
        outOfDate != 0 && outOfDate == State.PreviewId;
    private uint outOfDate; // the preview a feature's tool is about to ask for again
    uint IPreviewHost.PreviewShown { get { lock (gate) return HasPreview ? State.PreviewId : 0; } }
    bool IPreviewHost.PreviewReady { get { lock (gate) return State.Phase == PreviewPhase.Ready && !PreviewStale(); } }
    bool IPreviewHost.Making { get { lock (gate) return Job.Active; } }
    void IPreviewHost.SayStillMaking() { lock (gate) SayStillMaking(); }
    void IPreviewHost.OutOfDate(uint preview) { lock (gate) outOfDate = preview; }
    /// <summary>The cells the preview covers, where the client knows them; its tool's when it came from the hand. A paste, and
    /// what features stage ("prop-place"), don't use the area the preview was sent with.</summary>
    private CellBox? PreviewBox(PanelTool? own) => State.Draft is not { } draft ? null
        : draft.Operation == "paste" ? own?.Spot
        : draft.Operation is "undo" or "redo" || draft.Operation.Contains('-') ? null : frozenSelection?.Bounds;
    /// <summary>A click while a change runs: nothing is made or moved, and the player hears why.</summary>
    private void SayStillMaking() => SayUnseen(ShaperLocale.Get("toasts.still_making", ShaperLocale.Key("back")));
    /// <summary>Tells the player something with the panel closed (the game's toast).</summary>
    internal Action<string>? Say { get; set; }
    private uint brushSetUpId;
    /// <summary>s3-brush: Start shaping arms Shaper mode's brush as before, and sets the player's Shaper Brush up the way
    /// <c>//brush</c> does (one is given when the bag has none); the server's answer says so.</summary>
    private void StartShaping(PanelDraft draft, string name)
    {
        if (!Arm(draft, name, 0, close: true)) return;
        lock (gate) brushSetUpId = session.Send("brush", Ops.BrushPreset.PanelSetUp(draft.Parameters));
    }
    private bool ReadBrushSetUp(uint id, string text)
    {
        if (id != brushSetUpId || brushSetUpId == 0) return false;
        brushSetUpId = 0;
        Message = text;
        SayUnseen(text);
        return true;
    }
    /// <summary>A dab turned down for a reason the player should hear (not Busy): the footer has it, and since brushes work
    /// with the card closed, a toast says it once per held stroke (by its reason: how far a protected object is changes while
    /// the player walks). A brush that found no ground is left to the client's own
    /// hint (<see cref="ShaperClient.OnRefusal"/>).</summary>
    private void DabRefused(ShaperRefusal r) => incoming.Enqueue(() =>
    {
        Message = r.Text;
        if (r.Code != RefusalCode.Nothing) SayUnseen(r.Text, "dab:" + r.Code);
    });
    private static PanelDraft Snapshot(PanelDraft draft) => draft.Parameters is null ? draft : draft with
    { Parameters = new System.Collections.ObjectModel.ReadOnlyDictionary<string, string>(new Dictionary<string, string>(draft.Parameters)) };
    private sealed class PanelTool(ShaperPanel panel, PanelDraft original, string name, double repeats, bool blueprint) : IShaperTool,
        KilnShaper.Preview.IAimLookTool, IShaperTurnTool
    {
        public KilnShaper.Preview.AimToolState AimLook
        {
            get
            {
                var now = draft;
                return KilnShaper.Preview.AimToolState.ForShape(KilnShaper.Preview.AimShape.Of(now.Operation, now.Parameters, offsetY,
                    now.Operation == "wedge" ? panel.SafeWedgeLook() : null));
            }
        }
        private PanelDraft draft = original;
        private int offsetY;
        // Where the player set it down (the aimed cell, the lift not in it), and the preview that shows it there: what it was
        // asked for with, so that a wheel turned back to it asks for nothing.
        private CellPos? spot;
        private uint previewId;
        private (CellPos Spot, PanelDraft Draft, int Lift) shown;
        // The wheel or R changed it since: the preview is asked for again, now or when the last rebuild is old enough.
        private bool rebuildPending;
        private long? lastRebuildAt;
        /// <summary>The wheel and R ask the server for a new preview at most this often (the server's previews are 3 a second).</summary>
        internal const long RebuildGapMs = 350;
        public string Name => name;
        public string Summary => Said().Summary;
        public string ClickHint => ShaperLocale.Get("panel.strip.click_hint", ShaperLocale.Key("confirm"));
        public HandTool? InHand => Said();
        // What the tool says of itself (the Wedge with its slope readout), made when the draft, the lift, the player's keys or the
        // language change (never per tick). One reference, so no thread sees one draft with another's words.
        private sealed record Line(PanelDraft Of, int Lift, ShortcutMap Keys, string Language, HandTool Is);
        private Line? line;
        private HandTool Said()
        {
            var now = draft;
            int lift = offsetY;
            var keys = ShaperShortcuts.Display;
            string language = HandWords.Language;
            if (Volatile.Read(ref line) is { } kept && ReferenceEquals(kept.Of, now) && kept.Lift == lift && ReferenceEquals(kept.Keys, keys) && kept.Language == language)
                return kept.Is;
            var made = Describe(now) with { Click = ClickHint, Lift = lift };
            Volatile.Write(ref line, new(now, lift, keys, language, made));
            return made;
        }
        private HandTool Describe(PanelDraft shown)
        {
            var p = shown.Parameters;
            if (shown.Operation == "paste")
                return new(blueprint ? HandKind.Blueprint : HandKind.Paste, "paste", name) { Keys = HandKeys.Turn | HandKeys.Mirror | HandKeys.Lift };
            if (shown.Operation == "clearcube")
                return new(HandKind.ClearCube, "clearcube", name)
                {
                    Summary = ShaperLocale.Get("panel.strip.clearcube", name, ClearSize(p)), Size = ClearSize(p), Keys = HandKeys.Size | HandKeys.Lift,
                };
            bool wedge = shown.Operation == "wedge", high = ShapeChoices.HasHeight(shown.Operation, p?.GetValueOrDefault(ShaperToolIds.Kind));
            return new(HandKind.Shape, shown.Operation, name)
            {
                Summary = wedge ? WedgeSummary(shown) : ShaperLocale.Get("panel.strip.size", name, p?.GetValueOrDefault("radius") ?? "4") +
                    (high ? ShaperLocale.Get("panel.strip.height", p?.GetValueOrDefault("height") ?? "8") : ""),
                Size = p is null ? 4 : ShaperToolText.Number(p, "radius", 4),
                Height = high ? p is null ? 8 : (int)ShaperToolText.Number(p, "height", 8) : null,
                Material = HandMaterial.Of(p),
                Keys = HandKeys.Size | HandKeys.Lift | (wedge ? HandKeys.Turn : 0),
            };
        }
        // The side the Wedge's last staged preview faces (Face me resolved at its click).
        private string? shownFacing;
        private string WedgeSummary(PanelDraft shown)
        {
            var p = shown.Parameters ?? new Dictionary<string, string>();
            int r = Radius(p), h = int.TryParse(p.GetValueOrDefault("height", "8"), out int parsed) ? Math.Clamp(parsed, 1, KernelArgs.NoMax) : 8;
            WedgeOptions.TryAngle(p.GetValueOrDefault(ShaperToolIds.Angle), out int degrees);
            string sized = ShaperLocale.Get("panel.strip.size", Name, p.GetValueOrDefault("radius") ?? "4") +
                ShaperLocale.Get("panel.strip.height", p.GetValueOrDefault("height") ?? "8");
            string slope = WedgeReadout.Text(checked(2 * r + 1), h, degrees);
            return slope.Length == 0 ? sized : sized + " · " + slope;
        }
        /// <summary>R while the Wedge is aimed: its low side a quarter turn on (from the camera's side for Face me). A preview on
        /// screen is built again at the same spot; false for every other tool.</summary>
        public bool Turn(int quarters)
        {
            lock (panel.gate)
            {
                if (panel.disposed || draft.Operation != "wedge" || quarters % 4 == 0) return false;
                var parameters = draft.Parameters is null ? new Dictionary<string, string>() : new(draft.Parameters);
                // Face me turns from the side the preview on screen shows (resolved at its click), else from the camera's now.
                string? word = parameters.GetValueOrDefault(ShaperToolIds.Facing);
                if (WedgeOptions.TryFacing(word, out var fixedSide) && fixedSide is null && OwnPreviewShown) word = shownFacing;
                var from = panel.WedgeFacingNow(word) ?? WedgeOperation.FallbackFacing;
                var side = WedgeOptions.Turn(from, quarters);
                parameters[ShaperToolIds.Facing] = panel.wedgeFacing = KilnShaper.Operations.ShaperText.Face(side);
                draft = draft with { Parameters = parameters };
                panel.EscapeToast(ShaperLocale.Get("panel.shapes.wedge_turned", WedgeFacingLabel(KilnShaper.Operations.ShaperText.Face(side))));
                Changed();
                return true;
            }
        }
        public double RepeatPerSecond => Math.Clamp(repeats, 0, 60);
        /// <summary>Left click: on its preview it makes it (once the preview is there: a double click never makes what nobody saw),
        /// anywhere else it sets it down there.</summary>
        public void Primary(ShaperToolClick click)
        {
            lock (panel.gate)
            {
                if (panel.disposed) return;
                if (panel.Job.Active) { panel.SayStillMaking(); return; }
                if (panel.PreviewInHand is { OfHand: true } preview && preview.IsAimedAt(click.Cell, click.Ray, panel.session.Grid)) panel.Apply();
                else Stage(click.Cell);
            }
        }
        /// <summary>Right click: picks it up again, so it follows the crosshair. With nothing set down it does nothing.</summary>
        public bool Secondary(ShaperToolClick click)
        {
            lock (panel.gate) if (OwnPreviewShown) PickUp();
            return true;
        }
        private void PickUp() { panel.Drop(); spot = null; rebuildPending = false; }
        /// <summary>This tool's own preview is on screen (waiting or ready), at <see cref="SetDownAt"/>.</summary>
        internal bool OwnPreviewShown => spot is not null && previewId != 0 && panel.State.PreviewId == previewId &&
            panel.State.Phase is PreviewPhase.Loading or PreviewPhase.Ready;
        /// <summary>The cell the player set it down at.</summary>
        internal CellPos? SetDownAt => spot;
        /// <summary>The cell its preview was asked for at: the lift is in it.</summary>
        internal CellBox? Spot => spot is null ? null : new(shown.Spot.X, shown.Spot.Y + shown.Lift, shown.Spot.Z, 1, 1, 1);
        /// <summary>The preview on screen is out of date and its rebuild has not been asked for yet.</summary>
        internal bool RebuildPending => rebuildPending && OwnPreviewShown;
        /// <summary>The clipboard was turned or mirrored: this tool's paste preview is built again at the same spot, and stays this
        /// tool's (a click on it still makes it). False when it has no paste preview showing.</summary>
        internal bool Restage()
        {
            lock (panel.gate)
            {
                if (panel.disposed || panel.Job.Active || draft.Operation != "paste" || !OwnPreviewShown) return false;
                return Stage(spot!.Value);
            }
        }
        /// <summary>The wheel or R changed what is in the hand. Set down, its preview is built again where it stands; else only
        /// what follows the crosshair changes. Panel lock held.</summary>
        private void Changed()
        {
            rebuildPending = OwnPreviewShown && !panel.Job.Active && (shown.Spot != spot || shown.Lift != offsetY || !Same(shown.Draft, draft));
            if (rebuildPending) Rebuild();
        }
        private static bool Same(PanelDraft a, PanelDraft b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a.Parameters is not { } of || b.Parameters is not { } with || of.Count != with.Count) return false;
            foreach (var (key, value) in of) if (with.GetValueOrDefault(key) != value) return false;
            return true;
        }
        /// <summary>The wheel in the air: its preview goes nearer or farther with the aim point.</summary>
        public void Push(CellPos from, CellPos to)
        {
            lock (panel.gate)
            {
                if (panel.disposed || !OwnPreviewShown || panel.Job.Active || from == to || spot is not { } at) return;
                spot = new(at.X + to.X - from.X, at.Y + to.Y - from.Y, at.Z + to.Z - from.Z);
                Changed();
            }
        }
        /// <summary>The panel's tick: a rebuild that had to wait is asked for now. Panel lock held.</summary>
        internal void Tick()
        {
            if (!rebuildPending) return;
            if (!OwnPreviewShown || panel.Job.Active) rebuildPending = false;
            else Rebuild();
        }
        /// <summary>Asks for the changed preview: at once, or (a fast wheel) when the last rebuild is <see cref="RebuildGapMs"/> old,
        /// so only what the wheel stops at is asked of the server. One that can't be asked for puts the preview away.</summary>
        private void Rebuild()
        {
            long now = panel.Clock();
            if (lastRebuildAt is { } was && now - was < RebuildGapMs) return;
            lastRebuildAt = now;
            if (!Stage(spot!.Value)) PickUp();
        }
        /// <summary>Sets it down at <paramref name="at"/>: asks for its preview there, the lift added. Panel lock held.</summary>
        private bool Stage(CellPos at)
        {
            CellPos cell;
            try { cell = new(at.X, checked(at.Y + offsetY), at.Z); }
            catch (OverflowException) { return false; }
            var parameters = draft.Parameters is null ? new Dictionary<string, string>() : new(draft.Parameters);
            parameters["center"] = parameters["at"] = ShaperArgs.FormatCell(cell);
            if (draft.Operation == "wedge")
            {
                // Face me is the side at the click. Built again where it stands (a new size, a lift) it keeps that side, wherever the
                // player looks from by now.
                if (at == spot && OwnPreviewShown && shownFacing is not null && WedgeOptions.TryFacing(parameters.GetValueOrDefault(ShaperToolIds.Facing), out var side) && side is null)
                    parameters[ShaperToolIds.Facing] = shownFacing;
                else panel.ResolveWedgeAtClick(parameters);
                shownFacing = parameters.GetValueOrDefault(ShaperToolIds.Facing);
            }
            SelectionWire? footprint = null;
            // The ghost's own rule (the lift is in the cell already), so what is sent is what the player saw.
            var rule = KilnShaper.Preview.AimShape.Of(draft.Operation, parameters, lift: 0);
            if (rule.Kind != KilnShaper.Preview.AimShapeKind.Point)
            {
                if (rule.Box(cell) is not { } box) return false;
                footprint = new(SelectionShape.Cuboid, box, 1, []);
            }
            if (!panel.StageAt(draft with { Parameters = parameters }, footprint)) return false;
            spot = at; previewId = panel.State.PreviewId;
            shown = (at, draft, offsetY); rebuildPending = false;
            return true;
        }
        private static int ClearSize(IReadOnlyDictionary<string, string>? parameters) =>
            int.TryParse(parameters?.GetValueOrDefault(ShaperToolIds.Size), NumberStyles.Integer, CultureInfo.InvariantCulture, out int s)
                ? Math.Clamp(s, Ops.ClearCubeOperation.MinSize, Ops.ClearCubeOperation.MaxSize)
                : Ops.ClearCubeOperation.DefaultSize;

        // A typed brush size may be fractional (2.5); the server reaches ceil(radius) cells, so the marker and wheel do too.
        private static int Radius(IReadOnlyDictionary<string, string> parameters) =>
            double.TryParse(parameters.GetValueOrDefault("radius", "4"), NumberStyles.Float, CultureInfo.InvariantCulture, out double r) &&
            double.IsFinite(r) ? (int)Math.Clamp(Math.Ceiling(r), 0, BrushPreset.MaxSize) : 4;
        /// <summary>Q + wheel: up and down, at most 256 cells either way. Shift + wheel: its size; a copy has none to change.</summary>
        public bool TryWheel(int steps, KeyMods mods, bool vertical)
        {
            lock (panel.gate)
            {
                if (vertical) { offsetY = PanelNumbers.Step(offsetY, steps, -256, 256); Changed(); return true; }
                if ((mods & KeyMods.Shift) == 0) return false;
                if (draft.Operation == "paste") return true;
                var parameters = draft.Parameters is null ? new Dictionary<string, string>() : new(draft.Parameters);
                if (draft.Operation == "clearcube")
                {
                    panel.clearSize = PanelNumbers.Step(ClearSize(parameters), steps * 2, Ops.ClearCubeOperation.MinSize, Ops.ClearCubeOperation.MaxSize);
                    parameters[ShaperToolIds.Size] = panel.clearSize.ToString(CultureInfo.InvariantCulture);
                }
                else
                {
                    panel.radius = PanelNumbers.Step(Radius(parameters), steps, 1, 128);
                    parameters["radius"] = parameters["size"] = panel.radius.ToString(CultureInfo.InvariantCulture);
                }
                draft = draft with { Parameters = parameters };
                Changed();
                return true;
            }
        }
    }
}
