using System.Globalization;
using System.Runtime.CompilerServices;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Ops;
using KilnShaper.Protocol;

namespace KilnShaper.Panel;

/// <summary>Terrain eyedropper integration on <see cref="ShaperPanel"/>: routes sampled materials through the existing
/// palette selection path into Paint, preserves active material mixes without silently overwriting them, tracks context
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
    }

    private SampleReturn? sampleReturn;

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
            }
            lastTerrainSample = null; // the Ground card's "Paint · Clay" line no longer says what is in hand
            Message = ShaperEscape.BackTo(r.Name);
            return r.Name;
        }
    }

    /// <summary>The back key's cap for the sample toast ("Esc"), or null when it is unbound.</summary>
    private string? BackKeyLabel() => Shortcuts["back"].IsNone ? null : Shortcuts.Label("back", "Esc");

    /// <summary>What a sample is about to leave (null: nothing it can go back to): the panel's own tool, an area tool, Select,
    /// or a typed //brush; not a feature's tool (Props, a curve), which the panel can't hand back.</summary>
    private SampleReturn? BeforeSample(bool isExternalBrush)
    {
        if (featureTool is not null) return null;
        var current = VariantOf(job);
        bool external = isExternalBrush && armedTool is BrushDabTool;
        if (armedTool is not null && !external && (current is null || KindOf(current) is not (JobKind.Aimed or JobKind.Brush))) return null;
        string name = armedTool?.Name ?? (current is { } v && KindOf(v) == JobKind.Area ? AreaToolLabel(v) : ShaperLocale.Get("badge.select"));
        PanelDraft? draft = external && armedTool is BrushDabTool ext
            ? new PanelDraft("brush", temporary || temporaryOnce, unchecked((ulong)Random.Shared.NextInt64()), new Dictionary<string, string>(ext.Settings), includeProtected)
            : null;
        return new SampleReturn(name, job, job is null ? null : variantOf.GetValueOrDefault(job.Id),
            variantOf.TryGetValue("ground", out int g) ? g : null, armedTool is not null, draft, material, water, air, PatternColour,
            new Dictionary<byte, int>(mix));
    }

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

        // Never silently overwrite an active material mix (panel mix or external //brush mix pattern).
        bool externalMix = job is null && armedTool is BrushDabTool extCheck
            && IsMixPattern(extCheck.Settings.GetValueOrDefault(ShaperToolIds.Pattern));
        if (!replaceMix && (mix.Count > 0 || externalMix))
        {
            var preserved = new SampledMaterialNotice(sample.Material, displayName, swatch, icon, MixPreserved: true);
            lastTerrainSample = preserved;
            pendingMixSample = preserved;
            Message = preserved.FeedbackText;
            return TerrainSampleOutcome.PreservedMix(preserved);
        }

        bool isExternalBrush = job is null && armedTool is BrushDabTool;
        bool isAlreadyPaint = job?.Id == "ground" && VariantOf(job)?.Id == "ground.paint" && armedTool is BrushDabTool;
        ShaperJob? groundJob = null;
        JobVariant? paintVariant = null;
        if (!isExternalBrush && !isAlreadyPaint)
        {
            groundJob = ShaperJobs.ById("ground");
            paintVariant = groundJob?.Variants.FirstOrDefault(v => v.Id == "ground.paint");
            if (groundJob is null || paintVariant is null || !ShaperJobs.Allowed(paintVariant, session.Grant))
                return TerrainSampleOutcome.Rejected(TerrainSampleText.NoPermission());
        }

        // level-grass: a sample that changes the tool remembers the one before it (Esc goes back); one that only changes Paint's
        // material keeps an earlier sample's way back.
        bool externalPaint = isExternalBrush && armedTool is BrushDabTool extKind
            && string.Equals(extKind.Settings.GetValueOrDefault(ShaperToolIds.Kind, "add"), "paint", StringComparison.OrdinalIgnoreCase);
        var before = isAlreadyPaint || externalPaint ? null : BeforeSample(isExternalBrush);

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

        if (existing is null)
        {
            string category = string.IsNullOrWhiteSpace(sample.Category)
                ? (sample.Material < 128 ? "Ground" : "Blocks")
                : sample.Category;
            var added = new MaterialChoice(sample.Material, displayName, category, icon, swatch);
            Materials = new MaterialPicker(Materials.Choices.Append(added));
            existing = added;
        }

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
            if (string.Equals(extBrush.Settings.GetValueOrDefault(ShaperToolIds.Kind, "add"), "paint", StringComparison.OrdinalIgnoreCase))
            {
                extBrush.Use(next);
                if (closePanel && State.Open) Close();
            }
            else if (!Arm(new PanelDraft("brush", temporary || temporaryOnce, unchecked((ulong)Random.Shared.NextInt64()), next, includeProtected),
                ShaperToolText.BrushName("paint"), 0, close: closePanel))
            {
                string error = Message;
                Rollback();
                return TerrainSampleOutcome.Rejected(error);
            }
        }
        else if (isAlreadyPaint && armedTool is BrushDabTool paintBrush)
        {
            SyncArmedSettings();
            var paintDraft = MakeDraft(VariantOf(job)!);
            if (paintDraft.Parameters is not null) paintBrush.Use(paintDraft.Parameters);
            if (closePanel && State.Open) Close();
        }
        else if (!Choose(groundJob!, paintVariant!, close: closePanel, runAction: false))
        {
            string error = Message;
            Rollback();
            return TerrainSampleOutcome.Rejected(error);
        }

        if (!isAlreadyPaint && !externalPaint) sampleReturn = before is null ? null : before with { Paint = armedTool };
        var back = LiveSampleReturn();
        // sample-review: with a card still open (a sample from the world while the card stays), the card has Esc, and its Esc
        // puts the tool away (its footer says so): the toast then promises no Esc. The world's Esc still goes back later.
        var notice = new SampledMaterialNotice(sample.Material, displayName, swatch, icon, MixPreserved: false,
            SwitchedFrom: back?.Name, BackKey: back is null || State.Open ? null : BackKeyLabel());
        lastTerrainSample = notice;
        Message = notice.FeedbackText;
        return TerrainSampleOutcome.Ok(notice);
    }

    /// <summary>Draws the localized eyedropper hint, last sampled swatch/name and optional "Replace mix" button in the
    /// Ground brush card (wired via coordinator INTEGRATION.patch in ShaperPanel.Drawing.cs).</summary>
    internal void DrawTerrainSampleNotice(UiDraw ui, UiKit k, JobVariant v)
    {
        if (v.Group == "area") return;
        var sampleKey = Shortcuts["sample"];
        if (!sampleKey.IsNone && sampleKey.VirtualKey <= 0x103)
            PanelLayout.Note(ui, TerrainSampleText.PanelHint(Shortcuts.Label("sample")));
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
