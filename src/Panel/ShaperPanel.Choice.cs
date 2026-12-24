using System.Globalization;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Selections;

namespace KilnShaper.Panel;

/// <summary>What Enter will do, in plain words, or why it can't yet.</summary>
public readonly record struct PanelEnterLine(string Text, string Reason, bool Ready);

/// <summary>Direction A's choice state: the job and variant, the tool's options, the ring gesture and the automatic
/// preview. No drawing here: the host tests drive it, the card and ring draw it.</summary>
public sealed partial class ShaperPanel
{
    public PaletteGesture Palette { get; } = new();
    private bool tabHeld;
    /// <summary>The physical Tab press, independent of the ring/card and Kiln's current input-session ownership.</summary>
    public bool TabHeld { get { lock (gate) return tabHeld; } }
    private readonly PreviewDebounce debounce = new();
    private ShaperJob? job;
    private readonly Dictionary<string, int> variantOf = [];
    private readonly List<byte> recent = [];
    private bool modeOn, moreOpen, moreVariants, flyoutOpen, fromSlot, temporaryOnce;
    private int radius = 4, thickness = 1, repeats = 2, height = 8, amount = 1, strength = 100; // the current tool's (TakeNumbers)
    private int pathDepth = Core.Ops.PathOperations.DefaultDepth, pathClear;
    private int clearSize = Ops.ClearCubeOperation.DefaultSize;
    private string clearAnchor = "bottom";
    private int? fromMaterial;
    private bool useSelectionSize;
    private byte material;
    private string materialSearch = "", brushFalloff = "none";
    private bool temporary, includeAir = true, includeProps = true, merge, includeProtected, maskSurface, maskSolid, maskAir;
    private bool protectedForBrush; // includeProtected was last turned with a brush on the card: it stays on for that brush and the next
    private string maskCategory = "All";
    private readonly Dictionary<byte, int> mix = [];
    public ShaperJob? CurrentJob { get { lock (gate) return job; } }
    public JobVariant? CurrentVariant { get { lock (gate) return VariantOf(job); } }
    private JobVariant? VariantOf(ShaperJob? j) => j is { Variants.Count: > 0 } ? j.Variants[Math.Clamp(variantOf.GetValueOrDefault(j.Id), 0, j.Variants.Count - 1)] : null;
    private bool Allowed(ShaperJob j) => ShaperJobs.Allowed(j, session.Grant);
    private JobKind KindOf(JobVariant v) => v.Kind == JobKind.Aimed && useSelectionSize && IsShape(v) ? JobKind.Area : v.Kind;
    private static bool IsShape(JobVariant v) => v.Id.StartsWith("shapes.", StringComparison.Ordinal);

    // ---- Tab, the ring and the keys ----

    /// <summary>Tab went down (Shaper mode, or inside the card). With the panel closed it opens the ring held; a second
    /// press while browsing, or one on the card, goes back to the world.</summary>
    public void TabDown()
    {
        lock (gate)
        {
            if (disposed || tabHeld || !State.Open && !session.Grant.CanUse) return;
            tabHeld = true;
            long now = Clock();
            if (!State.Open)
            {
                OpenPanel(); Palette.TabDown(now); return;
            }
            switch (Palette.Mode)
            {
                case PaletteMode.Browsing: Palette.TabDown(now); Close(); break;
                case PaletteMode.Held: break;
                default: Close(); break;
            }
        }
    }

    /// <summary>Tab came up: release over a sector picks, a tap leaves the ring open.</summary>
    public void TabUp()
    {
        lock (gate)
        {
            if (disposed || !tabHeld) return;
            tabHeld = false;
            var result = Palette.TabUp(Clock());
            Handle(result);
            if (result.Outcome == PaletteOutcome.Cancel && job is null) Close();
        }
    }

    /// <summary>Kiln ended the owned Tab press without its release (focus loss, world change): nothing will clear the latch,
    /// so clear it here and cancel a held ring rather than pick whatever is under the pointer.</summary>
    public void TabLost()
    {
        lock (gate)
        {
            if (disposed || !tabHeld) return;
            tabHeld = false;
            if (Palette.Mode == PaletteMode.Held) { Palette.Escape(); if (job is null) Close(); }
        }
    }

    /// <summary>The pointer's offset from the ring's centre in UI units.</summary>
    internal void PalettePointer(float dx, float dy)
    {
        lock (gate)
        {
            if (!Palette.Open) return;
            // Each section's band as it shows now: its tools, its groups, or its open group's tools (RingBands).
            var hover = PaletteGeometry.Resolve(dx, dy, Palette.Hover.Sector, bandTileAt ??= (s, x, y) => RingBands.TileAt(x, y, s, Palette.BandGroup(s)));
            pointedSector = hover.Sector;
            Palette.Move(hover.Sector >= 0 && !Allowed(ShaperJobs.Ring[hover.Sector]) ? PaletteHover.None : hover);
        }
    }
    private int pointedSector = -1;
    private Func<int, float, float, int>? bandTileAt;

    /// <summary>The wheel (a notch: 1 down, -1 up) or a shoulder button: the highlight moves along the pointed section's band;
    /// a click, A or Tab's release then uses it (opens a group, goes back, picks a tool). The mouse steers again once it moves.</summary>
    internal bool StepBand(int steps)
    {
        lock (gate)
        {
            if (disposed || !Palette.Open || !Palette.Step(steps)) return false;
            bandSteered = true;
            return true;
        }
    }
    // The highlight was moved by the wheel or a shoulder button, not by the pointer: the resting mouse and a stick held on the
    // same section leave it where it is (RingInput, RingPointerInput).
    private bool bandSteered;
    // When and where (the mouse, in pixels) the band last changed level (a group opened or closed): a click that lands right
    // after it on the same spot (the second click of a double click on a group) must not pick whatever tool has just
    // appeared under the pointer.
    private long groupChangedAt = long.MinValue / 2;
    private System.Numerics.Vector2 groupChangedPointer;
    private void GroupChanged() { groupChangedAt = Clock(); groupChangedPointer = lastPointer; bandSteered = false; }

    private void Handle(PaletteResult r)
    {
        switch (r.Outcome)
        {
            case PaletteOutcome.Pick: Pick(r.Sector, r.Tile); break;
            case PaletteOutcome.OpenCard: OpenJob(ShaperJobs.Ring[r.Sector].Id); break;
            case PaletteOutcome.OpenGroup or PaletteOutcome.GroupBack: GroupChanged(); break;
        }
    }

    private void Pick(int sector, int tile)
    {
        var j = ShaperJobs.Ring[sector];
        if (!Allowed(j)) return;
        if (j.FanCount == 0 || tile >= j.Fan.Count)
        {
            OpenJob(j.Id);
            return;
        }
        var v = j.Fan[tile];
        if (!Choose(j, v)) return;
        // An area shape picked on the ring goes straight to the world, as an aimed tool's pick does: the panel closes and the
        // toast says the clicks. Its options stay on the Area card (owner 2026-12-21: the pick opened the card instead of
        // letting the player use the tool).
        if (AreaTileShape(v) is { } shape)
        {
            Close();
            AreaShapeToast(v, shape);
        }
    }

    // "Ball ready · Left click: the centre. Right click: a point on the edge."
    private void AreaShapeToast(JobVariant v, Selections.AreaForm shape) =>
        EscapeToast(ShaperLocale.Get("toasts.area_shape_ready", v.Label, Selections.AreaGuide.Short(shape)));

    /// <summary>Opens a job's card (ring sector, pill or number key). False when the player's group can't use it.</summary>
    public bool OpenJob(string id)
    {
        lock (gate)
        {
            if (disposed || ShaperJobs.ById(id) is not { } j || !Allowed(j)) return false;
            Palette.Escape(); flyoutOpen = moreVariants = siteSupportSlot = false;
            if (job != j) { job = j; moreOpen = false; blueprintConfirm = null; }
            if (j.Id != "blueprints") blueprintProtected = false;
            OpenPanel();
            switch (j.Id)
            {
                case "history": AskHistory(); break;
                case "settings": RefreshKept(); break;
                case "blueprints": RefreshBlueprints(); break;
            }
            // A card already highlights a variant. Make that the actual world tool too, just as a tile or ring pick does;
            // merely browsing an action card must not run Copy, Undo or a selection command.
            var variant = VariantOf(j);
            if (variant is not null && !ShaperJobs.Allowed(variant, session.Grant))
                variant = j.Variants.FirstOrDefault(v => ShaperJobs.Allowed(v, session.Grant));
            // Opening a card that arms nothing (Props, Blueprints, or Area while a curve is drawn) puts only the panel's
            // tool away. A feature's own tool (the chosen prop, curve mode) stays: its card is where it is adjusted.
            if (variant is not null) Choose(j, variant, close: false, runAction: false);
            else { ForgetOtherToolsMessage(null); Disarm(); Drop(); debounce.Cancel(); }
            return true;
        }
    }

    /// <summary>Number keys 1–8 in the panel.</summary>
    public bool JumpTo(int number) => ShaperJobs.ByNumber(number) is { } j && OpenJob(j.Id);

    /// <summary>Chooses a job's variant by id ("fill.walls"), as a tile click or a ring pick does.</summary>
    public bool Choose(string jobId, string variantId)
    {
        lock (gate)
        {
            if (ShaperJobs.ById(jobId) is not { } j || j.Variants.FirstOrDefault(v => v.Id == variantId) is not { } v) return false;
            return Choose(j, v);
        }
    }

    /// <summary>A ring pick closes the panel for aimed tools and brushes (the ghost follows the crosshair at once); a tile
    /// in the card arms them and keeps the card, so their options can still change. <paramref name="keepArea"/>: an area shape
    /// is only the next areas' shape; a marked area stays as it is.</summary>
    private bool Choose(ShaperJob j, JobVariant v, bool close = true, bool runAction = true, bool keepArea = false)
    {
        if (disposed || !Allowed(j)) return false;
        if (!ShaperJobs.Allowed(v, session.Grant)) { Message = WhyVariant(v, session.Grant); return false; }
        SyncArmedSettings();
        var kind = KindOf(v);
        if (runAction || kind != JobKind.Action) session.PutOtherToolsAway();
        bool switched = job != j;
        if (switched || VariantOf(j) != v) moreOpen = false; // it stands where the picked tool's rows go
        job = j; variantOf[j.Id] = j.Variants.ToList().IndexOf(v);
        if (j.Id != "blueprints") blueprintProtected = false;
        TakeNumbers(v);
        EndWaterAndAir(v);
        // Turned on for another tool it is meant for one change; a brush would take it along for every stroke.
        if (kind == JobKind.Brush && !protectedForBrush) includeProtected = false;
        ForgetOtherToolsMessage(v);
        Drop(); debounce.Cancel();
        Signals.Raise(UiSignal.ToolPicked, Clock(), v.Id);
        if (kind is not (JobKind.Aimed or JobKind.Brush)) Disarm();
        switch (kind)
        {
            case JobKind.Area: Changed(); break;
            case JobKind.Aimed: Arm(MakeDraft(v), v.Label, 0, close); break;
            case JobKind.Brush: Arm(MakeDraft(v), v.Label, 0, close); break;
            case JobKind.Action when runAction:
                // Undo or Redo picked on the ring opens the History card without OpenJob: its list is read here.
                if (switched && j.Id == "history") RefreshHistoryQuietly();
                RunAction(v, keepArea); break;
        }
        return true;
    }

    private void RunAction(JobVariant v, bool keepArea)
    {
        switch (v.Op)
        {
            case "copy": RequestFromUi("copy"); Message = ShaperLocale.Get("panel.copy.copying", ShaperLocale.Key("paste")); break;
            case "sel":
                var shape = new ShaperArgs().Set("shape", v.Value ?? "cuboid");
                RequestFromUi("sel", keepArea ? shape.Set("keep", true) : shape); break;
            case "undo" or "redo": StepHistory(v.Op); break;
        }
    }

    /// <summary>A tool that works the moment it is chosen (Copy, Undo, Redo). An area shape isn't one: it says what the next
    /// clicks mark.</summary>
    internal static bool ActsAtOnce(JobVariant v) => v.Kind == JobKind.Action && AreaTileShape(v) is null;

    /// <summary>Ctrl+wheel in the world, and a gamepad's LB and RB in the card: the job's next or previous tool (UX.md §7). It only
    /// moves the choice: a tool that acts at once is passed over (Copy ran each time the wheel went by, and the player's copy was
    /// gone), a marked area keeps its shape, and the card stays open or closed as it was. False when there is nothing to step
    /// to.</summary>
    public bool Wheel(int steps, KeyMods mods)
    {
        lock (gate)
        {
            if (disposed || (mods & KeyMods.Ctrl) == 0 || steps == 0 || job is null || VariantOf(job) is not { } current) return false;
            var list = job.Group(current.Group).Where(v => ShaperJobs.Allowed(v, session.Grant)).ToArray();
            int at = Array.IndexOf(list, current), stops = list.Count(v => !ActsAtOnce(v));
            if (at < 0 || stops == 0 || stops == 1 && !ActsAtOnce(current)) return false;
            // a wheel spun fast steps more than once: whole rounds end where they began
            for (int left = (Math.Abs(steps) - 1) % stops + 1; left > 0;)
            {
                at = ((at + Math.Sign(steps)) % list.Length + list.Length) % list.Length;
                if (!ActsAtOnce(list[at])) left--;
            }
            var next = list[at];
            if (next == current) return true;
            // An area shape says its clicks, as a ring pick of it does (an aimed tool or brush says "ready" in Choose).
            if (Choose(job, next, close: false, keepArea: true) && AreaTileShape(next) is { } shape) AreaShapeToast(next, shape);
            return true;
        }
    }

    /// <summary>Esc inside the panel: one level per press, and a toast says which (panel-fix).</summary>
    public void Back()
    {
        lock (gate)
        {
            var step = BackStep();
            bool closes = step == PanelBack.ClosePalette && job is null;
            switch (step)
            {
                case PanelBack.CloseFlyout: flyoutOpen = false; siteSupportSlot = false; break;
                case PanelBack.CloseGroup: Palette.Back(); GroupChanged(); break;
                case PanelBack.ClosePalette: Palette.Escape(); if (job is null) Close(); break;
                case PanelBack.CloseMore: moreOpen = false; break;
                case PanelBack.Disarm: Disarm(); break;
                case PanelBack.DropPreview: Drop(); debounce.Cancel(); break;
                default: Close(); break;
            }
            EscapeToast(PanelEscape.Done(step, closes));
        }
    }

    private PanelBack BackStep() => PanelEscape.Step(flyoutOpen, Palette.Open, moreOpen && DrawsMoreOptions(job) && VariantOf(job) is { } shown && HasMoreOptions(shown), armedTool is not null, HasPreview, Palette.Group >= 0);

    /// <summary>card-footer: the cards that draw the More options fold (Fill, Shapes, Ground, Copy). On any other card (Area,
    /// History, Settings, Blueprints, a feature's tab, an external brush) an open fold left from an earlier card is not on
    /// screen, so Esc skips that step and its button says what Esc really does next.</summary>
    internal static bool DrawsMoreOptions(ShaperJob? j) => j?.Id is "fill" or "shapes" or "ground" or "copy";


    /// <summary>The fold's one-off temporary switch, as its toggle sets it (the host tests).</summary>
    internal void SetTemporaryOnce(bool on) { lock (gate) temporaryOnce = on; }

    /// <summary>The fold's "include protected" switch (admins), as its toggle sets it (the host tests).</summary>
    internal void SetIncludeProtected(bool on) { lock (gate) { includeProtected = on; protectedForBrush = on && VariantOf(job)?.Kind == JobKind.Brush; OptionsChanged(); } }

    /// <summary>Whether More options is open (the host tests).</summary>
    internal bool MoreOptionsOpen { get { lock (gate) return moreOpen; } }

    /// <summary>Opens or folds More options (its chip; the host tests).</summary>
    internal void ToggleMoreOptions() { lock (gate) moreOpen = !moreOpen; }

    /// <summary>The footer's Esc button: what the next Esc in the card does ("Esc · Drop preview").</summary>
    internal string EscapeLabel() { lock (gate) return PanelEscape.Label(BackStep()); }

    /// <summary>Opens the material picker for the main slot (as clicking it does).</summary>
    internal void OpenMaterialPicker() { lock (gate) OpenFlyout(false); }

    /// <summary>Where Esc's toasts go (Shaper's one toast under the mode badge; the tests listen).</summary>
    internal Action<string> EscapeToast { get; init; } = ShaperToasts.Show;

    private EscapeStep escapeAhead = EscapeStep.None;

    /// <summary>What the next Esc in Shaper mode will do (the client tells it every tick): the glance card shows it.</summary>
    public void EscapeAhead(EscapeStep step) { lock (gate) escapeAhead = step; }

    /// <summary>The glance card's Esc words ("Put tool away"), or null when Esc is the game's.</summary>
    internal string? GlanceEscape() { lock (gate) return ShaperEscape.Next(escapeAhead); }

    /// <summary>The armed tool or the selected area repair, for the badge and hints. Area tools still leave clicks
    /// marking corners; null means Select.</summary>
    public string? ToolName { get { lock (gate) return armedTool?.Name
        ?? (VariantOf(job) is { } v && FragmentRepair(v) ? FragmentRepairName : null); } }

    /// <summary>Shaper mode turned on or off: the glance card shows only in Shaper mode. Leaving the mode (a game menu, death,
    /// a world change: Kiln ends the tool input and a held Tab's release never arrives) puts the ring and the card away, so
    /// no Kiln window keeps the pointer; the chosen tool is kept for next time.</summary>
    public void ModeChanged(bool on)
    {
        lock (gate)
        {
            modeOn = on;
            if (!on) { tabHeld = false; enterFor = 0; }
            if (!on) DropSideFocus(); // side-panel: the freed pointer goes back now, not a tick later
            if (!on && !disposed && State.Open) Close();
        }
    }

    // ---- materials ----

    public void SetMaterial(byte value)
    {
        lock (gate)
        {
            if (value == 0) return;
            material = value; water = air = false; mix.Clear(); // one material picked: it is what the change uses, not an older mix
            MaterialWanted();
            if (Materials.Of(value) is { } c) PatternColour = c.Swatch;
            recent.Remove(value); recent.Insert(0, value); if (recent.Count > 5) recent.RemoveAt(5);
            Signals.Raise(UiSignal.MaterialPicked, Clock(), value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            OptionsChanged();
        }
    }

    public void SetFromMaterial(byte value) { lock (gate) { fromMaterial = value == 0 ? null : value; OptionsChanged(); } }

    // ---- the automatic preview ----

    /// <summary>Something the preview depends on changed: rebuild it after a quiet moment (area tools only).</summary>
    private void Changed()
    {
        if (VariantOf(job) is { } v && KindOf(v) == JobKind.Area) { autoRetried = false; debounce.Changed(Clock()); }
    }

    /// <summary>An option changed in the card: area tools re-preview; an armed aimed tool or brush takes the new options.</summary>
    private void OptionsChanged()
    {
        if (VariantOf(job) is not { } v) return;
        if (!ShaperJobs.Allowed(v, session.Grant)) { Disarm(); return; }
        var kind = KindOf(v);
        if (kind == JobKind.Area) chestsOf = null; else ForgetChests(); // what the last preview left was of the options it had
        if (kind == JobKind.Area) { Drop(); Changed(); }
        else if (kind is JobKind.Aimed or JobKind.Brush && toolRequested)
            Arm(MakeDraft(v), v.Label, 0, close: false);
        else if (v.Op == "paste" && (SitePreview is not null || State.Draft?.Operation == "paste"))
            Drop();
    }

    private void AutoPreview()
    {
        if (State.Phase == PreviewPhase.Applying || Job.Active) return; // keep waiting until the edit is done
        debounce.Done();
        if (SendAreaHeight()) return; // the area with its new height comes first, and then its preview
        if (VariantOf(job) is not { } v || KindOf(v) != JobKind.Area || !EnterLineFor(v).Ready) return;
        StageAt(MakeDraft(v), ReachOf(v), auto: true);
    }

    /// <summary>The card's second context row: what Enter will do, or why not yet.</summary>
    internal PanelEnterLine EnterLine() { lock (gate) return VariantOf(job) is { } v ? EnterLineFor(v) : new("", ShaperLocale.Get("panel.enter.pick_tool"), false); }

    /// <summary>The material the tool still needs, in one sentence; null: none.</summary>
    private string? MaterialMissing(JobVariant v) =>
        v.NeedsMaterial && !UsesGroundsOwn(v) && (material == 0 && !water && !air || v.Op == "path" && air) ? ShaperLocale.Get("panel.enter.pick_material")
        : v.Op == "replace" && fromMaterial is null ? ShaperLocale.Get("panel.enter.pick_from") : null;

    /// <summary>The footer of an area tool says why its button is grey where the card's rows don't: only the pointer's tip told it, and a
    /// controller has none. (Without an area, or without a Curve for a path, the Area row says it.)</summary>
    private string? AreaToolMisses() => HasPreview || Job.Active || session.Selection.Selection is null || VariantOf(job) is not { } v || KindOf(v) != JobKind.Area
        || !ShaperJobs.Allowed(v, session.Grant) || WaterTool(v) ? null : MaterialMissing(v);

    private PanelEnterLine EnterLineFor(JobVariant v)
    {
        if (!ShaperJobs.Allowed(v, session.Grant)) return new("", ShaperLocale.Get("panel.enter.group_cant"), false);
        if (WaterBlocked(v) is { } blocked) return new("", blocked, false);
        if (!toolRequested && armedTool is null && !HasPreview && KindOf(v) is JobKind.Aimed or JobKind.Brush)
            return new(ShaperLocale.Get("panel.enter.corners"), "", true);
        switch (KindOf(v))
        {
            case JobKind.Brush when v.Value == "replace" && fromMaterial is null: return new("", ShaperLocale.Get("panel.enter.pick_from"), false);
            case JobKind.Brush: return new(ShaperLocale.Get("panel.enter.brush"), "", true);
            case JobKind.Aimed:
                if (v.Op == "paste" && (siteFit || SitePreview is not null))
                    return SitePreview is { Blocked: true } blockedSite
                        ? new("", string.IsNullOrWhiteSpace(blockedSite.Refusal) ? ShaperLocale.Get("site.panel.confirm_blocked") : blockedSite.Refusal, false)
                        : new(SiteConfirmationLabel(), "", true);
                return new(v.Op == "paste" ? ShaperLocale.Get("panel.enter.paste", ShaperLocale.Key("confirm"))
                    : v.Op == "clearcube" ? ShaperLocale.Get("panel.enter.clearcube", ShaperLocale.Key("confirm"))
                    : ShaperLocale.Get("panel.enter.aimed", ShaperLocale.Key("confirm")), "", true);
            case JobKind.Action or JobKind.View: return new(v.Label, "", true);
        }
        var s = session.Selection;
        if (v.Op == "path" && s.Selection?.Shape != SelectionShape.Curve)
            return new("", ShaperLocale.Get("panel.enter.need_curve"), false);
        if (s.Selection is null) return new("", ShaperLocale.Get("panel.enter.mark_area"), false);
        string Name(int? id) => id is { } m ? Materials.Of((byte)m)?.Name ?? ShaperLocale.Get("panel.enter.the_material") : "";
        if (WaterBlocked(v) is { } why) return new("", why, false);
        if (MaterialMissing(v) is { } missing) return new("", missing, false);
        string label = v.Op == "excavate" ? ShaperLocale.Get("tools.fill.variants.excavate") : AreaToolLabel(v);
        bool counted = s.Cells > 0; // a shape whose count was stopped has none
        string cells = counted ? ShaperLocale.Get("panel.enter.cells", label, s.Cells) : label;
        string into = air ? AirName : water ? WaterName : mix.Count > 0 ? MixWords() : Name(material);
        return v.Op switch
        {
            "replace" => new(ShaperLocale.Get("panel.enter.replace", cells, Name(fromMaterial), into), "", true),
            "excavate" or "hollow" or "cut" or "smooth" or "flatten" or "lower" or "stack" or "move" or ShaperJobs.RemoveObjects => new(cells, "", true),
            "drain" => new(counted ? ShaperLocale.Get("panel.enter.drain", s.Cells) : label, "", true),
            _ when UsesGroundsOwn(v) => new(cells, "", true),
            _ => new(ShaperLocale.Get("panel.enter.with", cells, into), "", true),
        };
    }

    /// <summary>The mix in words ("Stone ×2 · Sand ×1"): the card's mix line and what Enter will use. Kept while the mix and the
    /// names are the same (the card reads it every frame).</summary>
    private string MixWords()
    {
        if (mixWords is { } kept && ReferenceEquals(kept.Names, Materials) && SameMix(kept.Mix)) return kept.Text;
        string text = string.Join(" · ", mix.OrderBy(x => x.Key).Select(x =>
            $"{Materials.Of(x.Key)?.Name ?? ShaperLocale.Get("panel.material.unnamed")} ×{x.Value}"));
        mixWords = (Materials, new(mix), text);
        return text;
    }
    private bool SameMix(Dictionary<byte, int> other)
    {
        if (other.Count != mix.Count) return false;
        foreach (var (m, weight) in mix) if (!other.TryGetValue(m, out int had) || had != weight) return false;
        return true;
    }
    private (MaterialPicker Names, Dictionary<byte, int> Mix, string Text)? mixWords;

    // ---- drafts ----

    internal PanelDraft DraftFor(JobVariant v) { lock (gate) return MakeDraft(v); }

    /// <summary>The draft for a bare operation name ("replace", "brush"): its first variant in the ring.</summary>
    private PanelDraft BuildDraft(string op) => MakeDraft(ShaperJobs.Ring.SelectMany(j => j.Variants).FirstOrDefault(v => v.Op == op)
        ?? new JobVariant(op, "", op, JobKind.Area, "more") { Text = PlainOperation(op) });

    /// <summary>The strength <paramref name="v"/> is sent with: a brush may be turned down to 0 %, but Smooth area and Level area
    /// (whose slider starts at 1 %) are refused at 0, so a brush's 0 counts as 1 % there.</summary>
    private int StrengthFor(JobVariant v) => v.Op is "smooth" or "flatten" ? Math.Max(1, strength) : strength;

    /// <summary>The radius <paramref name="v"/> is sent with: a brush goes down to 0 (one cell), a shape is at least 1, as its
    /// slider and its ghost say.</summary>
    private int RadiusFor(JobVariant v) => IsShape(v) ? Math.Max(1, radius) : radius;

    private PanelDraft MakeDraft(JobVariant v)
    {
        static string N(int x) => x.ToString(CultureInfo.InvariantCulture);
        if (v.Op == "clearcube")
        {
            var clearParams = new Dictionary<string, string>
            {
                [ShaperToolIds.Size] = N(clearSize),
                ["anchor"] = clearAnchor,
                [ShaperToolIds.Props] = clearObjects ? "1" : "0",
            };
            return new(v.Op, temporary || temporaryOnce, unchecked((ulong)Random.Shared.NextInt64()), clearParams, includeProtected);
        }
        // Takes the objects of the marked area; none of the options below are its own, and none of More options, which its card
        // doesn't have: one that is still on for another tool never goes with it unseen.
        if (v.Op == ShaperJobs.RemoveObjects) return new(v.Op, temporary, unchecked((ulong)Random.Shared.NextInt64()), new Dictionary<string, string>());
        var p = new Dictionary<string, string>
        {
            [ShaperToolIds.Material] = material.ToString(CultureInfo.InvariantCulture),
            [ShaperToolIds.Radius] = N(RadiusFor(v)), [ShaperToolIds.Size] = N(RadiusFor(v)), [ShaperToolIds.Height] = N(height),
            [ShaperToolIds.Thickness] = N(thickness), [ShaperToolIds.Strength] = (StrengthFor(v) / 100d).ToString("R", CultureInfo.InvariantCulture),
            [ShaperToolIds.Count] = N(repeats), [ShaperToolIds.Cells] = N(amount),
            [ShaperToolIds.Merge] = merge ? "1" : "0", [ShaperToolIds.Air] = includeAir ? "1" : "0",
            [ShaperToolIds.Props] = (v.Op == "excavate" ? clearObjects : includeProps) ? "1" : "0",
        };
        if (TakesSide(v)) p[ShaperToolIds.Direction] = Direction(false); // its side is fixed from here on
        if (v.Op == "brush") { p[ShaperToolIds.Kind] = v.Value ?? "add"; p["falloff"] = brushFalloff; }
        if (v.Op == "masonry") p[ShaperToolIds.Kind] = v.Value ?? "BoxSolid";
        if (fromMaterial is { } from && (v.Op is "replace" or "tapestry" || v.Op == "brush" && v.Value == "replace")) p[ShaperToolIds.From] = from.ToString(CultureInfo.InvariantCulture);
        if (useSelectionSize && v.Kind == JobKind.Aimed && IsShape(v)) { p.Remove(ShaperToolIds.Radius); p.Remove(ShaperToolIds.Size); p.Remove(ShaperToolIds.Height); }
        // Water: Fill sends material=water (the server's water.set); Drain empties the marked area, so no radius (a radius
        // drains a circle around the player). Neither takes a mask or a mix.
        if (WaterFor(v)) p[ShaperToolIds.Material] = "water";
        else if (air) p[ShaperToolIds.Material] = "air";
        if (v.Op == "drain") { p.Remove(ShaperToolIds.Radius); p.Remove(ShaperToolIds.Size); }
        if (v.Op == "path")
        {
            p.Remove(ShaperToolIds.Radius); p.Remove(ShaperToolIds.Size); p.Remove(ShaperToolIds.Height);
            p.Remove(ShaperToolIds.Thickness); p.Remove(ShaperToolIds.Strength); p.Remove(ShaperToolIds.Count);
            p.Remove(ShaperToolIds.Cells); p.Remove(ShaperToolIds.Direction); p.Remove(ShaperToolIds.Merge);
            p.Remove(ShaperToolIds.Air); p.Remove(ShaperToolIds.Props);
            p["depth"] = N(pathDepth);
            if (pathClear > 0) p["clear"] = N(pathClear);
        }
        if (!WaterTool(v) && (maskSurface || maskSolid || maskAir || maskCategory != "All"))
            p[ShaperToolIds.Mask] = string.Join(",", new[] { maskSurface ? "surface" : "", maskSolid ? "solid" : "", maskAir ? "air" : "", maskCategory == "All" ? "" : maskCategory.ToLowerInvariant() }.Where(x => x.Length > 0));
        if (!WaterTool(v) && mix.Count > 0) p[ShaperToolIds.Pattern] = string.Join(",", mix.OrderBy(x => x.Key).Select(x => $"{x.Key}:{x.Value}"));
        if (UsesGroundsOwn(v))
        {
            // level-grass (owner 12-21: "Level should level the area with the materials already there"): Level and Smooth
            // show no material in their card, so the palette's (its default, a pick for Paint, a sample) never goes with them.
            // The server then fills new cells with the ground that is there, as a typed //brush flatten does. Raise does the same
            // until the player picks a material for it.
            p.Remove(ShaperToolIds.Material);
            p.Remove(ShaperToolIds.Pattern);
        }
        if (FragmentRepair(v))
        {
            p["fragments"] = "yes";
            p.Remove(ShaperToolIds.Material);
            p.Remove(ShaperToolIds.Pattern);
            // review (1.3.1): a 1.3.0 server speaks the same protocol but ignores fragments=yes, so with no strength it
            // would smooth the whole area at full strength. Strength 0 is outside Smooth's 0.01–1: such a server refuses the
            // repair instead. A server with fragment repair ignores strength here.
            p[ShaperToolIds.Strength] = "0";
        }
        if (v.Op == "paste") AppendSiteDraftParameters(p);
        if (v.Op == "wedge") AddWedgeParameters(p, KindOf(v));
        if (v.Op == "arch") AddArchParameters(p, KindOf(v));
        AddMarkedHeights(p, v);
        // Level goes to the height of the area's first corner (a cell of the world), not to a row of the area.
        if (v.Op == "flatten" && session.Selection.Selection is { } level) { p.Remove(ShaperToolIds.Height); p["y"] = N(LevelHeight(level)); }
        // the server refuses a fitted copy that is temporary, and with "include protected" it doesn't look for protected objects: what
        // another tool left on isn't on the fitted copy's card, so it never goes with it unseen
        return new(v.Op, temporary || temporaryOnce && !Fitted(v), unchecked((ulong)Random.Shared.NextInt64()), p, includeProtected && OffersProtected(v));
    }

    /// <summary>Level and Smooth (brush and whole area): they reshape the ground with its own material and offer no material
    /// choice (<see cref="JobVariant.NeedsMaterial"/> is false), so their drafts carry none.</summary>
    internal static bool KeepsGroundMaterial(JobVariant v) =>
        v.Op is "flatten" or "smooth" || v.Op == "brush" && v.Value is "flatten" or "smooth";
}
