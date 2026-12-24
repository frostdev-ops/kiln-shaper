using System.Globalization;
using Kiln;
using KilnShaper.Core.Clipboard;
using KilnShaper.Protocol;
using KilnShaper.Site;

namespace KilnShaper.Panel;

/// <summary>Wave 4 #34 site-fit controls, visual support-material picker hook, site preview summary
/// (footprint, material bill, deepest column, unsupported span, props at risk, exact refusal reason),
/// confirmation mode &amp; cost display, quick reset, and 3D overlay dispatch on <see cref="ShaperPanel"/>.</summary>
public sealed partial class ShaperPanel
{
    private bool siteFit;
    private SiteClearancePreset siteClearPreset = SiteClearancePreset.InteriorAndDoors;
    private SiteSupportPreset siteSupportPreset = SiteSupportPreset.FloorPerimeter;
    private int siteMaxDrop = SiteArgs.DefaultDrop;
    private byte siteSupportMaterial = SiteArgs.DefaultSupportMaterial;
    private bool siteIncludeTerrain = true;
    private bool siteReplaceBuildings;
    private bool siteSupportSlot;

    /// <summary>Most recent server site preview state, or null when no site preview is active.</summary>
    public SitePreviewState? SitePreview { get; private set; }

    /// <summary>True when the current staged preview is a blocked site plan (Apply/Enter disabled).</summary>
    public bool SiteApplyBlocked => SitePreview is { Blocked: true };

    /// <summary>Whether site-fit placement mode is enabled in Copy &amp; Paste.</summary>
    public bool SiteFitEnabled { get { lock (gate) return siteFit; } }

    public void SetSiteFit(bool enabled)
    {
        lock (gate)
        {
            if (siteFit == enabled) return;
            siteFit = enabled;
            if (enabled) { blueprintProtected = false; BlueprintInHand?.NotProtected(); }
            DropStaleSitePreview();
            OptionsChanged();
        }
    }

    public void SetSiteClearPreset(SiteClearancePreset preset)
    {
        lock (gate)
        {
            if (siteClearPreset == preset) return;
            siteClearPreset = preset;
            DropStaleSitePreview();
            OptionsChanged();
        }
    }

    public void SetSiteSupportPreset(SiteSupportPreset preset)
    {
        lock (gate)
        {
            if (siteSupportPreset == preset) return;
            siteSupportPreset = preset;
            DropStaleSitePreview();
            OptionsChanged();
        }
    }

    public void SetSiteMaxDrop(int drop)
    {
        lock (gate)
        {
            int clamped = Math.Clamp(drop, 0, ClipboardSite.MaxAllowedDrop);
            if (siteMaxDrop == clamped) return;
            siteMaxDrop = clamped;
            DropStaleSitePreview();
            OptionsChanged();
        }
    }

    public void SetSiteSupportMaterial(byte materialId)
    {
        lock (gate)
        {
            if (materialId == 0) return;
            bool changed = siteSupportMaterial != materialId;
            siteSupportMaterial = materialId;
            recent.Remove(materialId);
            recent.Insert(0, materialId);
            if (recent.Count > 5) recent.RemoveAt(5);
            if (changed)
            {
                DropStaleSitePreview();
                OptionsChanged();
            }
        }
    }

    public void SetSiteIncludeTerrain(bool includeTerrain)
    {
        lock (gate)
        {
            if (siteIncludeTerrain == includeTerrain) return;
            siteIncludeTerrain = includeTerrain;
            DropStaleSitePreview();
            OptionsChanged();
        }
    }

    public void SetSiteReplaceBuildings(bool replaceBuildings)
    {
        lock (gate)
        {
            if (siteReplaceBuildings == replaceBuildings) return;
            siteReplaceBuildings = replaceBuildings;
            DropStaleSitePreview();
            OptionsChanged();
        }
    }

    /// <summary>Quick reset restoring default site-fit presets while keeping site mode ready to preview.</summary>
    public void ResetSiteFit()
    {
        lock (gate)
        {
            siteClearPreset = SiteClearancePreset.InteriorAndDoors;
            siteSupportPreset = SiteSupportPreset.FloorPerimeter;
            siteMaxDrop = SiteArgs.DefaultDrop;
            siteSupportMaterial = DefaultSiteSupport();
            siteIncludeTerrain = true;
            siteReplaceBuildings = false;
            DropStaleSitePreview();
            OptionsChanged();
        }
    }

    /// <summary>The support the card starts with, not the first block of a list sorted by name (another one in every language).</summary>
    private byte DefaultSiteSupport() => Materials.Of(SiteArgs.DefaultSupportMaterial) is not null ? SiteArgs.DefaultSupportMaterial
        : Materials.Choices.FirstOrDefault(m => m.Material >= 128)?.Material
        ?? Materials.Choices.FirstOrDefault()?.Material
        ?? SiteArgs.DefaultSupportMaterial;

    /// <summary>Confirmation readout showing the active mode and material costs (or blocked refusal).</summary>
    public string SiteConfirmationLabel()
    {
        lock (gate)
        {
            if (SitePreview is { } sp)
            {
                if (sp.Blocked)
                    return ShaperLocale.Get("site.panel.confirm_blocked");
                string costs = !string.IsNullOrWhiteSpace(sp.CostSummary) ? sp.CostSummary : sp.MaterialBill;
                return string.IsNullOrWhiteSpace(costs)
                    ? ShaperLocale.Get("site.panel.confirm_free")
                    : ShaperLocale.Get("site.panel.confirm_cost", costs);
            }
            return siteFit ? ShaperLocale.Get("site.panel.mode_site") : ShaperLocale.Get("site.panel.mode_legacy");
        }
    }

    private void AppendSiteDraftParameters(Dictionary<string, string> parameters)
    {
        if (!siteFit) return;
        parameters[SiteArgs.Site] = "1";
        parameters[SiteArgs.Clear] = SiteArgs.FormatClearPreset(siteClearPreset);
        parameters[SiteArgs.Support] = SiteArgs.FormatSupportPreset(siteSupportPreset);
        parameters[SiteArgs.Drop] = siteMaxDrop.ToString(CultureInfo.InvariantCulture);
        if (siteSupportMaterial != 0)
            parameters[SiteArgs.Material] = siteSupportMaterial.ToString(CultureInfo.InvariantCulture);
        parameters[SiteArgs.ReplaceBuildings] = siteReplaceBuildings ? "1" : "0";
        parameters["terrain"] = siteIncludeTerrain ? "1" : "0";
    }

    private void ReceiveSitePreview(ShaperResult r)
    {
        SitePreview = SitePreviewState.Parse(r.Data, cellSize, origin);
        if (SitePreview is { Blocked: true } sp && !string.IsNullOrWhiteSpace(sp.Refusal))
            Message = sp.Refusal;
    }

    private void ClearSitePreview() => SitePreview = null;

    private void DropStaleSitePreview()
    {
        if (SitePreview is not null || State.Draft?.Operation == "paste")
            Drop();
    }

    private void RefreshSitePreviewGrid()
    {
        if (SitePreview is { } sp)
            SitePreview = sp with { CellSize = cellSize, Origin = origin };
    }

    private void DrawSiteOverlay(RenderFrameEvent frame)
    {
        if (frame.PlayHudShown && SitePreview is { } sp && KilnShaper.Preview.WorldCanvas.Of(frame) is { Ready: true } world)
            SitePreviewOverlay.Draw(new KilnWorldDrawSink(world), sp);
    }

    private void OpenSiteSupportFlyout()
    {
        fromSlot = false;
        siteSupportSlot = true;
        flyoutOpen = true;
        flyoutCategory = recent.Count > 0 ? 0 : 1;
    }

    private string SiteFooterApplyLabel(bool compact)
    {
        if (SitePreview is { } sp)
        {
            if (sp.Blocked)
                return ShaperLocale.Get("site.panel.confirm_blocked");
            string costs = !string.IsNullOrWhiteSpace(sp.CostSummary) ? sp.CostSummary : sp.MaterialBill;
            if (!compact && !string.IsNullOrWhiteSpace(costs))
                return ShaperLocale.Get("site.panel.apply_with_cost", ShaperLocale.Key("confirm"), costs);
            return ShaperLocale.Get("site.panel.apply_site", ShaperLocale.Key("confirm"));
        }
        // the word the strip and the hint row say for it too ("Build the walls")
        string make = hand?.Make ?? ShaperLocale.Get("hand.make.other");
        return compact ? make : ShaperLocale.Get("panel.footer.make", make, ShaperLocale.Key("confirm"));
    }

    /// <summary>Whether this tool puts the copy down fitted to the ground.</summary>
    private bool Fitted(JobVariant v) => siteFit && v.Op == "paste";

    /// <summary>What a copy fitted to the ground does with its rooms and with the gap under its floor: its More options.</summary>
    private void DrawSiteControls(UiDraw ui, UiKit k)
    {
        // what the player asks before letting it clear anything: what stands around it stays
        string stays = ShaperLocale.Get("site.panel.exterior_safe_note");
        int clear = ButtonRow(ui, k, "site.clear",
        [
            new(ChipLabel(ShaperLocale.Get("site.panel.clear_auto"), "site.clear.auto"), siteClearPreset == SiteClearancePreset.InteriorAndDoors, Hint: stays),
            new(ChipLabel(ShaperLocale.Get("site.panel.clear_enclosed"), "site.clear.enclosed"), siteClearPreset == SiteClearancePreset.Enclosed, Hint: stays),
            new(ChipLabel(ShaperLocale.Get("site.panel.clear_none"), "site.clear.none"), siteClearPreset == SiteClearancePreset.None),
        ], ShaperLocale.Get("site.panel.clearance_heading"));
        if (clear >= 0) SetSiteClearPreset(clear switch { 0 => SiteClearancePreset.InteriorAndDoors, 1 => SiteClearancePreset.Enclosed, _ => SiteClearancePreset.None });

        int support = ButtonRow(ui, k, "site.support",
        [
            new(ChipLabel(ShaperLocale.Get("site.panel.support_perimeter"), "site.support.perimeter"), siteSupportPreset == SiteSupportPreset.FloorPerimeter),
            new(ChipLabel(ShaperLocale.Get("site.panel.support_all"), "site.support.all"), siteSupportPreset == SiteSupportPreset.FloorAll),
            new(ChipLabel(ShaperLocale.Get("site.panel.support_corners"), "site.support.corners"), siteSupportPreset == SiteSupportPreset.FloorCorners),
            new(ChipLabel(ShaperLocale.Get("site.panel.support_none"), "site.support.none"), siteSupportPreset == SiteSupportPreset.None),
        ], ShaperLocale.Get("site.panel.supports_heading"));
        if (support >= 0)
            SetSiteSupportPreset(support switch { 0 => SiteSupportPreset.FloorPerimeter, 1 => SiteSupportPreset.FloorAll, 2 => SiteSupportPreset.FloorCorners, _ => SiteSupportPreset.None });

        if (siteSupportPreset != SiteSupportPreset.None)
        {
            int drop = siteMaxDrop;
            if (CellsRow(ui, k, "site.drop", ShaperLocale.Get("site.panel.max_drop"), ref drop, 0, ClipboardSite.MaxAllowedDrop)) SetSiteMaxDrop(drop);
            SupportMaterialRow(ui, k);
        }

        bool ground = siteIncludeTerrain;
        if (Switch(ui, ChipLabel(ShaperLocale.Get("site.panel.include_terrain"), "site.ground"), ref ground)) SetSiteIncludeTerrain(ground);
        bool replace = siteReplaceBuildings;
        if (Switch(ui, ChipLabel(ShaperLocale.Get("site.panel.replace_buildings"), "site.replace"), ref replace)) SetSiteReplaceBuildings(replace);
        // only while there is something to put back
        if (!SiteAtDefaults && SmallLine(ui, k, "site.reset", ShaperLocale.Get("site.panel.reset"))) ResetSiteFit();
    }

    /// <summary>Whether <see cref="ResetSiteFit"/> would change nothing.</summary>
    internal bool SiteAtDefaults => siteClearPreset == SiteClearancePreset.InteriorAndDoors && siteSupportPreset == SiteSupportPreset.FloorPerimeter &&
        siteMaxDrop == SiteArgs.DefaultDrop && (siteSupportMaterial == SiteArgs.DefaultSupportMaterial || siteSupportMaterial == DefaultSiteSupport()) && siteIncludeTerrain && !siteReplaceBuildings;

    /// <summary>What the supports are made of, as a swap's rows show a material: its picture, a caption over its name, and the button that
    /// opens the picker.</summary>
    private void SupportMaterialRow(UiDraw ui, UiKit k)
    {
        var c = ui.Cursor;
        float size = Sz(k, CardBody.Text), small = Sz(k, CardBody.Caption), text = Client.ShaperTextScale.Of(k), width = MathF.Floor(c.AvailWidth / k.Scale);
        string caption = ShaperLocale.Get("site.panel.support_material"), more = ChipLabel(ShaperLocale.Get("side_panel.more_materials"), "site.support.all_materials");
        var choice = Materials.Of(siteSupportMaterial);
        string name = choice?.Name ?? ShaperLocale.Get("panel.material.pick_one");
        float line = k.LineHeight(GameTextStyle.UiControl, size), captionHigh = k.LineHeight(GameTextStyle.UiCaption, small);
        float moreWide = WordsWidth(k, more, GameTextStyle.UiButton, Sz(k, CardBody.ButtonText)) + CardBody.ButtonPad;
        float nameWide = WordsWidth(k, name, GameTextStyle.UiControl, size), captionWide = WordsWidth(k, caption, GameTextStyle.UiCaption, small);
        var row = MaterialRowLayout.Build(width, MaterialRowLayout.SwapSlot, Math.Max(nameWide, captionWide), Math.Max(LongestWord(k, name, size), captionWide), 0, moreWide);
        float wrap = k.U(row.NameWidth), px = k.U(size), side = k.U(MaterialRowLayout.SwapSlot);
        bool oneLine = nameWide <= row.NameWidth, open = flyoutOpen && siteSupportSlot;
        float nameHigh = oneLine ? line : ui.MeasureText(name, px, wrap).Height, high = Math.Max(side, captionHigh + nameHigh);
        float x = c.ScreenX, y = c.ScreenY, top = y + (high - side) / 2, at = y + (high - captionHigh - nameHigh) / 2, nx = x + k.U(row.Name);
        long now = Clock();
        if (MaterialShown("site.support", siteSupportMaterial)) PanelFeel.Ui.Get("##site.support.material", now).PickAt = Math.Max(1, now);
        var (clicked, item) = FeelDraw.Slot(k, "##site.support.material", x, top, x + side, top + side, choice is null ? null : Ui.ItemImage(choice.Icon), open, now: now, badge: false);
        k.Text(nx, at, caption, GameTextStyle.UiCaption, small);
        var ink = open ? UiToken.Gold : UiToken.Ink;
        if (oneLine) k.Text(nx, at + captionHigh, name, GameTextStyle.UiControl, size, ink);
        else ui.DrawText(UiLayer.Window, nx, at + captionHigh, name, k.TokenColor(ink), px, wrap);
        if (Pointed(k, item)) Hint(ShaperLocale.Get("panel.feel.hint.pick_material"));
        clicked |= SmallButton(ui, k, more, x + k.U(width - moreWide), y + (high - k.U(CardBody.ButtonAt(text))) / 2, moreWide);
        EndRow(ui, k, x, y, x + c.AvailWidth, y + high);
        if (clicked) OpenSiteSupportFlyout();
    }

    /// <summary>What the preview found: its size and what it needs, and anything in its way. The footer says why it can't go there. False
    /// without a preview.</summary>
    private bool DrawSiteSummary(UiDraw ui, UiKit k)
    {
        if (SitePreview is not { } sp) return false;
        if (!ReferenceEquals(sp, siteWordsFor) || siteWordsIn != footerWords) (siteWords, siteWordsFor, siteWordsIn) = (SiteWords(sp), sp, footerWords);
        if (siteWords.Length == 0) return false;
        Section(ui, k, ShaperLocale.Get("site.panel.summary_heading"));
        foreach (string words in siteWords) Sentence(ui, k, words);
        return true;
    }

    // The preview's lines, made when it comes in or the language changes.
    private string[] siteWords = [];
    private SitePreviewState? siteWordsFor;
    private int siteWordsIn;

    internal static string[] SiteWords(SitePreviewState sp)
    {
        List<string> lines = [];
        if (!string.IsNullOrWhiteSpace(sp.Footprint))
            lines.Add(ShaperLocale.Get("site.panel.footprint", sp.Footprint.Replace(",", " × "), sp.Additions, sp.Clearances, sp.Supports));
        if (!string.IsNullOrWhiteSpace(sp.MaterialBill)) lines.Add(ShaperLocale.Get("site.panel.material_bill", sp.MaterialBill));
        if (sp.DeepestColumn > 0) lines.Add(ShaperLocale.Get("site.panel.deepest_column", sp.DeepestColumn));
        if (sp.UnsupportedColumns > 0 && !string.IsNullOrWhiteSpace(sp.UnsupportedNote)) lines.Add(ShaperLocale.Get("site.panel.unsupported_span", sp.UnsupportedNote));
        if (sp.PropsAtRisk > 0 && !string.IsNullOrWhiteSpace(sp.PropsRiskNote)) lines.Add(ShaperLocale.Get("site.panel.props_risk", sp.PropsAtRisk, sp.PropsRiskNote));
        return [.. lines];
    }
}
