using Kiln;
using KilnShaper.Core.Clipboard;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using KilnShaper.Site;
using Xunit;

namespace KilnShaper.Tests.Site;

/// <summary>Panel &amp; 3D overlay tests for Wave 4 #34 site placement: distinct marker shapes + labels + colors,
/// panel site-fit state, blocked preview handling, confirmation mode &amp; cost visibility, quick reset,
/// and legacy paste draft preservation.</summary>
public sealed class SitePanelPreviewTests
{
    private sealed class RecordingDrawSink : ISiteDrawSink
    {
        public List<(WorldPosition At, Color Colour, float Size, SiteOverlayShape Shape)> Markers { get; } = [];
        public List<(WorldPosition From, WorldPosition To, Color Colour)> Lines { get; } = [];
        public List<(WorldPosition Min, WorldPosition Max, Color Colour)> Boxes { get; } = [];
        public List<(WorldPosition At, string Text, Color Colour)> Labels { get; } = [];

        public void Marker(WorldPosition at, Color colour, float size, SiteOverlayShape shape) => Markers.Add((at, colour, size, shape));
        public void Line(WorldPosition from, WorldPosition to, Color colour) => Lines.Add((from, to, colour));
        public void Box(WorldPosition min, WorldPosition max, Color colour) => Boxes.Add((min, max, colour));
        public void Label(WorldPosition at, string text, Color colour) => Labels.Add((at, text, colour));
    }

    [Fact]
    public void Overlay_separates_additions_clearances_supports_and_blocked_cells_with_shapes_labels_and_colors()
    {
        var args = new ShaperArgs()
            .Set(SiteArgs.ResultMode, 1)
            .Set(SiteArgs.ResultOk, 0)
            .Set(SiteArgs.ResultBlocked, 1)
            .Set(SiteArgs.ResultFootprint, "5,6,5")
            .Set(SiteArgs.ResultBill, "Wood Block ×24, Stone Block ×6")
            .Set(SiteArgs.ResultDeepest, 3)
            .Set(SiteArgs.ResultUnsupported, 1)
            .Set(SiteArgs.ResultUnsupportedNote, "1 column exceeds max drop 4")
            .Set(SiteArgs.ResultPropsRisk, 1)
            .Set(SiteArgs.ResultPropsRiskNote, "Storage Chest reaches (12, 8, 10)")
            .Set(SiteArgs.ResultRefusalCode, "Occupied")
            .Set(SiteArgs.ResultRefusal, "Prop Storage Chest reaches (12, 8, 10).")
            .Set(SiteArgs.ResultMarkers, "A:10,10,10;C:11,11,10;S:12,10,10,7,3;B:12,8,10;P:12,8,10");

        var state = SitePreviewState.Parse(args, 0.5, default);
        Assert.NotNull(state);
        Assert.True(state!.Blocked);
        Assert.Equal("5,6,5", state.Footprint);
        Assert.Equal(3, state.DeepestColumn);
        Assert.Equal(1, state.UnsupportedColumns);
        Assert.Equal(1, state.PropsAtRisk);

        var sink = new RecordingDrawSink();
        SitePreviewOverlay.Draw(sink, state);

        // Distinct marker shapes AND labels (not color-only!)
        Assert.Contains(sink.Markers, m => m.Shape == SiteOverlayShape.Square);   // Additions
        Assert.Contains(sink.Markers, m => m.Shape == SiteOverlayShape.Diamond);  // Clearances
        Assert.Contains(sink.Markers, m => m.Shape == SiteOverlayShape.Triangle); // Supports
        Assert.Contains(sink.Markers, m => m.Shape == SiteOverlayShape.Cross);    // Blocked / props at risk
        Assert.NotEmpty(sink.Lines);   // Support column drop line
        Assert.NotEmpty(sink.Boxes);   // Blocked highlight box
        Assert.True(sink.Labels.Count >= 4);
    }

    [Fact]
    public void Panel_site_fit_draft_blocked_apply_guard_confirmation_summary_and_quick_reset()
    {
        var session = new PanelSessionTests.Session();
        using var panel = new ShaperPanel(session);
        panel.SetGrid(0.5, default);
        panel.SetMaterials([
            new MaterialChoice(143, "Wood Block", "Blocks", new(101), new(140, 100, 60, 255)),
            new MaterialChoice(155, "Stone Block", "Blocks", new(102), new(120, 120, 120, 255)),
        ]);

        var copyJob = ShaperJobs.ById("copy")!;
        var pasteVariant = copyJob.Variants.First(v => v.Op == "paste");

        // Default: site fit is OFF -> legacy paste draft has no site=1
        var legacyDraft = panel.DraftFor(pasteVariant);
        Assert.False(legacyDraft.Parameters!.ContainsKey(SiteArgs.Site));

        // Enable site fit and configure options
        panel.SetSiteFit(true);
        panel.SetSiteClearPreset(SiteClearancePreset.InteriorAndDoors);
        panel.SetSiteSupportPreset(SiteSupportPreset.FloorPerimeter);
        panel.SetSiteMaxDrop(8);
        panel.SetSiteSupportMaterial(155);
        panel.SetSiteIncludeTerrain(false);

        var siteDraft = panel.DraftFor(pasteVariant);
        Assert.Equal("1", siteDraft.Parameters![SiteArgs.Site]);
        Assert.Equal("auto", siteDraft.Parameters[SiteArgs.Clear]);
        Assert.Equal("perimeter", siteDraft.Parameters[SiteArgs.Support]);
        Assert.Equal("8", siteDraft.Parameters[SiteArgs.Drop]);
        Assert.Equal("155", siteDraft.Parameters[SiteArgs.Material]);
        Assert.Equal("0", siteDraft.Parameters["terrain"]);

        // Blocked site preview displays summary/refusal AND blocks Apply()
        Assert.True(panel.Stage(siteDraft));
        uint previewId = session.Sent[^1].Id;
        var blockedData = new ShaperArgs()
            .Set(SiteArgs.ResultMode, 1)
            .Set(SiteArgs.ResultOk, 0)
            .Set(SiteArgs.ResultBlocked, 1)
            .Set(SiteArgs.ResultFootprint, "5,5,5")
            .Set(SiteArgs.ResultBill, "Wood Block ×20, Stone Block ×6")
            .Set(SiteArgs.ResultDeepest, 5)
            .Set(SiteArgs.ResultUnsupported, 2)
            .Set(SiteArgs.ResultUnsupportedNote, "2 columns exceed max drop 4")
            .Set(SiteArgs.ResultRefusalCode, "Depth")
            .Set(SiteArgs.ResultRefusal, "No support within a drop of 4.");
        session.Answer(previewId, ok: true, data: blockedData);
        panel.Tick();

        Assert.NotNull(panel.SitePreview);
        Assert.True(panel.SiteApplyBlocked);
        Assert.Contains("No support within a drop of 4.", panel.Message);
        Assert.False(panel.Apply());
        Assert.Single(session.Sent); // No Apply request sent!

        // Ready site preview shows mode + costs in confirmation label and allows Apply()
        Assert.True(panel.Stage(siteDraft));
        uint okId = session.Sent[^1].Id;
        var readyData = new ShaperArgs()
            .Set(SiteArgs.ResultMode, 1)
            .Set(SiteArgs.ResultOk, 1)
            .Set(SiteArgs.ResultBlocked, 0)
            .Set(SiteArgs.ResultFootprint, "5,5,5")
            .Set(SiteArgs.ResultBill, "Wood Block ×20, Stone Block ×6")
            .Set("cost.summary", "Wood Block ×20, Stone Block ×6")
            .Set("preview.token", "tok-site-1");
        session.Answer(okId, ok: true, data: readyData);
        panel.Tick();

        Assert.False(panel.SiteApplyBlocked);
        string confirmLabel = panel.SiteConfirmationLabel();
        Assert.Contains("Site fit", confirmLabel);
        Assert.Contains("Wood Block", confirmLabel);
        Assert.True(panel.Apply());
        Assert.Equal("tok-site-1", session.Sent[^1].Args.GetString("preview.token"));

        // Quick reset restores clean default site-fit settings
        panel.ResetSiteFit();
        var afterReset = panel.DraftFor(pasteVariant);
        Assert.Equal("1", afterReset.Parameters![SiteArgs.Site]);
        Assert.Equal("auto", afterReset.Parameters[SiteArgs.Clear]);
        Assert.Equal("perimeter", afterReset.Parameters[SiteArgs.Support]);
        Assert.Equal("1", afterReset.Parameters["terrain"]);
    }

    [Fact]
    public void Clipboard_turn_restages_active_site_paste_preview()
    {
        var session = new PanelSessionTests.Session();
        using var panel = new ShaperPanel(session);
        panel.SetGrid(0.5, default);
        panel.SetSiteFit(true);

        var copyJob = ShaperJobs.ById("copy")!;
        var pasteVariant = copyJob.Variants.First(v => v.Op == "paste");
        var draft = panel.DraftFor(pasteVariant);

        Assert.True(panel.Stage(draft));
        Assert.Single(session.Sent);
        session.Answer(session.Sent[0].Id, ok: true, data: new ShaperArgs()
            .Set(SiteArgs.ResultMode, 1)
            .Set(SiteArgs.ResultOk, 1)
            .Set(SiteArgs.ResultBlocked, 0)
            .Set("preview.token", "tok-1"));
        panel.Tick();

        Assert.True(panel.ClipboardTurned());
        Assert.Equal(2, session.Sent.Count);
        Assert.Equal("paste", session.Sent[1].Op);
        Assert.Equal("1", session.Sent[1].Args.Get(SiteArgs.Site));
        Assert.True(session.Sent[1].Flags.HasFlag(RequestFlags.Preview));
    }

    [Fact]
    public void Site_locale_keys_are_complete_used_and_aligned_in_english_and_korean()
    {
        string root = TuningTests.FindRoot();
        var uses = LocaleGuardTests.ScanSources(root);
        var globs = uses.Globs.Select(LocaleGuardTests.Glob).ToArray();
        var en = JsonLocale.Parse(File.ReadAllText(Path.Combine(root, "locales", "en.json")));
        var ko = JsonLocale.Parse(File.ReadAllText(Path.Combine(root, "locales", "ko.json")));

        var missingSiteKeys = uses.Keys.Where(k => k.StartsWith("site.", StringComparison.Ordinal) && !en.ContainsKey(k)).ToArray();
        Assert.Empty(missingSiteKeys);

        var unusedSiteKeys = en.Keys
            .Where(k => k.StartsWith("site.", StringComparison.Ordinal) && !uses.Keys.Contains(k) && !globs.Any(g => g.IsMatch(k)))
            .ToArray();
        Assert.Empty(unusedSiteKeys);

        var siteOp = new SiteOperation();
        Assert.Equal(siteOp.DisplayName, en.GetValueOrDefault("ops.site.name"));
        Assert.Equal(siteOp.Usage, en.GetValueOrDefault("ops.site.usage"));

        var enSite = en.Where(kv => kv.Key.StartsWith("site.", StringComparison.Ordinal) || kv.Key.StartsWith("ops.site.", StringComparison.Ordinal))
            .ToDictionary(kv => kv.Key, kv => kv.Value);
        var koSite = ko.Where(kv => kv.Key.StartsWith("site.", StringComparison.Ordinal) || kv.Key.StartsWith("ops.site.", StringComparison.Ordinal))
            .ToDictionary(kv => kv.Key, kv => kv.Value);
        Assert.Equal(enSite.Count, koSite.Count);
        Assert.Empty(LocaleGuardTests.PlaceholderFaults("ko", enSite, koSite));
    }
}
