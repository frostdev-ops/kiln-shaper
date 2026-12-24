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
    // The card's tool the thing in the hand was made from; null for a typed command's, whose numbers are its own.
    private JobVariant? armedFor;
    /// <summary>What the wheel sets on the tool in the hand is its card's number too.</summary>
    private bool ArmedIsCards => armedFor is not null && ReferenceEquals(armedFor, numbersFor);
    public bool HasPreview => State.Phase is PreviewPhase.Loading or PreviewPhase.Ready;
    public IShaperTool? ArmedTool => armedTool;
    public string? Stoppable
    {
        get
        {
            lock (gate)
                return !Job.Active || !Job.CanCancel ? null : State.Draft is not { } draft ? HandWords.Place : IdOf(draft);
        }
    }
    private static string IdOf(PanelDraft draft) => HandWords.IdOf(draft.Operation, draft.Parameters?.GetValueOrDefault(ShaperToolIds.Material),
        draft.Parameters?.GetValueOrDefault("fragments"), draft.Parameters?.GetValueOrDefault("action"));
    public void StopChange() => CancelJob();
    /// <summary>Puts the tool away, and its preview with it: Enter must not make what is no longer in the hand.</summary>
    public void Disarm()
    {
        lock (gate)
        {
            if (armedTool is PanelTool { OwnPreviewShown: true }) Drop();
            SyncArmedSettings();
            armedTool = null; toolRequested = false; armedTab = ShaperTabs.None;
        }
    }
    public bool ArmTool(PanelDraft draft, string? name = null, double repeatsPerSecond = 0)
    {
        lock (gate)
        {
            if (disposed || !session.Connected || !session.Grant.CanUse) return false;
            session.PutOtherToolsAway();
            SyncArmedSettings();
            // An external draft (//brush) owns its settings. An old card must not describe it or rebuild it as a shape.
            job = null;
            blueprintProtected = false;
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
            armedFor = VariantOf(job);
            var snapshot = Snapshot(draft);
            armedTool = draft.Operation == "brush"
                ? PanelBrushTools.Create(session, snapshot, name, Clock, DabRefused, dabs =>
                {
                    pendingBrushDabs.Add(dabs);
                    // level-grass: a dab with the sampled Paint means the switch was wanted. sample-review: this runs inside the
                    // dab gate's lock on the client thread, so it doesn't take the panel's (the panel's Tick takes them the other
                    // way round); one reference write, read under the panel's lock.
                    Volatile.Write(ref sampleReturn, null);
                    Volatile.Write(ref changeSampled, null);
                })
                : new PanelTool(this, snapshot, name ?? PlainOperation(draft.Operation), repeatsPerSecond, job?.Id == "blueprints");
            if (close) Close();
            Signals.Raise(UiSignal.ToolArmed, Clock(), name);
            Message = KilnShaper.Preview.BrushLook.WantsChange(draft.Operation == "brush" ? snapshot.Parameters : null) ? ShaperLocale.Get("panel.enter.pick_from")
                : draft.Operation == "brush" ? ShaperLocale.Get("panel.messages.brush_armed")
                : ShaperLocale.Get("panel.messages.tool_armed", ShaperLocale.Key("confirm"));
            return true;
        }
    }

    /// <inheritdoc/>
    public bool PickUpCopy()
    {
        lock (gate)
        {
            var copy = ShaperJobs.ById("copy")!;
            // Picked again it is a fresh one at the crosshair: a preview set down before is gone, as with every pick.
            return Choose(copy, copy.Variants.First(v => v.Op == "paste")) && armedTool is PanelTool;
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
    /// <summary>How long a picture is on screen before a click on it counts.</summary>
    internal const long SeenMs = 500;
    private long pictureAt; // when the picture on screen came, or last changed
    private long madeAt;    // when the player last made a change
    bool IPreviewHost.PreviewSeen(in ShaperToolClick click) { lock (gate) return PreviewSeen(click); }
    private bool PreviewSeen(in ShaperToolClick click) => Clock() - click.AgoMs - pictureAt >= SeenMs;
    void IPreviewHost.SayStillMaking() { lock (gate) SayStillMaking(); }
    void IPreviewHost.OutOfDate(uint preview) { lock (gate) outOfDate = preview; }
    /// <summary>The cells the preview covers, where the client knows them; its tool's when it came from the hand. A paste, and
    /// what features stage ("prop-place"), don't use the area the preview was sent with.</summary>
    private CellBox? PreviewBox(PanelTool? own) => State.Draft is not { } draft ? null
        : own is not null ? own.Box
        : draft.Operation == "paste" ? null
        : draft.Operation is "undo" or "redo" || draft.Operation.Contains('-') ? null
        // Raise, Lower and Level reach past the marked area, but the marked area is what the player marked
        : AreaReach.Reaches(draft.Operation) && session.Selection.Selection is { } marked ? marked.Bounds : frozenSelection?.Bounds;
    /// <summary>A click while a change runs: nothing is made or moved, and the player hears why.</summary>
    private void SayStillMaking() => SayUnseen(Message = ShaperLocale.Get("toasts.still_making", ShaperLocale.Key("back")));
    /// <summary>Tells the player something with the panel closed (the game's toast).</summary>
    internal Action<string>? Say { get; set; }
    private uint brushSetUpId;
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
    private bool AimsShapes => (session.ServerCan & ServerCan.AimedShapes) != 0;
    private static PanelDraft Snapshot(PanelDraft draft) => draft.Parameters is null ? draft : draft with
    { Parameters = new System.Collections.ObjectModel.ReadOnlyDictionary<string, string>(new Dictionary<string, string>(draft.Parameters)) };
    private sealed class PanelTool(ShaperPanel panel, PanelDraft original, string name, double repeats, bool blueprint) : IShaperTool,
        KilnShaper.Preview.IAimLookTool, IShaperTurnTool
    {
        public KilnShaper.Preview.AimToolState AimLook
        {
            get
            {
                lock (panel.gate)
                {
                    var state = KilnShaper.Preview.AimToolState.ForShape(Rule(draft.Parameters, offsetY, Looks ? panel.SafeWedgeLook() : null, panel.LinesUpWith));
                    return !OwnPreviewShown ? state : state with
                    {
                        Down = (Rule(draft.Parameters, offsetY, front, beside), spot!.Value),
                        Building = panel.State.Phase != PreviewPhase.Ready || panel.PreviewStale(),
                    };
                }
            }
        }
        private PanelDraft draft = WithAimed(original);
        private int offsetY;
        // Where the player set it down (the cell it starts at, the lift not in it, and the cell that was aimed at), the side that was
        // toward them, the piece it was lined up with there (it stays with that one, whatever is the last piece by now), and the preview
        // that shows it there: what it was asked for with, so that a wheel turned back to it asks for nothing.
        private CellPos? spot;
        private CellPos aimed;
        private ShaperFace? front;
        private PlacedPiece? beside;
        private uint previewId;
        private (CellPos Spot, PanelDraft Draft, int Lift, CellBox? Box, bool OfCopy) shown;
        // The marked corner its lowest corner stays on, through a lift, a turn and a mirror, until a click sets it down elsewhere, the
        // wheel pushes it or it is picked up.
        private CellPos? pinned;
        // The Thick line's first end, set by its first click.
        private CellPos? start;
        private bool IsLine => draft.Operation == "line";
        // What stands by its side toward the player.
        private bool Looks => draft.Operation is "wedge" or "arch" or "paste";
        /// <summary>An aimed arch faces the player, is as deep as it is thick and opens the wall it stands in, unless its card said
        /// otherwise.</summary>
        private static PanelDraft WithAimed(PanelDraft draft)
        {
            if (draft.Operation != "arch") return draft;
            var p = draft.Parameters is null ? new Dictionary<string, string>() : new Dictionary<string, string>(draft.Parameters);
            p.TryAdd(ShaperToolIds.Facing, WedgeOptions.Me);
            p.TryAdd(ShaperToolIds.Depth, p.GetValueOrDefault(ShaperToolIds.Thickness) ?? "1");
            p.TryAdd(ShaperToolIds.Open, "1");
            return draft with { Parameters = p };
        }
        /// <summary>The box it takes for a click, the same for the ghost and for what is sent. <paramref name="look"/>: the side toward
        /// the player. <paramref name="last"/>: the piece a copy lines up with.</summary>
        private KilnShaper.Preview.AimShape Rule(IReadOnlyDictionary<string, string>? parameters, int lift, ShaperFace? look, PlacedPiece? last)
        {
            if (draft.Operation == "paste")
                return KilnShaper.Preview.AimShape.OfCopy(panel.session.Copy, look, lift) with
                {
                    AlignTo = last?.Box,
                    // The piece this tool placed last has that lift in it already.
                    AlignLift = last is { } piece && ReferenceEquals(piece.Tool, this) ? lift - piece.Lift : lift,
                };
            var rule = KilnShaper.Preview.AimShape.Of(draft.Operation, parameters, lift, look);
            if (IsLine) rule = rule with { Start = start };
            return panel.AimsShapes ? rule : rule.OnOldServer(panel.session.Selection.Pos1, panel.session.Selection.Pos2);
        }
        // The wheel or R changed it since: the preview is asked for again, now or when the last rebuild is old enough.
        private bool rebuildPending;
        private long? lastRebuildAt;
        /// <summary>The wheel and R ask the server for a new preview at most this often (the server's previews are 3 a second).</summary>
        internal const long RebuildGapMs = 350;
        public string Name => name;
        public string Summary => Said().Summary;
        public string ClickHint => ShaperLocale.Get("panel.strip.click_hint", ShaperLocale.Key("confirm"));
        public HandTool? InHand => Said();
        // What the tool says of itself (the Wedge with its slope readout), made when the draft, the lift, the player's copy, their keys or
        // the language change (never per tick). One reference, so no thread sees one draft with another's words.
        private sealed record Line(PanelDraft Of, int Lift, CellBox? Copy, ShortcutMap Keys, string Language, bool Turns, bool Takes, HandTool Is);
        private Line? line;
        private HandTool Said()
        {
            var now = draft;
            int lift = offsetY;
            var copy = now.Operation == "paste" ? panel.session.Copy : null;
            var keys = ShaperShortcuts.Display;
            string language = HandWords.Language;
            bool turns = now.Operation == "wedge" || now.Operation == "arch" && panel.AimsShapes;
            bool takes = (panel.session.Grant.Tabs & ShaperTabs.Brush) != 0; // the middle button's own right
            if (Volatile.Read(ref line) is { } kept && ReferenceEquals(kept.Of, now) && kept.Lift == lift && kept.Copy == copy && ReferenceEquals(kept.Keys, keys) && kept.Language == language && kept.Turns == turns && kept.Takes == takes)
                return kept.Is;
            var made = Describe(now) with { Click = ClickHint, Lift = lift, Extent = copy };
            if (turns) made = made with { Keys = made.Keys | HandKeys.Turn };
            if (takes && made.Material.Kind != HandMaterialKind.None) made = made with { Keys = made.Keys | HandKeys.TakeMaterial };
            Volatile.Write(ref line, new(now, lift, copy, keys, language, turns, takes, made));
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
            if (shown.Operation == "line")
                return new(HandKind.Shape, "line", name)
                {
                    Summary = ShaperLocale.Get("panel.strip.thick", name, Thickness(p)), Size = Thickness(p), Material = HandMaterial.Of(p),
                    Keys = HandKeys.Size | HandKeys.Lift,
                };
            bool wedge = shown.Operation == "wedge", high = ShapeChoices.HasHeight(shown.Operation, p?.GetValueOrDefault(ShaperToolIds.Kind));
            return new(HandKind.Shape, shown.Operation, name)
            {
                Summary = wedge ? WedgeSummary(shown) : ShaperLocale.Get("panel.strip.size", name, p?.GetValueOrDefault("radius") ?? "4") +
                    (high ? ShaperLocale.Get("panel.strip.height", p?.GetValueOrDefault("height") ?? "8") : ""),
                Size = p is null ? 4 : ShaperToolText.Number(p, "radius", 4),
                Height = high ? p is null ? 8 : (int)ShaperToolText.Number(p, "height", 8) : null,
                Material = HandMaterial.Of(p),
                Keys = HandKeys.Size | HandKeys.Lift,
            };
        }
        // The side the last staged preview of a Wedge or an Arch faces (Face me resolved at its click).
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
        /// <summary>R: the Wedge's low side or the Arch's front a quarter turn on (from the camera's side for Face me). A preview on
        /// screen is built again at the same spot; false for every other tool.</summary>
        public bool Turn(int quarters)
        {
            lock (panel.gate)
            {
                if (panel.disposed || (Said().Keys & HandKeys.Turn) == 0 || draft.Operation == "paste" || quarters % 4 == 0) return false;
                var parameters = draft.Parameters is null ? new Dictionary<string, string>() : new(draft.Parameters);
                // Face me turns from the side the preview on screen shows (resolved at its click), else from the camera's now.
                string? word = parameters.GetValueOrDefault(ShaperToolIds.Facing);
                if (WedgeOptions.TryFacing(word, out var fixedSide) && fixedSide is null && OwnPreviewShown) word = shownFacing;
                var from = panel.WedgeFacingNow(word) ?? WedgeOperation.FallbackFacing;
                string side = KilnShaper.Operations.ShaperText.Face(WedgeOptions.Turn(from, quarters));
                parameters[ShaperToolIds.Facing] = side;
                draft = draft with { Parameters = parameters };
                if (draft.Operation == "wedge")
                {
                    if (panel.ArmedIsCards) panel.wedgeFacing = side;
                    panel.EscapeToast(ShaperLocale.Get("panel.shapes.wedge_turned", WedgeFacingLabel(side)));
                }
                Changed();
                return true;
            }
        }
        /// <inheritdoc/>
        public string? WhyNot => draft.Operation == "arch" && !panel.AimsShapes ? ShaperLocale.Get("toasts.cant_turn_old_server", name) : null;
        /// <summary>It is made of something the player picks; a copy and Clear cube aren't.</summary>
        internal bool HasMaterial => Said().Material.Kind != HandMaterialKind.None;
        /// <summary>A sample from the world: its material from now on, and its preview's. Panel lock held.</summary>
        internal void TakeMaterial(string material)
        {
            var parameters = draft.Parameters is null ? new Dictionary<string, string>() : new(draft.Parameters);
            parameters[ShaperToolIds.Material] = material;
            parameters.Remove(ShaperToolIds.Pattern);
            draft = draft with { Parameters = parameters };
            Changed();
        }
        /// <summary>The change was sent: what the card switched on for it alone (protected objects, a temporary change) goes with no other.
        /// Panel lock held.</summary>
        internal void EndOneTime(bool temporary) => draft = draft with { IncludeProtected = false, Temporary = temporary };
        /// <summary>The player is no admin any more. Panel lock held.</summary>
        internal void NotProtected() => draft = draft with { IncludeProtected = false };
        /// <summary>A saved build, placed from the Blueprints card or the side panel.</summary>
        internal bool IsBlueprint => blueprint;
        /// <summary>The Blueprints card's "Include protected objects and zones" for what is in the hand. Where it is set down, or was turned
        /// down, it is asked for once more; the preview on screen goes at once, so that Enter never makes the other one of the two.
        /// Panel lock held.</summary>
        internal void IncludeProtected(bool on)
        {
            draft = draft with { IncludeProtected = on };
            if (panel.Job.Active || spot is null || !OwnPreviewShown && (previewId == 0 || previewId != panel.turnedDown)) return;
            uint was = previewId;
            panel.Drop();
            panel.incoming.Enqueue(() =>
            {
                if (ReferenceEquals(panel.armedTool, this) && spot is { } at && previewId == was && panel.State.Phase == PreviewPhase.Empty) Stage(at, aimed, stays: true);
            });
        }
        /// <summary>That preview was this tool's, and it still stands where it was set down.</summary>
        internal bool Asked(uint preview) => spot is not null && previewId == preview;
        /// <summary>The same change in the same place again, with its chests or without them. The tool in hand keeps neither: where it is set
        /// down next, they stay.</summary>
        internal bool AskAgain(bool chests) => Stage(spot!.Value, aimed, chests);
        public double RepeatPerSecond => Math.Clamp(repeats, 0, 60);
        /// <summary>Left click: on its preview it makes it (once the player had time to see it: a double click never makes anything),
        /// anywhere else it sets it down there.</summary>
        public void Primary(ShaperToolClick click)
        {
            lock (panel.gate)
            {
                if (panel.disposed) return;
                if (panel.Job.Active) { panel.SayStillMaking(); return; }
                if (panel.PreviewInHand is { OfHand: true } preview && preview.IsAimedAt(click.Cell, click.Ray, panel.session.Grid, click.InAir))
                {
                    if (panel.State.Phase == PreviewPhase.Ready && !panel.PreviewSeen(click)) return;
                    if (panel.Apply()) start = null; // the next line starts anew
                    return;
                }
                var at = Rule(draft.Parameters, offsetY, front, null).Anchor(click.Cell, click.Ray);
                pinned = null; // set down by a click from here on
                if (IsLine && start is null) start = Lifted(at);
                else if (!IsLine || start != Lifted(at)) Stage(at, click.Cell); // the second half of a double click ends no line
            }
        }
        /// <summary>Right click: picks it up again, so it follows the crosshair. With nothing set down it does nothing, but a line
        /// takes its start back.</summary>
        public bool Secondary(ShaperToolClick click)
        {
            lock (panel.gate)
            {
                if (OwnPreviewShown) PickUp();
                else { start = null; spot = null; pinned = null; }
            }
            return true;
        }
        private CellPos? Lifted(CellPos at)
        {
            try { return new(at.X, checked(at.Y + offsetY), at.Z); }
            catch (OverflowException) { return null; }
        }
        // The Thick line's clicks have words of their own until its preview is there. Made once a language.
        private (string Language, IReadOnlyList<ShaperHint> First, IReadOnlyList<ShaperHint> Second)? lineHints;
        public IReadOnlyList<ShaperHint>? Hints
        {
            get
            {
                if (!IsLine || OwnPreviewShown) return null;
                string language = HandWords.Language;
                if (lineHints is not { } kept || kept.Language != language)
                {
                    var thickness = ShaperHint.Wheel(ShaperLocale.Get("hints.line.thickness"), "Shift") with { Spare = ShaperHud.SpareSize };
                    lineHints = kept = (language, [ShaperHint.Left(ShaperLocale.Get("hints.line.start")), thickness],
                        [ShaperHint.Left(ShaperLocale.Get("hints.line.end")), ShaperHint.Right(ShaperLocale.Get("hints.line.start_again")), thickness]);
                }
                return start is null ? kept.First : kept.Second;
            }
        }
        private void PickUp() { panel.Drop(); panel.ForgetChests(); spot = null; pinned = null; rebuildPending = false; }
        /// <summary>This tool's own preview is on screen (waiting or ready), at <see cref="SetDownAt"/>.</summary>
        internal bool OwnPreviewShown => spot is not null && previewId != 0 && panel.State.PreviewId == previewId &&
            panel.State.Phase is PreviewPhase.Loading or PreviewPhase.Ready;
        /// <summary>The cell the crosshair was on when the player set it down.</summary>
        internal CellPos? SetDownAt => spot is null ? null : aimed;
        /// <summary>The cells its preview covers.</summary>
        internal CellBox? Box => spot is null ? null : shown.Box;
        /// <summary>The copy or blueprint it set down, while its preview is on screen or is being placed; null for another tool, and for a
        /// copy whose size the server never said.</summary>
        internal PlacedPiece? SetDownPiece => shown is { OfCopy: true, Box: { } box } && (OwnPreviewShown || Placing) ? new(box, this, shown.Lift) : null;
        /// <summary>Where that one stands, the wheel's and R's last steps in it, though their preview is still on its way.</summary>
        internal CellBox? SetDownBox => SetDownPiece is not { } piece ? null
            : Placing ? piece.Box : Rule(draft.Parameters, offsetY, front, beside).Box(spot!.Value);
        private bool Placing => previewId != 0 && panel.State.PreviewId == previewId && panel.State.Phase == PreviewPhase.Applying;
        /// <summary>What a click sets down now, for a copy that lines up with the last piece.</summary>
        internal KilnShaper.Preview.AimShape? LinesUp => draft.Operation == "paste" && panel.LinesUpWith is { } last ? Rule(null, offsetY, null, last) : null;
        /// <summary>The preview on screen is out of date and its rebuild has not been asked for yet.</summary>
        internal bool RebuildPending => rebuildPending && OwnPreviewShown;
        /// <summary>The clipboard was turned or mirrored: this tool's paste preview is built again at the same spot, and stays this
        /// tool's (a click on it still makes it). False when it has no paste preview showing.</summary>
        internal bool Restage()
        {
            lock (panel.gate)
            {
                if (panel.disposed || panel.Job.Active || draft.Operation != "paste" || !OwnPreviewShown) return false;
                return Stage(spot!.Value, aimed);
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
                spot = Along(at); aimed = Along(aimed); pinned = null;
                Changed();
            }
            CellPos Along(CellPos p) => new(p.X + to.X - from.X, p.Y + to.Y - from.Y, p.Z + to.Z - from.Z);
        }
        /// <summary>The panel's tick: a rebuild that had to wait is asked for now. Panel lock held.</summary>
        internal void Tick()
        {
            if (start is not null && Placing) start = null; // Enter made it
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
            if (!Stage(spot!.Value, aimed)) PickUp();
        }
        /// <summary>Sets it down at <paramref name="at"/>, for a click at <paramref name="click"/>: asks for its preview there, the lift
        /// added. <paramref name="stays"/>: it stood there already, though its preview is gone. Panel lock held.</summary>
        private bool Stage(CellPos at, CellPos click, bool chests = false, bool stays = false)
        {
            var parameters = draft.Parameters is null ? new Dictionary<string, string>() : new(draft.Parameters);
            // Built again where it stands (a new size, a lift, a turn) it keeps the side it had toward the player, wherever they look
            // from by now.
            bool again = at == spot && (OwnPreviewShown || panel.askingChests || stays);
            var side = again ? front : Looks ? panel.SafeWedgeLook() : null;
            var last = pinned is not null ? null : again ? beside : panel.LinesUpWith; // the mark wins over lining up
            // On the marked corner it stands there whatever its size is now.
            if (pinned is { } mark) at = AnchorOn(mark, side);
            if (Lifted(at) is not { } cell) return false;
            if (draft.Operation is "wedge" or "arch")
            {
                // Face me is the side at the click.
                if (again && shownFacing is not null && WedgeOptions.TryFacing(parameters.GetValueOrDefault(ShaperToolIds.Facing), out var fixedSide) && fixedSide is null)
                    parameters[ShaperToolIds.Facing] = shownFacing;
                else panel.ResolveWedgeAtClick(parameters);
            }
            SelectionWire? footprint = null;
            // The ghost's own rule, so what is sent is what the player saw.
            var rule = Rule(parameters, offsetY, side, last);
            // An arch's box and its front go together, also where the camera isn't known.
            if (draft.Operation == "arch") parameters[ShaperToolIds.Facing] = KilnShaper.Operations.ShaperText.Face(rule.Front);
            var corner = cell;
            if (rule.Kind != KilnShaper.Preview.AimShapeKind.Point)
            {
                if (rule.Box(at) is not { } box) return false;
                // The server puts the copy's low corner at the cell it gets.
                if (draft.Operation == "paste") corner = box.Min;
                else footprint = new(SelectionShape.Cuboid, box, 1, []);
            }
            parameters["center"] = parameters["at"] = ShaperArgs.FormatCell(corner);
            if (IsLine && start is { } first)
            {
                parameters[ShaperToolIds.Start] = ShaperArgs.FormatCell(first);
                parameters[ShaperToolIds.End] = ShaperArgs.FormatCell(cell);
            }
            var asked = draft with { Parameters = parameters };
            if (!panel.StageAt(chests ? WithChests(asked) : asked, footprint)) return false;
            spot = at; aimed = click; front = side; beside = last; previewId = panel.State.PreviewId;
            if (blueprint) panel.blueprintPreview = previewId;
            shownFacing = parameters.GetValueOrDefault(ShaperToolIds.Facing);
            shown = (at, draft, offsetY, rule.Shown(at) ?? new CellBox(cell.X, cell.Y, cell.Z, 1, 1, 1), rule.Copy is not null); rebuildPending = false;
            return true;
        }
        /// <summary>Sets it down with its lowest corner on <paramref name="mark"/> (Q + wheel lifts it from there) and says
        /// <paramref name="said"/>. Panel lock held.</summary>
        internal void PutOnCorner(CellPos mark, string said)
        {
            if (panel.started && Environment.CurrentManagedThreadId != panel.clientThread)
            {
                // a card's click comes on the drawing thread: the preview is asked for on the client thread, as every other one
                panel.incoming.Enqueue(() => { if (ReferenceEquals(panel.armedTool, this)) PutOnCorner(mark, said); });
                return;
            }
            pinned = mark;
            if (!Stage(mark, mark)) { pinned = null; return; }
            panel.Message = said;
            panel.EscapeToast(said); // good news: Say is the refusals' toast
        }
        /// <summary>The cell to set it down at (the lift not in it) for its lowest corner to be on the mark; the mark itself for a copy
        /// whose size the server never said, whose low corner the server puts there.</summary>
        private CellPos AnchorOn(CellPos mark, ShaperFace? side) =>
            Rule(null, 0, side, null).Box(new(0, 0, 0)) is { } held ? new(mark.X - held.X, mark.Y, mark.Z - held.Z) : mark;
        private static int Thickness(IReadOnlyDictionary<string, string>? parameters) =>
            int.TryParse(parameters?.GetValueOrDefault(ShaperToolIds.Thickness), NumberStyles.Integer, CultureInfo.InvariantCulture, out int t) ? Math.Clamp(t, 1, KernelArgs.NoMax) : 1;
        private static int ClearSize(IReadOnlyDictionary<string, string>? parameters) =>
            int.TryParse(parameters?.GetValueOrDefault(ShaperToolIds.Size), NumberStyles.Integer, CultureInfo.InvariantCulture, out int s)
                ? Math.Clamp(s, Ops.ClearCubeOperation.MinSize, Ops.ClearCubeOperation.MaxSize)
                : Ops.ClearCubeOperation.DefaultSize;

        // A typed brush size may be fractional (2.5); the server reaches ceil(radius) cells, so the marker and wheel do too.
        private static int Radius(IReadOnlyDictionary<string, string> parameters) =>
            double.TryParse(parameters.GetValueOrDefault("radius", "4"), NumberStyles.Float, CultureInfo.InvariantCulture, out double r) &&
            double.IsFinite(r) ? (int)Math.Clamp(Math.Ceiling(r), 0, BrushPreset.MaxSize) : 4;
        /// <summary>Q + wheel: up and down, at most 256 cells either way. Shift + wheel: its size; a copy has none to change. With
        /// Alt it is not the size: Alt + Shift is a prop's finest turn.</summary>
        public bool TryWheel(int steps, KeyMods mods, bool vertical)
        {
            lock (panel.gate)
            {
                if (vertical) { offsetY = PanelNumbers.Step(offsetY, steps, -256, 256); Changed(); return true; }
                if ((mods & (KeyMods.Shift | KeyMods.Alt)) != KeyMods.Shift) return false;
                if (draft.Operation == "paste") return true;
                var parameters = draft.Parameters is null ? new Dictionary<string, string>() : new(draft.Parameters);
                if (draft.Operation == "clearcube")
                {
                    int size = PanelNumbers.Step(ClearSize(parameters), steps * 2, Ops.ClearCubeOperation.MinSize, Ops.ClearCubeOperation.MaxSize);
                    if (panel.ArmedIsCards) panel.clearSize = size;
                    parameters[ShaperToolIds.Size] = size.ToString(CultureInfo.InvariantCulture);
                }
                else if (IsLine)
                {
                    int thick = PanelNumbers.Step(Thickness(parameters), steps, 1, 32); // as far as its slider goes
                    if (panel.ArmedIsCards) panel.thickness = thick;
                    parameters[ShaperToolIds.Thickness] = thick.ToString(CultureInfo.InvariantCulture);
                }
                else
                {
                    int radius = PanelNumbers.Step(Radius(parameters), steps, 1, 128);
                    if (panel.ArmedIsCards) panel.radius = radius;
                    parameters["radius"] = parameters["size"] = radius.ToString(CultureInfo.InvariantCulture);
                }
                draft = draft with { Parameters = parameters };
                Changed();
                return true;
            }
        }
    }
}
