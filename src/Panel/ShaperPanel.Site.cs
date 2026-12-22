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
            // the default the card starts with, not the first block of a list sorted by name (another one in every language)
            siteSupportMaterial = Materials.Choices.Any(m => m.Material == SiteArgs.DefaultSupportMaterial) ? SiteArgs.DefaultSupportMaterial
                : Materials.Choices.FirstOrDefault(m => m.Material >= 128)?.Material
                ?? Materials.Choices.FirstOrDefault()?.Material
                ?? SiteArgs.DefaultSupportMaterial;
            siteIncludeTerrain = true;
            siteReplaceBuildings = false;
            DropStaleSitePreview();
            OptionsChanged();
        }
    }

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

    private void DrawSiteControls(UiDraw ui, UiKit k)
    {
        ui.SectionDivider(ShaperLocale.Get("site.panel.heading"));
        bool fit = siteFit;
        if (ui.Toggle(ShaperLocale.Get("site.panel.toggle"), ref fit)) SetSiteFit(fit);
        if (!siteFit)
        {
            PanelLayout.Note(ui, ShaperLocale.Get("site.panel.legacy_note"));
            DrawSiteSummary(ui);
            return;
        }

        PanelLayout.Note(ui, ShaperLocale.Get("site.panel.exterior_safe_note"));

        // Interior clearance preset chips
        PanelLayout.Note(ui, ShaperLocale.Get("site.panel.clearance_heading"));
        (SiteClearancePreset Preset, string Key)[] clearChoices =
        [
            (SiteClearancePreset.InteriorAndDoors, "site.panel.clear_auto"),
            (SiteClearancePreset.Enclosed, "site.panel.clear_enclosed"),
            (SiteClearancePreset.None, "site.panel.clear_none"),
        ];
        for (int i = 0; i < clearChoices.Length; i++)
        {
            var (preset, key) = clearChoices[i];
            if (Chip(ui, "site.clear." + i, ShaperLocale.Get(key), siteClearPreset == preset, beside: i > 0)) // text-keys: site.panel.clear_*
                SetSiteClearPreset(preset);
        }

        // Bottom-layer support preset chips
        PanelLayout.Note(ui, ShaperLocale.Get("site.panel.supports_heading"));
        (SiteSupportPreset Preset, string Key)[] supportChoices =
        [
            (SiteSupportPreset.FloorPerimeter, "site.panel.support_perimeter"),
            (SiteSupportPreset.FloorAll, "site.panel.support_all"),
            (SiteSupportPreset.FloorCorners, "site.panel.support_corners"),
            (SiteSupportPreset.None, "site.panel.support_none"),
        ];
        for (int i = 0; i < supportChoices.Length; i++)
        {
            var (preset, key) = supportChoices[i];
            if (Chip(ui, "site.support." + i, ShaperLocale.Get(key), siteSupportPreset == preset, beside: i > 0)) // text-keys: site.panel.support_*
                SetSiteSupportPreset(preset);
        }

        if (siteSupportPreset != SiteSupportPreset.None)
        {
            string dropLabel = ShaperLocale.Get("site.panel.max_drop");
            float drop = siteMaxDrop;
            if (TabCardControls.Number(ui, k, dropLabel, dropLabel, ref drop, 0, ClipboardSite.MaxAllowedDrop, 1, "%.0f"))
            {
                int next = Math.Clamp((int)MathF.Round(drop), 0, ClipboardSite.MaxAllowedDrop);
                if (next != siteMaxDrop) SetSiteMaxDrop(next);
            }

            // Visual material slot (reuses native material tile flyout — no typed material IDs)
            var c = ui.Cursor;
            float side = k.U(56);
            var choice = Materials.Choices.FirstOrDefault(m => m.Material == siteSupportMaterial);
            var (clicked, item) = k.Hit("##site.support.material", c.ScreenX, c.ScreenY, c.ScreenX + side, c.ScreenY + side);
            k.ItemSlot(c.ScreenX, c.ScreenY, c.ScreenX + side, c.ScreenY + side,
                choice is null ? null : Ui.ItemImage(choice.Icon), flyoutOpen && siteSupportSlot, item);
            string caption = choice?.Name ?? ShaperLocale.Get("site.panel.pick_support_material");
            blueprintTexts.Begin(k);
            var label = blueprintTexts.Fit(ShaperLocale.Get("site.panel.support_material_label", caption), GameTextStyle.UiControl, Sz(k, 14),
                Math.Min(Sz(k, 14), 11), c.AvailWidth - side - k.U(12), side, 3);
            BlueprintTexts.Draw(k, label, c.ScreenX + side + k.U(12),
                c.ScreenY + (side - label.Lines.Count * k.LineHeight(GameTextStyle.UiControl, label.Size)) / 2, GameTextStyle.UiControl);
            PanelLayout.Block(ui, k, c.ScreenX, c.ScreenY, c.ScreenX + c.AvailWidth, c.ScreenY + side + k.U(6));
            if (clicked) OpenSiteSupportFlyout();
        }

        bool incTerrain = siteIncludeTerrain;
        if (ui.Toggle(ShaperLocale.Get("site.panel.include_terrain"), ref incTerrain)) SetSiteIncludeTerrain(incTerrain);
        bool replaceBld = siteReplaceBuildings;
        if (ui.Toggle(ShaperLocale.Get("site.panel.replace_buildings"), ref replaceBld)) SetSiteReplaceBuildings(replaceBld);

        if (Chip(ui, "site.reset", ShaperLocale.Get("site.panel.reset")))
            ResetSiteFit();

        DrawSiteSummary(ui);
    }

    private void DrawSiteSummary(UiDraw ui)
    {
        if (SitePreview is not { } sp) return;
        ui.SectionDivider(ShaperLocale.Get("site.panel.summary_heading"));
        PanelLayout.Note(ui, SiteConfirmationLabel());
        if (!string.IsNullOrWhiteSpace(sp.Footprint))
            PanelLayout.Note(ui, ShaperLocale.Get("site.panel.footprint", sp.Footprint.Replace(",", "×"), sp.Additions, sp.Clearances, sp.Supports));
        if (!string.IsNullOrWhiteSpace(sp.MaterialBill))
            PanelLayout.Note(ui, ShaperLocale.Get("site.panel.material_bill", sp.MaterialBill));
        if (sp.DeepestColumn > 0)
            PanelLayout.Note(ui, ShaperLocale.Get("site.panel.deepest_column", sp.DeepestColumn));
        if (sp.UnsupportedColumns > 0 && !string.IsNullOrWhiteSpace(sp.UnsupportedNote))
            PanelLayout.Note(ui, ShaperLocale.Get("site.panel.unsupported_span", sp.UnsupportedNote));
        if (sp.PropsAtRisk > 0 && !string.IsNullOrWhiteSpace(sp.PropsRiskNote))
            PanelLayout.Note(ui, ShaperLocale.Get("site.panel.props_risk", sp.PropsAtRisk, sp.PropsRiskNote));
        if (sp.Blocked && !string.IsNullOrWhiteSpace(sp.Refusal))
            PanelLayout.Note(ui, ShaperLocale.Get("site.panel.refusal_reason", sp.Refusal));
    }
}
