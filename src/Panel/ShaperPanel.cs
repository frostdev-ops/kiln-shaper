using System.Collections.Concurrent;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Preview;
using KilnShaper.Protocol;

namespace KilnShaper.Panel;

/// <summary>The panel's client controller. All world changes are IShaperSession requests, never client Build calls.
/// Start attaches drawing; M1 drives ticks; a host test can drive Tick without opening Kiln's overlay.</summary>
public sealed partial class ShaperPanel : IShaperPanel
{
    private readonly object gate = new();
    private readonly IShaperSession session;
    private ShaperGrant lastGrant;
    private readonly ConcurrentQueue<Action> incoming = new();
    private readonly PreviewRenderer renderer;
    private readonly Props.PropPreviewLookup propBounds = new();
    private readonly IDisposable stagingLease;
    private int clientThread = Environment.CurrentManagedThreadId;
    private int stageEpoch;
    private IDisposable? renderSubscription;
    private bool started, disposed, previewSucceeded, previewInParts, surfaceReceived, historyPreview, screenWasOpen;
    private uint applyId, catalogId, worldSession;
    private uint answered; // the last preview the server has answered, though its picture may still be on its way
    private uint? uncounted; // the area (its revision) that came without its number of cells
    private readonly Dictionary<string, string> previewBindings = [];
    public PreviewMarker? Marker { get; private set; }
    private SelectionWire? frozenSelection;
    private CellBox? previewBox;
    private readonly PlacedPieces placedPieces = new();
    private (uint ApplyId, PlacedPiece Piece)? pendingPlaced;
    private int nextToolId;
    /// <summary>The preview renderer (tests).</summary>
    internal PreviewRenderer TestRenderer => renderer;
    /// <summary>The newest copy or blueprint placed with the tool in hand that is still standing, or null (tests).</summary>
    internal CellBox? LastPlacedPiece { get { lock (gate) return placedPieces.Current(History.Entries)?.Box; } }
    private PlacedPiece? ActiveLastPiece() => session.LineUpPieces ? placedPieces.Current(History.Entries) : null;
    private double cellSize;
    private WorldPosition origin;
    private int catalogOffset;
    private readonly List<MaterialChoice> catalog = [];
    private long stagedAt, stagedPatience;
    private UiWindow? card, flyout, paletteWindow;
    private KeyListener? keys;
    /// <summary>The panel's clock in milliseconds (tests drive it).</summary>
    internal Func<long> Clock { get; init; } = () => Environment.TickCount64;
    public bool IsOpen => State.Open;
    void IShaperPanel.Apply() => Apply();
    public PanelState State { get; } = new();
    public JobView Job { get; } = new();
    /// <summary>The moments the card, ring and tool strip animate from (preview ready, applied, refused, tool picked...).</summary>
    internal UiSignals Signals { get; } = new();
    private string message = ShaperLocale.Get("panel.messages.start");
    private JobVariant? messageFor;

    /// <summary>What the footer says: the last result, refusal or state of the tool it was said for
    /// (<see cref="ForgetOtherToolsMessage"/>).</summary>
    public string Message
    {
        get => message;
        private set { message = value; messageFor = VariantOf(job); messagesSaid++; messageAt = Clock(); }
    }

    /// <summary>card-footer (owner 12-21: "Make path would change nothing here" stayed on the Curve card): a card or tool
    /// switch to <paramref name="next"/> clears a message said for another tool, so the footer never talks about a tool the
    /// player isn't using. A running change keeps its words (its result is still to come); nothing but the shown message
    /// changes.</summary>
    private void ForgetOtherToolsMessage(JobVariant? next)
    {
        if (Job.Active || applyId != 0 || ReferenceEquals(messageFor, next) || message.Length == 0) return;
        message = "";
        messageFor = next;
    }
    public MaterialPicker Materials { get; private set; } = new([]);
    public PanelHistory History { get; } = new();
    public Color PatternColour { get; set; } = new(130, 200, 140, 180);
    public int KeptAreas { get; private set; }
    public ShaperPanel(IShaperSession session) : this(session, new KilnFaceBackend()) { }
    public ShaperPanel(IShaperSession session, IPreviewFaceBackend backend)
    {
        this.session = session;
        lastGrant = session.Grant;
        renderer = new(backend);
        replaceDrawn = new(() => Clock(), CardSays);
        stagingLease = ShaperPanelStaging.Attach(Stage, ArmTool, this);
        session.Preview += ReceivePreview; session.Result += ReceiveResult; session.Progress += ReceiveProgress;
        session.Refusal += ReceiveRefusal; session.SelectionChanged += ReceiveSelection; session.GrantChanged += ReceiveGrant;
    }
    public void Start()
    {
        lock (gate)
        {
            if (started || disposed) return;
            started = true;
            ShaperPanelTabs.Discover();
            temporary = session.Temporary;
            if (Config.Find("kiln-shaper-client") is ModConfig<ShaperClientSettings> config)
                renderer.FallbackBudget = Math.Clamp(config.Value.FallbackFaceBudget, 100, 10000);
            renderSubscription = Events.On<RenderFrameEvent>(Frame);
            ListenForKeys();
            if (session.Connected) { RequestCatalog(); AskWaterStatus(); }
        }
    }
    public void Tick()
    {
        lock (gate)
        {
            if (disposed) return;
            clientThread = Environment.CurrentManagedThreadId;
            TickCurve();
            while (incoming.TryDequeue(out var action)) action();
            foreach (var dabs in pendingBrushDabs.ToArray())
            {
                dabs.Tick();
                if (!dabs.Pending) pendingBrushDabs.Remove(dabs);
            }
            if (State.Phase == PreviewPhase.Loading && Environment.TickCount64 - stagedAt > stagedPatience)
            { Drop(); TurnedDown(ShaperLocale.Get("panel.messages.preview_timeout")); }
            TickBrushSettings();
            if (debounce.Due(Clock())) AutoPreview();
            NameMaterials(Clock());
            if (armedTool is PanelTool lifting) lifting.Tick();
            TickRenewal();
            TickSideArrow();
            TickBlueprints();
            if (!started) return;
            if (!Kiln.Client.InGame || !session.Connected)
            { ResetWorld(); return; }
            uint currentWorld = Kiln.Client.ClientWorldSession;
            if (currentWorld != worldSession)
            {
                if (worldSession != 0) { placedPieces.Clear(); pendingPlaced = null; }
                worldSession = currentWorld;
                propBounds.Clear();
            }
            propBounds.Update(session, Marker?.Template, Environment.TickCount64);
            TickChrome();
            if (State.Open && !Palette.Open && screenWasOpen && card is { Open: false }) Close();
            if (State.Open && card is null && Ui.Available)
            {
                // A window, not a full screen: the world stays sharp and visible around the card (no backdrop), and the ring
                // is drawn under it on the render frame. Shaper handles Esc, Tab and Enter itself (DrawCard).
                // Kiln remembers both where the player leaves them (Nexus 484); the options are only their first place.
                var (cardSpot, flyoutSpot) = FirstSpots();
                placedText ??= ReadPlaced();
                cardPlace ??= PanelPlacement.ForCard(cardSpot, placedText);
                flyoutPlace ??= new(flyoutSpot, PanelPlacedFile.Has(placedText, PanelPlacedFile.Materials));
                card = Ui.Window("Kiln Shaper", DrawCard, PanelChrome.Window(cardSpot, "kiln-shaper.card", Ui.Themes.Player));
                flyout = Ui.Window("Choose a material", DrawFlyout, PanelChrome.Window(flyoutSpot, "kiln-shaper.materials", Ui.Themes.Player));
                // Only an input surface. Ring art is drawn on the render layer; no welcome card covers game banners.
                paletteWindow = Ui.Window("Shaper tools", DrawPaletteInput, new UiWindowOptions { Interactive = true, Backdrop = false,
                    TitleBar = false, ClassicLook = true, BackgroundAlpha = 0, StartOpen = false, Width = 1920, Height = 1080 });
            }
            bool cardOpen = State.Open && !Palette.Open;
            if (card is not null && card.Open != cardOpen) card.Open = cardOpen;
            if (paletteWindow is not null) paletteWindow.Open = State.Open && Palette.Open;
            if (flyout is not null && flyout.Open != (State.Open && flyoutOpen)) flyout.Open = State.Open && flyoutOpen;
            screenWasOpen = card?.Open == true;
            SavePlaced();
            TickSidePanel(); // side-panel
        }
    }
    private void Frame(RenderFrameEvent frame)
    {
        renderer.Frame(frame); // not under the gate: the tick may be building a big preview there
        lock (gate)
        {
            if (disposed) return;
            if (frame.PlayHudShown && Marker is { } marker && !(renderer.HasCorners && marker.Kind == PreviewMarkerKind.Box))
                marker.Draw(KilnShaper.Preview.WorldCanvas.Of(frame), propBounds.Read(marker.Template));
            DrawSiteOverlay(frame);
            DrawSideArrow(frame);
            long now = Clock();
            bool ring = State.Open && Palette.Open;
            motion.Update(now, ring, Palette.Hover, modeOn && (!State.Open || Palette.Open), Palette.BandGroup(Palette.Hover.Sector));
            if (ring || motion.Visible(now)) DrawRing(frame.Draw, frame.Width, frame.Height);
            if (frame.PlayHudShown && motion.Strip.At(now) > .001f)
                DrawToolStrip(ring ? frame.Draw : frame.PlayHud, frame.Width, frame.Height);
            if (frame.PlayHudShown) Client.ShaperModeHud.DrawLeaving(frame.PlayHud, modeOn);
        }
    }
    public void Toggle() { lock (gate) { if (disposed) return; if (State.Open) Close(); else OpenPanel(); } }
    private void OpenPanel() { if (!State.Open) { State.Toggle(); screenWasOpen = false; } }
    public void Close()
    {
        lock (gate)
        {
            State.Close(); Palette.Escape(); flyoutOpen = false; siteSupportSlot = false; blueprintConfirm = null;
            if (card is { Open: true }) card.Open = false;
            if (flyout is { Open: true }) flyout.Open = false;
            if (paletteWindow is { Open: true }) paletteWindow.Open = false;
        }
    }
    public void SetGrid(double size, WorldPosition gridOrigin)
    {
        if (!double.IsFinite(size) || size <= 0 || !double.IsFinite(gridOrigin.X) || !double.IsFinite(gridOrigin.Y) || !double.IsFinite(gridOrigin.Z)) return;
        lock (gate)
        {
            cellSize = size; origin = gridOrigin;
            RefreshSitePreviewGrid();
            if (previewBox is { } b) ShowPreviewBox(b);
        }
    }
    private void ShowPreviewBox(CellBox box)
    {
        previewBox = box;
        var g = cellSize > 0 ? new ShaperGrid(cellSize, origin) : session.Grid;
        if (!double.IsFinite(g.CellSize) || g.CellSize <= 0) return;
        var (min, max) = g.Corners(box);
        renderer.ShowBox(min, max, TargetLook.Fade(TargetLook.PreviewBox, TargetLook.PreviewBoxEdgeShare), TargetLook.PreviewBox);
    }
    /// <summary>Turns "Line up with the last piece" on or off, and saves it. A preview already set down keeps its place.</summary>
    internal void SetLineUpPieces(bool on)
    {
        lock (gate)
        {
            if (session.LineUpPieces == on) return;
            session.LineUpPieces = on;
        }
        SaveOnTick((out string error) => SaveLineUpPieces(Config.Find("kiln-shaper-client"), on, out error), ShaperLocale.Get("panel.settings.not_saved"));
    }
    /// <summary>The setting's key in <c>kiln-shaper-client.json</c>.</summary>
    internal const string LineUpSettingKey = "lineUpPieces";
    internal static bool SaveLineUpPieces(ConfigFile? config, bool on, out string error)
    {
        if (config is null) { error = ShaperLocale.Get("panel.settings.file_not_loaded"); return false; }
        return config.TrySet(LineUpSettingKey, on, out error);
    }
    public bool Stage(PanelDraft draft) => StageAt(draft, null);
    private bool StageAt(PanelDraft draft, SelectionWire? selectionOverride, bool auto = false, CellBox? box = null)
    {
        lock (gate)
        {
            if (disposed || !session.Connected || !session.Grant.CanUse) return false;
            if (Job.Active || State.Phase == PreviewPhase.Applying) { if (!auto) incoming.Enqueue(() => { if (Job.Active) SayStillMaking(); }); return false; }
            if (started && Environment.CurrentManagedThreadId != clientThread)
            {
                var snapshot = Snapshot(draft);
                var selection = selectionOverride ?? session.Selection.Selection;
                selection = selection is null ? null : selection with { Polygon = selection.Polygon.ToArray() };
                int epoch = stageEpoch;
                incoming.Enqueue(() => { if (epoch == stageEpoch) StageAt(snapshot, selection, auto, box); });
                return true;
            }
            Drop();
            if (!askingChests) chestsOf = null;
            if (askingAnyway) draft = draft with { IncludeProtected = true };
            frozenSelection = (selectionOverride ?? session.Selection.Selection) is { } s ? s with { Polygon = s.Polygon.ToArray() } : null;
            uint id = SendDraft(draft, RequestFlags.Preview, auto);
            if (id == 0) { TurnedDown(ShaperLocale.Get("panel.messages.no_server")); return false; }
            if (auto) { if (autoPreviews.Count >= 64) autoPreviews.Clear(); autoPreviews.Add(id); }
            State.Stage(id, draft); renderer.Begin(id);
            if (box is { } preview) ShowPreviewBox(preview);
            stagedAt = Environment.TickCount64;
            stagedPatience = PreviewPatienceMs(frozenSelection is not { } sent ? 0 : selectionOverride is null && session.Selection.Cells is > 0 and var counted ? counted : sent.Bounds.Count);
            Signals.Raise(UiSignal.PreviewBuilding, Clock());
            previewSucceeded = surfaceReceived = historyPreview = false;
            Message = ShaperLocale.Get("panel.messages.preparing");
            return true;
        }
    }
    /// <summary>How long a preview may take before it counts as lost: longer for a big area, whose cells the server reads one by
    /// one without a word in between (at least about 5 million a second), so an area that only needs time isn't given up on.</summary>
    internal static long PreviewPatienceMs(long cells) => 25_000 + Math.Clamp(cells, 0, 5_000_000_000) / 5_000;
    /// <summary>The server key that marks an automatic preview refresh (s2-picks): it coalesces them per player and strips
    /// the key before matching the apply's token, so applies and manual previews never carry it.</summary>
    public const string AutoPreviewKey = "preview.auto";
    private readonly HashSet<uint> autoPreviews = [];
    private bool autoRetried;
    private uint SendDraft(PanelDraft draft, RequestFlags flags, bool auto = false)
    {
        var args = new ShaperArgs();
        if (draft.Parameters is not null) foreach (var (key, value) in draft.Parameters) args.Set(key, value);
        if (auto && (flags & RequestFlags.Preview) != 0) args.Set(AutoPreviewKey, "1");
        if (draft.Temporary) flags |= RequestFlags.Temporary;
        if (draft.IncludeProtected) flags |= RequestFlags.IncludeProtected;
        if (draft.Refund) flags |= RequestFlags.Refund;
        if ((flags & RequestFlags.Preview) == 0) foreach (var (key, value) in previewBindings) args.Set(key, value);
        // Send adds the session switch; freeze the per-edit choice even if the player changed it since preview.
        bool was = session.Temporary;
        try { session.Temporary = draft.Temporary; return session.Send(draft.Operation, args, flags, frozenSelection, unchecked((long)draft.Seed)); }
        finally { session.Temporary = was; }
    }
    public bool Apply()
    {
        lock (gate)
        {
            if (disposed || !session.Connected || !session.Grant.CanUse) return false;
            if (started && Environment.CurrentManagedThreadId != clientThread)
            {
                // too early or blocked: the tick says why (never placed later, when the player no longer expects it)
                if (State.Phase != PreviewPhase.Ready || SiteApplyBlocked) { incoming.Enqueue(() => EnterWaits()); return false; }
                uint id = State.PreviewId;
                incoming.Enqueue(() => { if (id == State.PreviewId) Apply(); });
                return true;
            }
            if (Job.Active) { SayStillMaking(); return false; }
            if (EnterWaits() || ChangedUnseen() || EnterAfterRenewal()) return false;
            PlacedPiece? applyingPiece = State.Draft?.Operation == "paste" && armedTool is PanelTool { OwnPreviewShown: true, PasteBox: { } box } tool
                ? new PlacedPiece(box, 0, tool.ToolId, tool.Lift) : null;
            if (State.Apply() is not { } draft) return false;
            applyId = SendDraft(draft, RequestFlags.None);
            if (applyId == 0) { State.Finish(State.PreviewId); renderer.Clear(); previewBox = null; pendingPlaced = null; TurnedDown(ShaperLocale.Get("panel.messages.no_server")); return false; }
            pendingPlaced = applyingPiece is { } piece ? (applyId, piece) : null;
            Job.Start(applyId); madeAt = Clock(); EndOneTime(); Message = ShaperLocale.Get("panel.messages.waiting");
            return true;
        }
    }
    /// <summary>Whether Enter can't make the previewed change, and says why: in the footer, or as a toast when the footer isn't
    /// on screen. The server hasn't answered the preview yet; R, M or Q+wheel changed what it should show (Enter waits for the
    /// new one, never places the old); or the building site is blocked.</summary>
    private bool EnterWaits()
    {
        string why;
        if (State.Phase == PreviewPhase.Loading || State.Phase == PreviewPhase.Ready && PreviewStale()) why = ShaperLocale.Get("toasts.preview_not_ready");
        else if (SiteApplyBlocked) why = SitePreview?.Refusal is { Length: > 0 } refusal ? refusal : ShaperLocale.Get("site.panel.confirm_blocked");
        else return false;
        Message = why;
        SayUnseen(why);
        if (WaitsForGround && renewal is null && State.Phase == PreviewPhase.Ready && !PreviewStale()) { renewed = 0; Renew(Clock()); }
        return true;
    }
    public void Drop()
    {
        lock (gate)
        {
            if (State.Phase == PreviewPhase.Applying) return;
            if (!askingChests) alsoChests = false; // it was for the preview that goes
            if (!askingAnyway && !askingChests) ForgetAnyway(); // so was this one
            stageEpoch++;
            // The server needn't finish what nobody waits for any more.
            if (State.Phase == PreviewPhase.Loading && answered != State.PreviewId && session.Connected) CancelOnServer(State.PreviewId);
            State.Drop(); renderer.Clear(); previewBox = null; frozenSelection = null; Marker = null; ClearSitePreview(); propBounds.Clear(); previewBindings.Clear();
            previewSucceeded = surfaceReceived = historyPreview = false;
        }
    }
    public bool CancelJob()
    {
        lock (gate)
        {
            if (!Job.Cancel()) return false;
            CancelOnServer(Job.Id);
            return true;
        }
    }
    private void CancelOnServer(uint id)
    {
        if (started && Environment.CurrentManagedThreadId != clientThread) incoming.Enqueue(() => session.Cancel(id));
        else session.Cancel(id);
    }
    private static bool Simple(PanelDraft draft) => draft.Operation is "set" or "walls" or "outline" or "floor" or "ceiling" &&
        (draft.Parameters is null || !draft.Parameters.ContainsKey("mask"));
    private void TryReady()
    {
        if (!previewSucceeded || State.Draft is not { } draft) return;
        if (Simple(draft) || previewInParts && !renderer.HasCorners)
        {
            if (cellSize <= 0 || frozenSelection is not { } s) return;
            var b = s.Bounds;
            renderer.ShowBox(new(origin.X + b.X * cellSize, origin.Y + b.Y * cellSize, origin.Z + b.Z * cellSize),
                new(origin.X + ((long)b.X + b.SizeX) * cellSize, origin.Y + ((long)b.Y + b.SizeY) * cellSize, origin.Z + ((long)b.Z + b.SizeZ) * cellSize), PatternColour);
        }
        else if (!surfaceReceived && Marker is null && !historyPreview && SitePreview is null && !(previewInParts && renderer.HasCorners)) return;
        if (!State.Ready(State.PreviewId)) return;
        pictureAt = Clock();
        Signals.Raise(UiSignal.PreviewReady, Clock());
        if (SitePreview is { Blocked: true, Refusal.Length: > 0 } cannot) SayUnseen(cannot.Refusal);
        Message = SitePreview is { Blocked: true, Refusal.Length: > 0 } blockedSite ? blockedSite.Refusal
                : SitePreview is { Ok: true } ? ShaperLocale.Get("panel.footer.ready", SiteConfirmationLabel())
                : historyPreview ? Message + " " + ShaperLocale.Get("toasts.preview_ready_keys", ShaperLocale.Key("confirm"), ShaperLocale.Key("back"))
                : ReadyLine();
    }
    private void ReceivePreview(ShaperPreview p) => incoming.Enqueue(() =>
    {
        if (ReadRenewed(p) || State.Phase is not (PreviewPhase.Loading or PreviewPhase.Ready) || p.Id != State.PreviewId) return;
        if (renderer.Add(p)) { surfaceReceived = true; pictureAt = Clock(); TryReady(); }
        else { Drop(); TurnedDown(ShaperLocale.Get("panel.messages.preview_too_big")); }
    });
    private void ReceiveResult(ShaperResult r) => incoming.Enqueue(() =>
    {
        if (r.Id == State.PreviewId) answered = r.Id;
        if (ReadRenewed(r)) return;
        NoteCopy(r);
        if (r.Ok) NoteStep(r.Op, r.Data, r.JournalId, null);
        if (ReadList(() => ReadPanelResult(r)) || ReadBlueprintResult(r) || ReadBrushSetUp(r.Id, r.Ok, r.Text) || ReadWaterResult(r) || ReadCardAnswer(r.Id, r.Ok, r.Text)) return;
        if (r.Id == catalogId && catalogId != 0) { CatalogResult(r); return; }
        if (r.Id == State.PreviewId && State.Phase == PreviewPhase.Loading)
        {
            if (!r.Ok) { Drop(); TurnedDown(r.Text); return; }
            historyPreview = State.Draft?.Operation is "undo" or "redo" && r.Data.GetInt("steps") > 0 && r.Data.Has("to");
            if (historyPreview)
            {
                previewBindings["to"] = r.Data.GetString("to");
                previewBindings[Operations.HistoryStepOperation.ShownSteps] = r.Data.GetString(Operations.HistoryStepOperation.ShownSteps);
            }
            Marker = PreviewMarker.Read(r.Data);
            ReceiveSitePreview(r);
            BindPreview(r.Data);
            NoteReady(r);
            previewInParts = r.Data.GetInt("parts") > 0; // no picture comes: it is too big to show cell by cell
            if (historyPreview) Message = r.Text;
            previewSucceeded = true; TryReady(); return;
        }
        if (r.Ok && r.Id != State.PreviewId && r.Op is "undo" or "redo")
        {
            if (r.JournalId != 0 && r.Data.GetInt("steps", 1) == 1) placedPieces.MarkStep(r.JournalId, undone: r.Op == "undo");
            if (r.Id != applyId && placedPieces.Count > 0) RefreshHistoryQuietly();
        }
        if (r.Id != applyId || applyId == 0) return;
        var placed = pendingPlaced;
        pendingPlaced = null;
        Job.Complete(r.Id); State.Finish(State.PreviewId); renderer.Clear(); previewBox = null; Marker = null; ClearSitePreview(); propBounds.Clear(); previewBindings.Clear(); applyId = 0;
        PreviewAfterStep();
        if (!r.Ok) { TurnedDown(r.Text); return; }
        if (placed is { } p && p.ApplyId == r.Id) placedPieces.Record(p.Piece with { JournalId = r.JournalId }, History.Entries);
        Message = r.Text;
        Signals.Raise(UiSignal.Applied, Clock(), r.Text);
        lastMade = r.Op;
        if (!FooterShows) EscapeToast(r.Text);
        // An undo or redo makes no change of its own: it moves one to the other list, so the server's lists are read again.
        bool step = r.Op is "undo" or "redo";
        if (!step && r.JournalId != 0) History.Add(new(r.JournalId, r.Data.Get(Server.HistoryLabels.NameKey) ?? PlainOperation(r.Op), r.CellsChanged, false, UnixNow()));
        // And a new change ends what could be redone: only the server knows what is left of it.
        if (step || r.JournalId != 0 && History.Entries.Any(e => e.Undone)) RefreshHistoryQuietly();
    });
    private void ReceiveProgress(ShaperProgress p) => incoming.Enqueue(() => Job.Update(p.Id, p.Done, p.Total, p.Text, p.State == ShaperJobState.RollingBack));
    private void ReceiveRefusal(ShaperRefusal r) => incoming.Enqueue(() =>
    {
        if (r.Id == State.PreviewId) answered = r.Id;
        NoteStep(r.Op, r.Data, 0, ShaperToasts.Words(r));
        if (ReadRenewed(r) || ReadList(() => ReadPanelRefusal(r)) || ReadBlueprintRefusal(r) || ReadBrushSetUp(r.Id, false, r.Text) || ReadWaterRefusal(r) || ReadCardAnswer(r.Id, false, r.Text)) return;
        if (r.Code == RefusalCode.Busy && autoPreviews.Remove(r.Id))
        {
            // A newer automatic preview replaced this one (s2 review): never news. If it was the one on screen, build it
            // again after the pause, once, so a running change elsewhere can't start a loop.
            if (r.Id == State.PreviewId && State.Phase == PreviewPhase.Loading)
            {
                Drop();
                if (!autoRetried) { autoRetried = true; debounce.Changed(Clock()); }
            }
            return;
        }
        if (r.Id == catalogId) { catalogId = 0; Message = r.Text; return; }
        var (preview, asked, area) = (State.PreviewId, State.Draft, frozenSelection);
        if (preview != 0 && r.Id == preview || applyId != 0 && r.Id == applyId) { r = WithItsPlace(r, asked); turnedDown = preview; }
        if (preview != 0 && r.Id == preview) { string why = ChestWords(ShaperToasts.Words(r), r.Data); Drop(); NoteAnyway(r, preview, asked, area, why); TurnedDown(why); }
        if (r.Id == applyId && applyId != 0) { pendingPlaced = null; Job.Complete(r.Id); State.Finish(State.PreviewId); renderer.Clear(); previewBox = null; Marker = null; ClearSitePreview(); propBounds.Clear(); previewBindings.Clear(); applyId = 0; PreviewAfterStep(); NoteAnyway(r, preview, asked, area, ShaperToasts.Words(r)); TurnedDown(ShaperToasts.Words(r)); }
    });
    private void ReceiveSelection(ShaperSelectionState s) => incoming.Enqueue(() =>
    {
        // The same area once more, now with its number of cells: a preview of it stays.
        bool onlyCounted = s.Cells > 0 && s.Revision == uncounted;
        uncounted = s is { Selection: not null, Cells: 0 } ? s.Revision : null;
        if (onlyCounted) return;
        NoteFirstCorner(); ForgetChests(); Drop(); Changed();
    });
    private void ReceiveGrant(ShaperGrant g) => incoming.Enqueue(() =>
    {
        bool rightsChanged = (lastGrant with { Text = g.Text }) != g;
        lastGrant = g;
        if (!session.Connected) { ResetWorld(); return; }
        // A language-only welcome must not discard the staged edit. Still refresh permission nodes below:
        // water rights can change without changing any field in the grant.
        if (rightsChanged) Drop();
        if (!g.CanUse || armedTab != ShaperTabs.None && (g.Tabs & armedTab) == 0) Disarm();
        if (!g.CanUse) { Close(); return; }
        // Only admins have the switch, and the server turns down every change that carries it from anyone else.
        if (!g.Admin && (includeProtected || alsoChests)) { includeProtected = protectedForBrush = false; ForgetChests(); OptionsChanged(); }
        if (!g.Admin) { blueprintStopped = blueprintProtected = false; BlueprintInHand?.NotProtected(); if (blueprintConfirm?.Action == BlueprintAction.Remove) blueprintConfirm = null; }
        if (started) RequestCatalog();
        if (!g.Admin) ForgetStep();
        // Water rights are permission nodes, not part of the grant: ask again (the server sends a grant on every change).
        RefreshWaterStatus();
    });
    private void ResetWorld()
    {
        tabHeld = false;
        Close(); Disarm();
        if (Job.Active) Job.Complete(Job.Id);
        State.Finish(State.PreviewId); Drop();
        previewBox = null; placedPieces.Clear(); pendingPlaced = null;
        applyId = catalogId = historyId = keptId = worldSession = answered = 0; uncounted = null;
        cardAsks.Clear(); cardRefusal = null; quietHistory = includeProtected = protectedForBrush = blueprintStopped = blueprintProtected = false; turnedDown = blueprintPreview = 0; ForgetChests(); stoppedStep = null; askedByTool = null;
        message = ShaperLocale.Get("panel.messages.start"); messageFor = null; messagesOld = messagesSaid; // nothing this server said is told on the next
        curveSliders.Forget();
        copySize = null; CopiedAt = null; copyUnknown = false; firstCorner = null; cornerArea = null; heightEdit = null; resizedAt = null;
        cellSize = 0; catalog.Clear(); Materials = new([]); keptRows.Clear(); KeptAreas = 0;
        propBounds.Clear();
        History.Replace([]); DisposePictures(); ResetBlueprints(); ForgetWaterStatus();
        HideSide(); // side-panel
    }
    private void RequestCatalog()
    {
        catalog.Clear(); catalogOffset = 0;
        catalogId = session.Send("panel.catalog", new ShaperArgs().Set("offset", 0));
    }
    private void CatalogResult(ShaperResult r)
    {
        catalogId = 0;
        if (!r.Ok) { Message = r.Text; return; }
        SetGrid(r.Data.GetDouble("cellSize"), new(r.Data.GetDouble("originX"), r.Data.GetDouble("originY"), r.Data.GetDouble("originZ")));
        KeptAreas = r.Data.GetInt("kept");
        foreach (var (key, value) in r.Data.Items)
            if (key.StartsWith("m", StringComparison.Ordinal) && MaterialCatalogue.TryDecode(value) is { } choice && catalog.Count < 255) catalog.Add(choice);
        SetMaterials(catalog);
        namesAt = 0; // this client's own names, on this tick
        int next = r.Data.GetInt("next", -1);
        if (next > catalogOffset && next < 256) { catalogOffset = next; catalogId = session.Send("panel.catalog", new ShaperArgs().Set("offset", next)); }
        TryReady();
    }
    public void SetMaterials(IEnumerable<MaterialChoice> choices)
    {
        Materials = new(choices);
        if (material == 0 && Materials.Choices.FirstOrDefault() is { } first)
        {
            material = first.Material; PatternColour = first.Swatch;
            OptionsChanged(); // a tool may have been chosen before the first catalogue reply
        }
    }
    /// <summary>The game's name for an item in this player's language, or null (tests: their own).</summary>
    internal Func<ItemId, string?> ItemName { get; init; } = GameItemName;
    internal static string? GameItemName(ItemId id)
    { try { return Items.DisplayName(id); } catch (Exception e) when (e is not OutOfMemoryException) { return null; } }
    private long namesAt;
    /// <summary>Names the materials in this player's language. The game's texts load in the background and the player can
    /// change the language, so the names are looked at again every few seconds.</summary>
    private void NameMaterials(long now)
    {
        if (now < namesAt || Materials.Choices.Count == 0) return;
        namesAt = now + 3000;
        bool changed = false;
        foreach (var c in Materials.Choices) changed |= !ReferenceEquals(MaterialCatalogue.Named(c, ItemName), c);
        if (changed) Materials = new(Materials.Choices.Select(c => MaterialCatalogue.Named(c, ItemName)));
    }
    // What a card's button asked the server for (copy, turn, a corner, the area), until its answer is here, and the tool it
    // was asked with. Bounded: a lost answer never comes.
    private readonly Dictionary<uint, (string Op, JobVariant? For)> cardAsks = [];
    private string? cardRefusal;
    private void RequestFromUi(string op, ShaperArgs? args = null)
    {
        var asked = VariantOf(job);
        incoming.Enqueue(() =>
        {
            uint id = session.Send(op, args);
            if (id == 0) { TurnedDown(cardRefusal = ShaperLocale.Get("panel.messages.no_server")); return; }
            if (cardAsks.Count >= 64) cardAsks.Clear();
            cardAsks[id] = (op, asked);
        });
    }
    /// <summary>The answer to a card's button. A refusal is always said. Of the answers only the clipboard's are said (nothing
    /// else shows that it was copied or turned; the area's own numbers and steps show the rest), and only while the card still
    /// shows the tool they were asked with and no preview has the footer.</summary>
    private bool ReadCardAnswer(uint id, bool ok, string text)
    {
        if (!cardAsks.Remove(id, out var ask)) return false;
        if (!ok) { TurnedDown(cardRefusal = text); return true; }
        bool free = ReferenceEquals(VariantOf(job), ask.For) && !HasPreview && !Job.Active;
        if (free && ask.Op == "copy") Message = ShaperLocale.Get("panel.copy.done", text, ShaperLocale.Key("paste"));
        else if (free && ask.Op is "rotate" or "flip") Message = text;
        else if (cardRefusal is not null && message == cardRefusal) Message = ""; // the button works now: its old refusal goes
        cardRefusal = null;
        return true;
    }
    private readonly HintOnce closedRefusals = new(quietMs: 1500);
    /// <summary>Something was turned down: the footer says why and the card's chip and the strip flash. With the card closed (or
    /// the ring over it) nobody sees the footer, so a toast says it.</summary>
    private void TurnedDown(string text)
    {
        Message = text;
        Signals.Raise(UiSignal.Refused, Clock(), text);
        SayUnseen(text);
    }
    /// <summary>A toast for words the footer can't show now; the same words again only after a pause (a held brush).
    /// <paramref name="reason"/>: what counts as the same when the words change with every dab ("about 12 m north").</summary>
    private void SayUnseen(string text, string? reason = null)
    {
        if (!FooterShows && closedRefusals.Show(reason ?? text, Clock())) Say?.Invoke(text);
    }
    // The card is open and not under the ring: its footer says what a toast would.
    private bool FooterShows => State.Open && !Palette.Open;
    private bool quietHistory;
    /// <summary>Reads the history again without its summary taking the footer from what was just said there (an undo's own
    /// words).</summary>
    private void RefreshHistoryQuietly() { quietHistory = true; RefreshHistory(); }
    /// <summary>The player asks for the history (its card): why it can't be read goes in the footer, even while a quiet reading is
    /// still on its way.</summary>
    private void AskHistory() { quietHistory = false; RefreshHistory(); }
    /// <summary>An answer to the history or kept areas list (<paramref name="read"/>). Why the history can't be read goes in the
    /// footer only when the player asked for the list and still has its card open. The server sends twelve changes at a time: until the
    /// last of them is here, the old rows fill the list up to its old length, so the card stays where it is scrolled to.</summary>
    private bool ReadList(Func<bool> read)
    {
        bool quiet = historyId != 0 && (quietHistory || job?.Id != "history");
        var (words, said, count, at) = (message, messageFor, messagesSaid, messageAt);
        uint asked = historyId;
        PanelHistoryEntry[] old = asked != 0 ? [.. History.Entries] : [];
        if (!read()) return false;
        if (historyId != 0 && historyId != asked && History.Entries.Count < old.Length)
        {
            PanelHistoryEntry[] fresh = [.. History.Entries];
            var ids = fresh.Select(e => e.Id).ToHashSet();
            History.Replace([.. fresh, .. old.Where(e => !ids.Contains(e.Id)).TakeLast(old.Length - fresh.Length)]);
        }
        if (quiet && historyId != asked) (message, messageFor, messagesSaid, messageAt) = (words, said, count, at);
        if (historyId == 0) quietHistory = false;
        return true;
    }
    private void SavePreviewBudget(int budget)
    {
        int saved = renderer.FallbackBudget = Math.Clamp(budget, 100, 10000);
        // hotfix-101: TrySet is tick-thread only (SaveOnTick).
        SaveOnTick((out string error) =>
        {
            error = "";
            return Config.Find("kiln-shaper-client") is not { } config || config.TrySet("fallbackFaceBudget", saved, out error);
        }, ShaperLocale.Get("panel.settings.preview_not_saved"));
    }
    public static string PlainOperation(string op) => op switch
    {
        "set" => ShaperLocale.Get("tools.fill.variants.set"), "cyl" => ShaperLocale.Get("tools.shapes.variants.cyl"),
        "excavate" => ShaperLocale.Get("tools.fill.variants.excavate"), "tapestry" => ShaperLocale.Get("tools.fill.variants.tapestry"),
        "paste" => ShaperLocale.Get("tools.copy.variants.paste"), "hollow" => ShaperLocale.Get("tools.fill.variants.hollow"),
        "" => ShaperLocale.Get("panel.history.edit"),
        // another operation: its own name; one without a name in the texts: its id, capitalised (the word players type)
        _ => ShaperLocale.Get("ops." + op.Replace('-', '_').Replace('.', '_') + ".name") is { } name && !name.StartsWith("ops.", StringComparison.Ordinal) // text-keys: ops.*.name
            ? name : char.ToUpperInvariant(op[0]) + op[1..],
    };
    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true; propBounds.Clear(); stagingLease.Dispose(); Disarm(); keys?.Dispose(); blueprintLife.Cancel();
            foreach (var dabs in pendingBrushDabs) dabs.Dispose();
            pendingBrushDabs.Clear();
            session.Preview -= ReceivePreview; session.Result -= ReceiveResult; session.Progress -= ReceiveProgress;
            session.Refusal -= ReceiveRefusal; session.SelectionChanged -= ReceiveSelection; session.GrantChanged -= ReceiveGrant;
            DisposeChrome(); DisposeSide(); // side-panel
            renderSubscription?.Dispose(); card?.Dispose(); flyout?.Dispose(); paletteWindow?.Dispose(); renderer.Dispose(); DisposePictures(); DisposeArt();
            while (incoming.TryDequeue(out _)) { }
        }
    }
}

/// <param name="At">When it was made, in Unix seconds; 0 when the server didn't say.</param>
public sealed record PanelHistoryEntry(long Id, string Name, long Cells, bool Undone, long At = 0);
public sealed class PanelHistory
{
    private readonly List<PanelHistoryEntry> entries = [];
    public IReadOnlyList<PanelHistoryEntry> Entries => entries;
    public void Add(PanelHistoryEntry entry) { entries.RemoveAll(x => x.Id == entry.Id); entries.Insert(0, entry); if (entries.Count > 1024) entries.RemoveAt(1024); }
    public void Replace(IEnumerable<PanelHistoryEntry> history) { entries.Clear(); entries.AddRange(history.Take(1024)); }
}
