using System.Globalization;
using System.Runtime.CompilerServices;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Ops;
using KilnShaper.Protocol;

namespace KilnShaper.Panel;

/// <summary>Terrain eyedropper integration on <see cref="ShaperPanel"/>: gives a sampled material to the tool in hand,
/// or to Paint when that tool has none, preserves active material mixes without silently overwriting them, tracks context
/// changes for stale-response rejection, and draws localized swatch/mix controls.</summary>
public sealed partial class ShaperPanel
{
    private SampledMaterialNotice? lastTerrainSample;
    private SampledMaterialNotice? pendingMixSample;

    /// <summary>level-grass (Echo D. Void: an accidental middle click left him on Paint with no way back): what the panel had
    /// before a sample switched it to Paint (<see cref="Paint"/>, set once armed). It lasts while that Paint is in hand and
    /// unused: a dab with it, another tool, a reset or Esc ends it.</summary>
    private sealed record SampleReturn(string Name, ShaperJob? Job, int? JobVariant, int? GroundVariant, bool Armed,
        PanelDraft? External, byte Material, bool Water, bool Air, Color Colour, IReadOnlyDictionary<byte, int> Mix)
    {
        public IShaperTool? Paint { get; init; }
        /// <summary>Takes a feature's tool up again (a prop, a curve); null when it was the panel's own or none.</summary>
        public Action? Again { get; init; }
    }

    private SampleReturn? sampleReturn;

    /// <summary>Replace and Swap material take two samples: "Change" first, then "Into". This says "Change" was the last one filled,
    /// for which tool, and since when: another pick, a dab or the change made begins with "Change" again.</summary>
    private sealed record ChangeSampled(object Of, long Picked, long Applied);
    private ChangeSampled? changeSampled;

    private SampleReturn? LiveSampleReturn() =>
        sampleReturn is { Paint: { } paint } r && ReferenceEquals(armedTool, paint) ? r : null;

    /// <inheritdoc/>
    public bool CanGoBackFromSample { get { lock (gate) return LiveSampleReturn() is not null; } }

    /// <inheritdoc/>
    public string? BackFromSample()
    {
        lock (gate)
        {
            var r = LiveSampleReturn();
            sampleReturn = null;
            if (r is null || disposed) return null;
            material = r.Material; water = r.Water; air = r.Air; PatternColour = r.Colour;
            // sample-review: "Replace mix with Clay" clears the mix before switching to Paint; the tool before it had that mix.
            mix.Clear();
            foreach (var (m, weight) in r.Mix) mix[m] = weight;
            if (r.GroundVariant is { } g) variantOf["ground"] = g; else variantOf.Remove("ground");
            if (r.External is { } draft)
            {
                job = null;
                if (!Arm(draft, r.Name, 0, close: false)) Disarm();
            }
            else if (r.Armed && r.Job is { } j && r.JobVariant is { } at && at >= 0 && at < j.Variants.Count)
            {
                if (!Choose(j, j.Variants[at], close: false, runAction: false)) Disarm();
            }
            else
            {
                Disarm(); Drop(); debounce.Cancel();
                job = r.Job;
                if (r.Job is { } k && r.JobVariant is { } kv) variantOf[k.Id] = kv;
                if (VariantOf(job) is { } v && KindOf(v) == JobKind.Area) Changed();
                r.Again?.Invoke();
            }
            lastTerrainSample = null; // the Ground card's "Paint · Clay" line no longer says what is in hand
            Message = ShaperEscape.BackTo(r.Name);
            return r.Name;
        }
    }

    /// <summary>The back key's cap for the sample toast ("Esc"), or null when it is unbound.</summary>
    private string? BackKeyLabel() => Shortcuts["back"].IsNone ? null : Shortcuts.Label("back", "Esc");

    /// <summary>What a sample is about to leave (null: nothing it can go back to): the panel's own tool, an area tool, Select,
    /// a typed //brush, or a feature's tool that can come back (<see cref="IShaperTool.ComeBack"/>).</summary>
    private SampleReturn? BeforeSample(bool isExternalBrush)
    {
        if (featureTool is { } feature)
            return feature.ComeBack() is { } again ? Leaving(feature.Name, armed: false, draft: null) with { Again = again } : null;
        var current = VariantOf(job);
        bool external = isExternalBrush && armedTool is BrushDabTool;
        if (armedTool is not null && !external && (current is null || KindOf(current) is not (JobKind.Aimed or JobKind.Brush))) return null;
        string name = armedTool?.Name ?? (current is { } v && KindOf(v) == JobKind.Area ? AreaToolLabel(v) : ShaperLocale.Get("badge.select"));
        PanelDraft? draft = external && armedTool is BrushDabTool ext
            ? new PanelDraft("brush", temporary || temporaryOnce, unchecked((ulong)Random.Shared.NextInt64()), new Dictionary<string, string>(ext.Settings), includeProtected)
            : null;
        return Leaving(name, armedTool is not null, draft);
    }

    private SampleReturn Leaving(string name, bool armed, PanelDraft? draft) =>
        new(name, job, job is null ? null : variantOf.GetValueOrDefault(job.Id),
            variantOf.TryGetValue("ground", out int g) ? g : null, armed, draft, material, water, air, PatternColour,
            new Dictionary<byte, int>(mix));

    /// <summary>Most recent sampled material notice (localized name, swatch and icon), or null.</summary>
    public SampledMaterialNotice? LastTerrainSample { get { lock (gate) return lastTerrainSample; } }

    /// <summary>A sampled material held back because an active mix was preserved; call
    /// <see cref="ApplyPendingSampleReplacingMix"/> to replace the mix explicitly.</summary>
    public SampledMaterialNotice? PendingMixSample { get { lock (gate) return pendingMixSample; } }

    /// <summary>Current main palette material id.</summary>
    internal byte CurrentMaterial { get { lock (gate) return material; } }

    /// <summary>Active panel mix entries (material id -> weight).</summary>
    internal IReadOnlyDictionary<byte, int> CurrentMix { get { lock (gate) return new Dictionary<byte, int>(mix); } }

    /// <inheritdoc/>
    public bool HasActiveMix
    {
        get
        {
            lock (gate)
            {
                if (mix.Count > 0) return true;
                if (job is null && armedTool is BrushDabTool ext)
                    return IsMixPattern(ext.Settings.GetValueOrDefault(ShaperToolIds.Pattern));
                return false;
            }
        }
    }

    /// <inheritdoc/>
    public string SampleContextToken
    {
        get
        {
            lock (gate)
            {
                string mixSig = mix.Count == 0
                    ? ""
                    : string.Join(",", mix.OrderBy(x => x.Key).Select(x => $"{x.Key}:{x.Value}"));
                int toolId = armedTool is null ? 0 : RuntimeHelpers.GetHashCode(armedTool);
                string extKind = job is null && armedTool is BrushDabTool ext0
                    ? ext0.Settings.GetValueOrDefault(ShaperToolIds.Kind, "") : "";
                string extPattern = job is null && armedTool is BrushDabTool ext
                    ? ext.Settings.GetValueOrDefault(ShaperToolIds.Pattern, "") : "";
                string extMaterial = job is null && armedTool is BrushDabTool ext2
                    ? ext2.Settings.GetValueOrDefault(ShaperToolIds.Material, "") : "";
                return $"{job?.Id}|{VariantOf(job)?.Id}|{toolId}|{material}|{fromMaterial}|{water}|{air}|{mixSig}|{extKind}|{extPattern}|{extMaterial}";
            }
        }
    }

    /// <summary>True when a brush pattern text represents a multi-material or weighted mix rather than a single material.</summary>
    internal static bool IsMixPattern(string? pattern) =>
        !string.IsNullOrWhiteSpace(pattern) && (pattern.Contains(':') || pattern.Contains(','));

    /// <inheritdoc/>
    public void ClearTerrainSample()
    {
        lock (gate)
        {
            lastTerrainSample = null;
            pendingMixSample = null;
            sampleReturn = null;
            changeSampled = null;
        }
    }

    /// <inheritdoc/>
    public TerrainSampleOutcome ApplyTerrainSample(TerrainSampleMatch sample)
    {
        ArgumentNullException.ThrowIfNull(sample);
        lock (gate) return ApplyTerrainSampleLocked(sample, replaceMix: false);
    }

    /// <summary>Explicitly clears the active material mix and applies the pending sampled material into Paint.</summary>
    public TerrainSampleOutcome ApplyPendingSampleReplacingMix()
    {
        lock (gate)
        {
            if (pendingMixSample is not { } pending)
                return TerrainSampleOutcome.Rejected(TerrainSampleText.NoHit());
            var match = new TerrainSampleMatch(pending.Material, pending.Name,
                pending.Material < 128 ? "Ground" : "Blocks", pending.Icon, default);
            return ApplyTerrainSampleLocked(match, replaceMix: true);
        }
    }

    private TerrainSampleOutcome ApplyTerrainSampleLocked(TerrainSampleMatch sample, bool replaceMix)
    {
        if (disposed || !session.Connected || !session.Grant.CanUse)
            return TerrainSampleOutcome.Rejected(ShaperLocale.Get("toasts.not_on_server"));
        if ((session.Grant.Tabs & ShaperTabs.Brush) == 0)
            return TerrainSampleOutcome.Rejected(TerrainSampleText.NoPermission());
        if (sample.Material == 0)
            return TerrainSampleOutcome.Rejected(TerrainSampleText.InvalidMaterial(0));

        var existing = Materials.Choices.FirstOrDefault(c => c.Material == sample.Material);
        string displayName = ResolveSampleName(sample, existing);
        ItemId icon = existing is { Icon.IsNone: false } ? existing.Icon : sample.Icon;
        Color swatch = TerrainSampleHud.SwatchFor(sample.Material, existing?.Swatch);

        // ux-hand: the tool in hand takes the material; a sample goes to Paint only from a tool that has none.
        object? taker = SampleTaker();
        bool swap = taker is not null && Swaps(taker);
        bool change = swap && !replaceMix && !(changeSampled is { } filled && ReferenceEquals(filled.Of, SwapTool(taker!))
            && filled.Picked == Signals.At(UiSignal.ToolPicked) && filled.Applied == Signals.At(UiSignal.Applied));

        // Never silently overwrite an active material mix (panel mix or external //brush mix pattern). "Change" has none.
        bool externalMix = job is null && armedTool is BrushDabTool extCheck
            && IsMixPattern(extCheck.Settings.GetValueOrDefault(ShaperToolIds.Pattern));
        if (!replaceMix && !change && (mix.Count > 0 || externalMix))
        {
            var preserved = new SampledMaterialNotice(sample.Material, displayName, swatch, icon, MixPreserved: true);
            lastTerrainSample = preserved;
            pendingMixSample = preserved;
            Message = preserved.FeedbackText;
            return TerrainSampleOutcome.PreservedMix(preserved);
        }
        if (taker is not null)
            return TakeSample(taker, sample.Material, existing ?? AddSampled(sample, displayName, icon, swatch),
                new(sample.Material, displayName, swatch, icon, MixPreserved: false), swap, change, replaceMix);

        bool isExternalBrush = job is null && armedTool is BrushDabTool;
        ShaperJob? groundJob = null;
        JobVariant? paintVariant = null;
        if (!isExternalBrush)
        {
            groundJob = ShaperJobs.ById("ground");
            paintVariant = groundJob?.Variants.FirstOrDefault(v => v.Id == "ground.paint");
            if (groundJob is null || paintVariant is null || !ShaperJobs.Allowed(paintVariant, session.Grant))
                return TerrainSampleOutcome.Rejected(TerrainSampleText.NoPermission());
        }

        // level-grass: a sample that changes the tool remembers the one before it (Esc goes back).
        var before = BeforeSample(isExternalBrush);

        // Snapshot prior palette and mix state so any refused Arm/Choose restores the previous selection atomically.
        byte prevMaterial = material;
        bool prevWater = water, prevAir = air, prevFlyout = flyoutOpen;
        Color prevColour = PatternColour;
        var prevRecent = new List<byte>(recent);
        var prevMaterials = Materials;
        var prevPending = pendingMixSample;
        var prevMix = replaceMix && mix.Count > 0 ? new Dictionary<byte, int>(mix) : null;
        Dictionary<string, string>? prevExtSettings = isExternalBrush && armedTool is BrushDabTool extPrev
            ? new Dictionary<string, string>(extPrev.Settings) : null;

        void Rollback()
        {
            material = prevMaterial;
            water = prevWater;
            air = prevAir;
            PatternColour = prevColour;
            recent.Clear();
            recent.AddRange(prevRecent);
            flyoutOpen = prevFlyout;
            Materials = prevMaterials;
            pendingMixSample = prevPending;
            if (prevMix is not null)
            {
                mix.Clear();
                foreach (var (k, v) in prevMix) mix[k] = v;
            }
            if (prevExtSettings is not null && armedTool is BrushDabTool extRestore)
                extRestore.Use(prevExtSettings);
        }

        if (replaceMix) mix.Clear();

        existing ??= AddSampled(sample, displayName, icon, swatch);

        // Use the same palette selection state as SetMaterial without firing an intermediate preview on the old tool.
        material = sample.Material;
        water = false;
        air = false;
        PatternColour = existing.Swatch;
        recent.Remove(sample.Material);
        recent.Insert(0, sample.Material);
        if (recent.Count > 5) recent.RemoveAt(5);
        flyoutOpen = false;
        pendingMixSample = null;

        bool closePanel = !State.Open || Palette.Open;
        if (isExternalBrush && armedTool is BrushDabTool extBrush)
        {
            var next = new Dictionary<string, string>(extBrush.Settings)
            {
                [ShaperToolIds.Kind] = "paint",
                [ShaperToolIds.Material] = sample.Material.ToString(CultureInfo.InvariantCulture),
            };
            next.Remove(ShaperToolIds.Pattern);
            next.Remove(ShaperToolIds.From);
            next.Remove(BrushPreset.YKey);
            if (!Arm(new PanelDraft("brush", temporary || temporaryOnce, unchecked((ulong)Random.Shared.NextInt64()), next, includeProtected),
                ShaperToolText.BrushName("paint"), 0, close: closePanel))
            {
                string error = Message;
                Rollback();
                return TerrainSampleOutcome.Rejected(error);
            }
        }
        else if (!Choose(groundJob!, paintVariant!, close: closePanel, runAction: false))
        {
            string error = Message;
            Rollback();
            return TerrainSampleOutcome.Rejected(error);
        }

        sampleReturn = before is null ? null : before with { Paint = armedTool };
        var back = LiveSampleReturn();
        // sample-review: with a card still open (a sample from the world while the card stays), the card has Esc, and its Esc
        // puts the tool away (its footer says so): the toast then promises no Esc. The world's Esc still goes back later.
        var notice = new SampledMaterialNotice(sample.Material, displayName, swatch, icon, MixPreserved: false,
            SwitchedFrom: back?.Name, BackKey: back is null || State.Open ? null : BackKeyLabel());
        lastTerrainSample = notice;
        Message = notice.FeedbackText;
        return TerrainSampleOutcome.Ok(notice);
    }

    private MaterialChoice AddSampled(TerrainSampleMatch sample, string name, ItemId icon, Color swatch)
    {
        string category = !string.IsNullOrWhiteSpace(sample.Category) ? sample.Category : sample.Material < 128 ? "Ground" : "Blocks";
        var added = new MaterialChoice(sample.Material, name, category, icon, swatch);
        Materials = new MaterialPicker(Materials.Choices.Append(added));
        return added;
    }

    /// <summary>What takes a sampled material: the armed brush or shape, or the tool chosen for the marked area. Null: the tool in
    /// hand has no material (Dig, Level, Paste, Select, a feature's tool).</summary>
    private object? SampleTaker() => featureTool is not null ? null : armedTool switch
    {
        BrushDabTool brush => TakesMaterial(BrushKind(brush)) ? brush : null,
        PanelTool tool => tool.HasMaterial ? tool : null,
        null => VariantOf(job) is { NeedsMaterial: true } v && KindOf(v) == JobKind.Area ? v : null,
        _ => null,
    };

    // A slider on its card arms the same tool anew: it is still the one whose "Change" was filled.
    private object SwapTool(object taker) => VariantOf(job) ?? taker;

    /// <summary>The kinds of brush that have a material of their own (Dig, Smooth and Level have none).</summary>
    internal static bool TakesMaterial(string brushKind) => brushKind is "add" or "paint" or "replace";
    private static string BrushKind(BrushDabTool brush) => brush.Settings.GetValueOrDefault(ShaperToolIds.Kind, "add").ToLowerInvariant();
    private static bool Swaps(object taker) => taker is BrushDabTool brush ? BrushKind(brush) == "replace" : taker is JobVariant { Op: "replace" or "tapestry" };

    /// <summary>The tool in hand keeps its size, its height and its place; only its material changes. A preview on screen is shown
    /// again with it.</summary>
    private TerrainSampleOutcome TakeSample(object taker, byte id, MaterialChoice choice, SampledMaterialNotice notice, bool swap, bool change, bool replaceMix)
    {
        bool closeRing = !State.Open || Palette.Open;
        if (change) fromMaterial = id;
        else
        {
            material = id; water = air = false; PatternColour = choice.Swatch;
            if (replaceMix) mix.Clear();
            pendingMixSample = null;
        }
        recent.Remove(id); recent.Insert(0, id); if (recent.Count > 5) recent.RemoveAt(5);
        flyoutOpen = false;
        string name = armedTool?.Name ?? AreaToolLabel((JobVariant)taker), text = id.ToString(CultureInfo.InvariantCulture);
        bool paint = false;
        switch (taker)
        {
            case BrushDabTool brush:
                paint = BrushKind(brush) == "paint";
                if (job is null) // a typed //brush owns its settings
                {
                    var next = new Dictionary<string, string>(brush.Settings) { [change ? ShaperToolIds.From : ShaperToolIds.Material] = text };
                    if (!change) next.Remove(ShaperToolIds.Pattern);
                    if (paint) { next.Remove(ShaperToolIds.From); next.Remove(BrushPreset.YKey); }
                    brush.Use(next);
                }
                else
                {
                    SyncArmedSettings();
                    if (MakeDraft(VariantOf(job)!).Parameters is { } settings) brush.Use(settings);
                }
                break;
            case PanelTool tool: tool.TakeMaterial(text); break;
            default: Drop(); Changed(); break;
        }
        if (closeRing && State.Open) Close();
        changeSampled = change ? new(SwapTool(taker), Signals.At(UiSignal.ToolPicked), Signals.At(UiSignal.Applied)) : null;
        var back = LiveSampleReturn();
        notice = swap
            ? change ? notice with { For = ShaperLocale.Get("panel.material.change"), Says = TerrainSampleText.Change(notice.Name, ShaperHintBoard.KeyName(Shortcuts.Label("sample"))) }
                : notice with { For = ShaperLocale.Get("panel.material.into"), Says = TerrainSampleText.Into(NameOf(fromMaterial), notice.Name) }
            : paint ? notice with { SwitchedFrom = back?.Name, BackKey = back is null || State.Open ? null : BackKeyLabel() }
            : notice with { For = name, Says = TerrainSampleText.SampledFor(notice.Name, name) };
        lastTerrainSample = notice;
        Message = notice.FeedbackText;
        return TerrainSampleOutcome.Ok(notice);

        string NameOf(int? from) => from is not { } m ? "" : Materials.Of((byte)m)?.Name is { Length: > 0 } known ? known : KernelArgs.MaterialName((byte)m);
    }

    /// <summary>Draws the localized eyedropper hint, last sampled swatch/name and optional "Replace mix" button in the
    /// Ground brush card (wired via coordinator INTEGRATION.patch in ShaperPanel.Drawing.cs).</summary>
    internal void DrawTerrainSampleNotice(UiDraw ui, UiKit k, JobVariant v)
    {
        if (v.Group == "area") return;
        if (!Shortcuts["sample"].IsNone)
            PanelLayout.Note(ui, v.NeedsMaterial ? TerrainSampleText.PanelHintTool(ShaperHintBoard.KeyName(Shortcuts.Label("sample"))) : TerrainSampleText.PanelHint(ShaperHintBoard.KeyName(Shortcuts.Label("sample"))));
        if (lastTerrainSample is not { } notice) return;
        var c = ui.Cursor;
        float side = k.U(22), gap = k.U(8), x = c.ScreenX, y = c.ScreenY;
        var itemIcon = notice.Icon.IsNone ? null : Ui.ItemImage(notice.Icon);
        if (itemIcon is not null) k.ItemSlot(x, y, x + side, y + side, itemIcon, false, default);
        else
        {
            ui.DrawRect(x, y, x + side, y + side, notice.Swatch, k.U(3), filled: true);
            ui.DrawRect(x, y, x + side, y + side, k.TokenColor(UiToken.Gold), k.U(3), filled: false);
        }
        blueprintTexts.Begin(k);
        var banner = blueprintTexts.Fit(notice.BannerText, GameTextStyle.UiControl, Sz(k, 14), Math.Min(Sz(k, 14), 11), c.AvailWidth - side - gap, float.MaxValue, 3);
        float words = banner.Lines.Count * k.LineHeight(GameTextStyle.UiControl, banner.Size);
        BlueprintTexts.Draw(k, banner, x + side + gap, y + Math.Max(0, (side - words) / 2), GameTextStyle.UiControl);
        PanelLayout.Block(ui, k, x, y, x + c.AvailWidth, y + Math.Max(side, words) + k.U(4));
        if (pendingMixSample is { } pending && HasActiveMix &&
            Chip(ui, "sample.replace_mix", TerrainSampleText.ReplaceMix(pending.Name)))
        {
            ApplyPendingSampleReplacingMix();
        }
    }

    private static string ResolveSampleName(TerrainSampleMatch sample, MaterialChoice? existing)
    {
        string numeric = sample.Material.ToString(CultureInfo.InvariantCulture);
        if (!string.IsNullOrWhiteSpace(sample.Name) && sample.Name != numeric) return sample.Name;
        if (existing is not null && !string.IsNullOrWhiteSpace(existing.Name)) return existing.Name;
        return !string.IsNullOrWhiteSpace(sample.Name) ? sample.Name : KernelArgs.MaterialName(sample.Material);
    }
}
