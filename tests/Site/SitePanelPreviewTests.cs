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
        Assert.StartsWith("Cost: ", confirmLabel);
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
    public void A_copy_whose_ground_is_still_loading_is_fitted_as_soon_as_it_can_be()
    {
        // Lab, 12-22: a player who had just arrived stood still and read "isn't loaded" for good, six seconds too early.
        var session = new PanelSessionTests.Session();
        long now = 5_000;
        using var panel = new ShaperPanel(session) { Clock = () => now };
        panel.SetGrid(0.5, default);
        panel.SetSiteFit(true);
        void Pass(long ms) { for (long end = now + ms; now < end;) { now = Math.Min(end, now + 500); panel.Tick(); } }
        void Refuse(string code)
        {
            session.Answer(session.Sent[^1].Id, ok: true, data: new ShaperArgs().Set(SiteArgs.ResultMode, 1).Set(SiteArgs.ResultOk, 0)
                .Set(SiteArgs.ResultBlocked, 1).Set(SiteArgs.ResultRefusalCode, code).Set(SiteArgs.ResultRefusal, "Not yet."));
            panel.Tick();
        }
        var draft = panel.DraftFor(ShaperJobs.ById("copy")!.Variants.First(v => v.Op == "paste"));

        Assert.True(panel.Stage(draft));
        Refuse("Coverage");
        uint shown = panel.State.PreviewId;
        Assert.True(panel.SiteApplyBlocked);
        Pass(ShaperPanel.RenewRetryMs - 500);
        Assert.Single(session.Sent);
        Pass(1_000);
        Assert.Equal(2, session.Sent.Count);
        Assert.True(session.Sent[^1].Args.GetBool(ShaperPanel.AutoPreviewKey));
        Refuse("Coverage");
        Assert.Equal((shown, "Not yet."), (panel.State.PreviewId, panel.Message));

        // Enter says why, and asks at once; never twice at a time.
        Assert.False(panel.Apply());
        Assert.False(panel.Apply());
        Assert.Equal(3, session.Sent.Count);
        Assert.True(session.Sent[^1].Flags.HasFlag(RequestFlags.Preview));
        session.Answer(session.Sent[^1].Id, ok: true, data: new ShaperArgs().Set(SiteArgs.ResultMode, 1).Set(SiteArgs.ResultOk, 1)
            .Set(SiteArgs.ResultBlocked, 0).Set("preview.token", "loaded"));
        panel.Tick();
        Assert.False(panel.SiteApplyBlocked);
        Assert.NotEqual("Not yet.", panel.Message);
        Assert.False(panel.Apply()); // that Enter was for the picture before
        now += ShaperPanel.SeenMs;
        Assert.True(panel.Apply());
        Assert.Equal("loaded", session.Sent[^1].Args.GetString("preview.token"));
        session.Answer(session.Sent[^1].Id);
        panel.Tick();

        // Somebody who went away doesn't keep the server busy, and what waiting can't change isn't asked again.
        int sent = session.Sent.Count;
        Assert.True(panel.Stage(draft));
        Refuse("Coverage");
        for (int i = 0; i < 60; i++) { int before = session.Sent.Count; Pass(1_000); if (session.Sent.Count > before) Refuse("Coverage"); }
        Assert.Equal(sent + 1 + ShaperPanel.Renewals, session.Sent.Count);
        sent = session.Sent.Count;
        Assert.True(panel.Stage(draft));
        Refuse("Depth");
        Pass(60_000);
        Assert.False(panel.Apply());
        Assert.Equal(sent + 1, session.Sent.Count);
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

    [Fact]
    public void ResetSiteFit_gives_back_the_support_the_card_started_with_not_the_first_block_by_name()
    {
        using var panel = new ShaperPanel(new PanelSessionTests.Session());
        panel.SetMaterials([
            new MaterialChoice(143, "Adobe Block", "Blocks", new(101), new(140, 100, 60, 255)),
            new MaterialChoice(SiteArgs.DefaultSupportMaterial, "Stone Block", "Blocks", new(102), new(120, 120, 120, 255)),
        ]);
        var paste = ShaperJobs.ById("copy")!.Variants.First(v => v.Op == "paste");
        panel.SetSiteFit(true);
        string first = panel.DraftFor(paste).Parameters![SiteArgs.Material];
        panel.SetSiteSupportMaterial(143);
        panel.ResetSiteFit();
        Assert.Equal(first, panel.DraftFor(paste).Parameters![SiteArgs.Material]);
    }

    [Fact]
    public void ResetSiteFit_and_site_option_changes_drop_stale_and_blocked_staged_previews()
    {
        var session = new PanelSessionTests.Session();
        using var panel = new ShaperPanel(session);
        panel.SetGrid(0.5, default);
        panel.SetMaterials([
            new MaterialChoice(2, "Dirt", "Terrain", new(100), new(100, 80, 50, 255)),
            new MaterialChoice(143, "Wood Block", "Blocks", new(101), new(140, 100, 60, 255)),
        ]);

        var copyJob = ShaperJobs.ById("copy")!;
        var pasteVariant = copyJob.Variants.First(v => v.Op == "paste");
        panel.SetSiteFit(true);
        var siteDraft = panel.DraftFor(pasteVariant);

        // Stage a blocked site preview (without arming a tool, e.g., Ctrl+V or direct Stage).
        Assert.True(panel.Stage(siteDraft));
        uint blockedId = session.Sent[^1].Id;
        session.Answer(blockedId, ok: true, data: new ShaperArgs()
            .Set(SiteArgs.ResultMode, 1)
            .Set(SiteArgs.ResultOk, 0)
            .Set(SiteArgs.ResultBlocked, 1)
            .Set(SiteArgs.ResultRefusalCode, "Depth")
            .Set(SiteArgs.ResultRefusal, "No support within a drop of 4."));
        panel.Tick();
        Assert.True(panel.SiteApplyBlocked);
        Assert.False(panel.Apply());

        // ResetSiteFit must Drop() the staged preview so Apply() cannot fire the old previously-blocked draft!
        panel.ResetSiteFit();
        Assert.False(panel.HasPreview);
        Assert.Null(panel.SitePreview);
        Assert.False(panel.Apply());
        Assert.Single(session.Sent);
        // ResetSiteFit should prefer a building block material (143) over Dirt (2).
        Assert.Equal("143", panel.DraftFor(pasteVariant).Parameters![SiteArgs.Material]);

        // Stage a ready site preview, then change max drop -> must drop the stale staged preview!
        Assert.True(panel.Stage(panel.DraftFor(pasteVariant)));
        uint okId = session.Sent[^1].Id;
        session.Answer(okId, ok: true, data: new ShaperArgs()
            .Set(SiteArgs.ResultMode, 1)
            .Set(SiteArgs.ResultOk, 1)
            .Set(SiteArgs.ResultBlocked, 0)
            .Set("preview.token", "tok-before-change"));
        panel.Tick();
        Assert.True(panel.HasPreview);

        panel.SetSiteMaxDrop(12);
        Assert.False(panel.HasPreview);
        Assert.Null(panel.SitePreview);
        Assert.False(panel.Apply());
        Assert.Equal(2, session.Sent.Count);
    }

    [Fact]
    public void SetGrid_updates_active_site_preview_grid_coordinates()
    {
        var session = new PanelSessionTests.Session();
        using var panel = new ShaperPanel(session);
        // Simulate receiving a site preview BEFORE catalog SetGrid arrives (cellSize=0 initially).
        var copyJob = ShaperJobs.ById("copy")!;
        var pasteVariant = copyJob.Variants.First(v => v.Op == "paste");
        panel.SetSiteFit(true);

        Assert.True(panel.Stage(panel.DraftFor(pasteVariant)));
        session.Answer(session.Sent[^1].Id, ok: true, data: new ShaperArgs()
            .Set(SiteArgs.ResultMode, 1)
            .Set(SiteArgs.ResultOk, 1)
            .Set(SiteArgs.ResultBlocked, 0)
            .Set(SiteArgs.ResultMarkers, "A:10,20,30"));
        panel.Tick();

        Assert.NotNull(panel.SitePreview);
        Assert.Equal(default, panel.SitePreview!.Origin);

        // Catalog reply delivers real world grid -> active SitePreview updates immediately!
        panel.SetGrid(1.0, new WorldPosition(100, 200, 300));
        Assert.Equal(1.0, panel.SitePreview!.CellSize);
        Assert.Equal(new WorldPosition(100, 200, 300), panel.SitePreview.Origin);

        var sink = new RecordingDrawSink();
        SitePreviewOverlay.Draw(sink, panel.SitePreview);
        var addMarker = Assert.Single(sink.Markers);
        Assert.Equal(110.5, addMarker.At.X, 4);
        Assert.Equal(220.5, addMarker.At.Y, 4);
        Assert.Equal(330.5, addMarker.At.Z, 4);
    }
}
