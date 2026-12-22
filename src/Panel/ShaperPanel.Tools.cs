using System.Globalization;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Ops;
using KilnShaper.Protocol;
using KilnShaper.Selections;

namespace KilnShaper.Panel;

public sealed partial class ShaperPanel
{
    private IShaperTool? armedTool;
    private readonly HashSet<BrushDabGate> pendingBrushDabs = [];
    private bool toolRequested; // a refused material can be corrected; Esc explicitly clears this intent
    private ShaperTabs armedTab;
    public bool HasPreview => State.Phase is PreviewPhase.Loading or PreviewPhase.Ready;
    public IShaperTool? ArmedTool => armedTool;
    public void Disarm() { lock (gate) { armedTool = null; toolRequested = false; armedTab = ShaperTabs.None; } }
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
    /// previews on the first click and applies on the second or on Enter. <paramref name="close"/> hands the world back.</summary>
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
    /// while R or M is turning the clipboard (<see cref="IShaperSession.ClipboardTurnPending"/>), or a preview Q+wheel has
    /// moved whose rebuild is still waiting.</summary>
    private bool PreviewStale() =>
        State.Draft is { Operation: "paste" } && session.ClipboardTurnPending || armedTool is PanelTool { LiftPending: true };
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
    private bool ReadBrushSetUp(uint id, bool ok, string text)
    {
        if (id != brushSetUpId || brushSetUpId == 0) return false;
        brushSetUpId = 0;
        Message = text;
        if (!ok) SayUnseen(text);
        else if (!FooterShows) EscapeToast(text);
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
                var shown = draft;
                return KilnShaper.Preview.AimToolState.ForShape(KilnShaper.Preview.AimShape.Of(shown.Operation, shown.Parameters, offsetY,
                    shown.Operation == "wedge" ? panel.SafeWedgeLook() : null));
            }
        }
        private PanelDraft draft = original;
        private CellPos? last;
        private uint previewId;
        private int offsetY;
        // The height offset the preview on screen was built with, and whether Q+wheel has moved past it (the rebuild waits).
        private int shownOffset;
        private bool liftPending;
        private long? lastLiftAt;
        /// <summary>Q+wheel asks the server for a moved preview at most this often (the server's previews are 3 a second).</summary>
        internal const long LiftGapMs = 350;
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
            var shown = draft;
            int lift = offsetY;
            var keys = ShaperShortcuts.Display;
            string language = HandWords.Language;
            if (Volatile.Read(ref line) is { } kept && ReferenceEquals(kept.Of, shown) && kept.Lift == lift && ReferenceEquals(kept.Keys, keys) && kept.Language == language)
                return kept.Is;
            var made = Describe(shown) with { Click = ClickHint, Lift = lift };
            Volatile.Write(ref line, new(shown, lift, keys, language, made));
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
        /// screen is built again at the same spot; false for every other tool (R turns the clipboard).</summary>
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
                if (OwnPreviewShown && !panel.Job.Active)
                {
                    if (!StageWanted()) { panel.Drop(); last = null; }
                }
                else { liftPending = false; panel.Drop(); last = null; }
                return true;
            }
        }
        public double RepeatPerSecond => Math.Clamp(repeats, 0, 60);
        public void Primary(ShaperToolClick click)
        {
            lock (panel.gate)
            {
                if (panel.disposed || panel.Job.Active) return;
                CellPos at;
                try { at = new(click.Cell.X, checked(click.Cell.Y + offsetY), click.Cell.Z); }
                catch (OverflowException) { return; }
                bool ownPreview = previewId != 0 && panel.State.PreviewId == previewId;
                if (ownPreview && last == at && panel.State.Phase == PreviewPhase.Loading) return;
                if (ownPreview && last == at && panel.State.Phase == PreviewPhase.Ready) { panel.Apply(); return; }
                StageCell(at);
            }
        }
        /// <summary>This tool's own preview is on screen (waiting or ready), at <see cref="last"/>.</summary>
        internal bool OwnPreviewShown => last is not null && previewId != 0 && panel.State.PreviewId == previewId &&
            panel.State.Phase is PreviewPhase.Loading or PreviewPhase.Ready;
        /// <summary>The cell its preview was asked for at.</summary>
        internal CellBox? Spot => last is { } at ? new(at.X, at.Y, at.Z, 1, 1, 1) : null;
        /// <summary>Q+wheel moved a preview on screen and its rebuild has not been asked for yet: what shows is out of date.</summary>
        internal bool LiftPending => liftPending && OwnPreviewShown;
        /// <summary>The clipboard was turned or mirrored: this tool's paste preview is built again at the same spot (with a Q+wheel
        /// lift still waiting, at the lifted spot), and stays this tool's (a click there still applies it). False when it has no
        /// paste preview showing.</summary>
        internal bool Restage()
        {
            lock (panel.gate)
            {
                if (panel.disposed || panel.Job.Active || draft.Operation != "paste" || !OwnPreviewShown) return false;
                return StageWanted();
            }
        }
        /// <summary>Previews the shown spot again with the height the wheel has now.</summary>
        private bool StageWanted()
        {
            var at = last!.Value;
            try { return StageCell(new(at.X, checked(at.Y + (offsetY - shownOffset)), at.Z)); }
            catch (OverflowException) { return false; }
        }
        /// <summary>The panel's tick: a Q+wheel lift that had to wait is asked for now. Panel lock held.</summary>
        internal void Tick()
        {
            if (!liftPending) return;
            if (!OwnPreviewShown || panel.Job.Active) { liftPending = false; return; }
            Lift();
        }
        /// <summary>Moves the preview on screen to the wheel's height: at once, or (a fast wheel) when the last move is
        /// <see cref="LiftGapMs"/> old, so only the height the wheel stops at is asked of the server. A move the server refuses,
        /// or one that can't be asked, puts the preview away. Panel lock held.</summary>
        private void Lift()
        {
            long now = panel.Clock();
            if (lastLiftAt is { } was && now - was < LiftGapMs) return;
            liftPending = false;
            lastLiftAt = now;
            if (!StageWanted()) { panel.Drop(); last = null; }
        }
        /// <summary>Previews the tool at <paramref name="at"/> (the height offset already in it).</summary>
        private bool StageCell(CellPos at)
        {
            var parameters = draft.Parameters is null ? new Dictionary<string, string>() : new(draft.Parameters);
            parameters["center"] = parameters["at"] = ShaperArgs.FormatCell(at);
            if (draft.Operation == "wedge") { panel.ResolveWedgeAtClick(parameters); shownFacing = parameters.GetValueOrDefault(ShaperToolIds.Facing); }
            SelectionWire? footprint = null;
            // The ghost's own rule (the lift is in the cell already), so what is sent is what the player saw.
            var rule = KilnShaper.Preview.AimShape.Of(draft.Operation, parameters, lift: 0);
            if (rule.Kind != KilnShaper.Preview.AimShapeKind.Point)
            {
                if (rule.Box(at) is not { } box) return false;
                footprint = new(SelectionShape.Cuboid, box, 1, []);
            }
            if (!panel.StageAt(draft with { Parameters = parameters }, footprint)) return false;
            last = at; previewId = panel.State.PreviewId;
            shownOffset = offsetY; liftPending = false;
            return true;
        }
        public bool Secondary(ShaperToolClick click) { panel.Drop(); last = null; return true; }
        private static int ClearSize(IReadOnlyDictionary<string, string>? parameters) =>
            int.TryParse(parameters?.GetValueOrDefault(ShaperToolIds.Size), NumberStyles.Integer, CultureInfo.InvariantCulture, out int s)
                ? Math.Clamp(s, Ops.ClearCubeOperation.MinSize, Ops.ClearCubeOperation.MaxSize)
                : Ops.ClearCubeOperation.DefaultSize;

        // A typed brush size may be fractional (2.5); the server reaches ceil(radius) cells, so the marker and wheel do too.
        private static int Radius(IReadOnlyDictionary<string, string> parameters) =>
            double.TryParse(parameters.GetValueOrDefault("radius", "4"), NumberStyles.Float, CultureInfo.InvariantCulture, out double r) &&
            double.IsFinite(r) ? (int)Math.Clamp(Math.Ceiling(r), 0, BrushPreset.MaxSize) : 4;
        public bool TryWheel(int steps, KeyMods mods, bool vertical)
        {
            lock (panel.gate)
            {
                if (vertical)
                {
                    // Q+wheel: a preview on screen moves up or down with the height (a placed blueprint follows the wheel as a
                    // paste does); with none, the next click lands higher or lower. The height stays within 256 cells either way.
                    int before = offsetY;
                    offsetY = PanelNumbers.Step(offsetY, steps, -256, 256);
                    if (offsetY == before) return true;
                    if (OwnPreviewShown && !panel.Job.Active)
                    {
                        if (offsetY == shownOffset) liftPending = false; // back where the preview is
                        else { liftPending = true; Lift(); }
                        return true;
                    }
                    liftPending = false;
                    panel.Drop(); last = null; return true;
                }
                if (draft.Operation == "brush" && (mods & KeyMods.Alt) != 0)
                {
                    var brushParameters = draft.Parameters is null ? new Dictionary<string, string>() : new(draft.Parameters);
                    double value = double.TryParse(brushParameters.GetValueOrDefault("strength", "1"), NumberStyles.Float,
                        CultureInfo.InvariantCulture, out double parsed) && double.IsFinite(parsed) ? parsed : 1;
                    int nextStrength = PanelNumbers.Step((int)Math.Round(value * 100), steps * 5, 1, 100);
                    brushParameters["strength"] = (nextStrength / 100d).ToString("R", CultureInfo.InvariantCulture);
                    draft = draft with { Parameters = brushParameters };
                    panel.strength = nextStrength; panel.Drop(); last = null;
                    return true;
                }
                if ((mods & KeyMods.Shift) == 0) return false;
                var parameters = draft.Parameters is null ? new Dictionary<string, string>() : new(draft.Parameters);
                if (draft.Operation == "clearcube")
                {
                    int nextSize = PanelNumbers.Step(ClearSize(parameters), steps * 2, Ops.ClearCubeOperation.MinSize, Ops.ClearCubeOperation.MaxSize);
                    parameters[ShaperToolIds.Size] = nextSize.ToString(CultureInfo.InvariantCulture);
                    draft = draft with { Parameters = parameters };
                    panel.clearSize = nextSize; panel.Drop(); last = null;
                    return true;
                }
                int current = Radius(parameters);
                int next = PanelNumbers.Step(current, steps, 1, draft.Operation == "brush" ? 64 : 128);
                parameters["radius"] = parameters["size"] = next.ToString(CultureInfo.InvariantCulture);
                draft = draft with { Parameters = parameters };
                panel.radius = next; panel.Drop(); last = null;
                return true;
            }
        }
    }
}
