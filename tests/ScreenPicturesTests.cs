using System.IO.Compression;
using System.Net;
using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Kiln;
using Kiln.TestKit;
using KilnShaper.Chests;
using KilnShaper.Client;
using KilnShaper.Core.Schematics;
using KilnShaper.Panel;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Site;
using KilnShaper.Server;
using KilnShaper.Share;
using KilnShaper.Zones;
using KilnShaper.Tests.ScreenPictures;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>Opt-in pictures of Shaper's whole screen, drawn by the real code: a real <see cref="ShaperClient"/> and
/// <see cref="ShaperPanel"/> draw through Kiln 33.7's own UI and render code (tests/screens/build-shim.sh) into memory, and the
/// real request pipeline answers them over the tests' pretend world. No game, no server, no network. What is not the game's: the
/// fonts (a free serif narrowed to the game's text widths), Kiln's art (grey stand-ins), the materials, props and their pictures (made up here), the landscape, and
/// the game's own HUD, which isn't drawn. Use tests/screens/pictures.sh; never commit the output.</summary>
public sealed class ScreenPicturesTests
{
    private static string? Var(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : null;

    [Fact]
    public void Draw_the_screens_when_requested()
    {
        if (Var("SHAPER_SCREEN_PICTURES") is not { } output || Var("SHAPER_SCREEN_LIB") is not { } library) return;
        Directory.CreateDirectory(output);
        var size = (Var("SHAPER_SCREEN_SIZE") ?? "1920x1080").Split('x').Select(int.Parse).ToArray();
        float text = float.Parse(Var("SHAPER_SCREEN_TEXT") ?? "100", System.Globalization.CultureInfo.InvariantCulture) / 100;
        var only = Var("SHAPER_SCREEN_SCENES")?.Split(',');
        // Every scene in Korean, at both sizes. The English run keeps its own few Korean scenes.
        bool korean = Var("SHAPER_SCREEN_LANGUAGE") == "ko";
        // The gallery is on the web: nothing here may reach it.
        HttpClient.DefaultProxy = new WebProxy("http://127.0.0.1:9");
        ScreenLibrary.Open(library, size[0], size[1]);
        ScreenLibrary.UiType("PlayerLook").GetField("PathOverride", ScreenLibrary.Any)!.SetValue(null, Look(output, text));
        using var stage = new ScreenStage(output, (size[1] == 1080 && text == 1 ? "" : $"-{size[1]}p-{text * 100:0}") + (korean ? "-ko" : ""), korean);
        // "-clicked": a scene that clicks on the card, where the English words stand at 1920 × 1080.
        foreach (var (name, scene) in Scenes(starredOnly: size[1] != 1080 && !korean).Where(s => !korean || !s.Name.EndsWith("-korean", StringComparison.Ordinal) && !s.Name.EndsWith("-clicked", StringComparison.Ordinal) && !s.Name.StartsWith("99", StringComparison.Ordinal)))
            if (only is null || only.Any(o => name.StartsWith(o, StringComparison.Ordinal))) stage.Play(name, scene);
        stage.Finish();
        Assert.Empty(stage.Broken);
    }

    // Kiln's own Text size, as the player sets it in Kiln's settings (Shaper follows it: "Same as Kiln")
    private static string Look(string output, float text)
    {
        string path = Path.Combine(Path.GetTempPath(), $"shaper-screens-{Environment.ProcessId}.json");
        File.WriteAllText(path, "{ \"ui\": { \"text_scale\": " + text.ToString(System.Globalization.CultureInfo.InvariantCulture) + " } }");
        return path;
    }

    /// <summary>The block grid of a big area from its middle, from outside a corner and from 15 m up, in Shaper mode and out of it: it must
    /// not melt into a sheet far away.</summary>
    private static IEnumerable<(string, bool, Action<ScreenStage>)> BigGrids() =>
        from view in new[] { "middle", "corner", "above" }
        from hand in new[] { false, true }
        select ($"17h-area-grid-big-{view}{(hand ? "-hand" : "")}", false, (Action<ScreenStage>)(s =>
        {
            s.ModeOn(); s.MarkBig(161, 20); s.Do(p => p.SetBlockGrid(true));
            if (hand) s.ModeOff();
            s.Calm(); s.Stand(view, 161);
        }));

    private static IEnumerable<(string Name, Action<ScreenStage> Scene)> Scenes(bool starredOnly)
    {
        (string Name, bool Starred, Action<ScreenStage> Scene)[] all =
        [
            ("01-mode-on", true, s => s.ModeOn()),
            ("02-one-corner", false, s => { s.ModeOn(); s.LookAt(ScreenStage.CornerA); s.Click(ShaperInput.Left); s.LookAt(new(2.5f, 20, 14)); }),
            ("03-ring-fill", true, s => { s.ModeOn(); s.MarkArea(); s.Calm(); s.HoldTab(); s.PointAtSection(0); s.OpenGroup(); }),
            ("03b-ring-section", false, s => { s.ModeOn(); s.MarkArea(); s.Calm(); s.HoldTab(); s.PointAtSection(0); }),
            ("03c-ring-tool", true, s => { s.ModeOn(); s.MarkArea(); s.Calm(); s.HoldTab(); s.PointAtSection(0); s.OpenGroup(); s.PointAtTool(0, 0, "fill.objects"); }),
            ("04-fill-card", true, s => { s.ModeOn(); s.MarkArea(); s.Calm(); s.Open("fill"); }),
            ("05-material-picker", true, s => { s.ModeOn(); s.MarkArea(); s.Calm(); s.Open("fill"); s.Run(600); s.OpenPicker(); }),
            ("06-ball-in-hand", true, s => { s.ModeOn(); s.Calm(); s.Pick("shapes", "shapes.sphere"); }),
            ("07-ball-ready", true, s => { s.ModeOn(); s.Calm(); s.Pick("shapes", "shapes.sphere"); s.Run(600); s.Click(ShaperInput.Left); }),
            ("08-shapes-ball", true, s => { s.ModeOn(); s.Calm(); s.Open("shapes"); s.Tile("shapes", "shapes.sphere"); }),
            ("09-shapes-wedge", false, s => { s.ModeOn(); s.Calm(); s.Open("shapes"); s.Tile("shapes", "shapes.wedge"); }),
            ("10-ground-raise", true, s => { s.ModeOn(); s.Calm(); s.Open("ground"); s.Tile("ground", "ground.add"); }),
            ("11-brushing", false, s => { s.ModeOn(); s.Calm(); s.Pick("ground", "ground.add"); s.Run(600); s.Hold(ShaperInput.Left); s.Run(900); }),
            ("12-copy-empty", true, s => { s.ModeOn(); s.MarkArea(); s.Calm(); s.Open("copy"); }),
            ("13-copy-held", true, s => { s.ModeOn(); s.MarkArea(); s.House(); s.Copy(); s.Calm(); s.Open("copy"); s.Tile("copy", "copy.paste"); }),
            ("13b-copy-fit", true, s => { s.ModeOn(); s.MarkArea(); s.House(); s.Copy(); s.Calm(); s.Open("copy"); s.Tile("copy", "copy.paste"); s.Do(p => p.SetSiteFit(true)); }),
            ("13c-copy-fit-ready", true, s => { s.ModeOn(); s.MarkArea(); s.House(); s.Copy(); s.Calm(); s.Open("copy"); s.Tile("copy", "copy.paste"); s.Do(p => p.SetSiteFit(true)); s.Run(300); s.FitPreview(); }),
            ("13d-copy-fit-options", true, s => { s.ModeOn(); s.MarkArea(); s.House(); s.Copy(); s.Calm(); s.Open("copy"); s.Tile("copy", "copy.paste"); s.Do(p => { p.SetSiteFit(true); p.SetSiteSupportMaterial(139); p.ToggleMoreOptions(); }); }),
            ("13e-copy-50m-held", false, s => { s.ModeOn(); s.Copy50m(); s.Calm(); s.Pick("copy", "copy.paste"); s.LookFrom(new(-58, 72, -58), new(0, 34, 25), new(.25, 20.25, .25)); }),
            ("13f-copy-50m-set-down", false, s => { s.ModeOn(); s.Copy50m(); s.Calm(); s.Pick("copy", "copy.paste"); s.LookFrom(new(-58, 72, -58), new(0, 34, 25), new(.25, 20.25, .25)); s.Click(ShaperInput.Left); s.Run(800); }),
            ("13g-copy-small-held", false, s => { s.ModeOn(); s.MarkArea(); s.House(); s.Copy(); s.Run(300); s.ClearArea(); s.Calm(); s.Pick("copy", "copy.paste"); s.LookAt(new(1.3f, 21.3f, 13)); }),
            ("13h-copy-lineup-beside", false, s => { s.ModeOn(); s.PlaceFirstHouse(); s.LookFrom(new(-4.5f, 29, 1.5f), new(4.5f, 20.3f, 13.5f), new(5.25, 20.25, 13.25)); }),
            ("13i-copy-lineup-top", false, s => { s.ModeOn(); s.PlaceFirstHouse(); s.LookFrom(new(-6, 30, 2.5f), new(1.5f, 21.6f, 13.5f), new(1.5, 21.5, 13.5)); }),
            // As a player sees them: 1.7 m over the ground, beside and inside pieces of 50 m.
            ("13j-lineup-50m-outside", false, s => { s.ModeOn(); s.PlaceFirst50m(); s.LookFrom(new(20, 21.7f, -22), new(34, 27, 10), new(38.25, 20.25, 14.25)); }),
            ("13k-lineup-50m-inside", false, s => { s.ModeOn(); s.PlaceFirst50m(); s.LookFrom(new(12, 21.7f, 18), new(30, 21.5f, 24), new(31.25, 20.25, 24.25)); }),
            ("13l-lineup-50m-at-side", false, s => { s.ModeOn(); s.PlaceFirst50m(); s.LookFrom(new(24, 21.7f, 12), new(27.5f, 21.2f, 26), new(28.25, 20.25, 29.25)); }),
            ("13m-lineup-50m-top-inside", false, s => { s.ModeOn(); s.PlaceFirst50m(); s.LookFrom(new(-10, 21.7f, 8), new(-4, 21.2f, 22), new(-2.75, 20.25, 26.25)); }),
            ("13n-lineup-50m-top-outside", false, s => { s.ModeOn(); s.PlaceFirst50m(); s.LookFrom(new(-20, 21.7f, -45), new(0, 48, 20), new(.25, 27.25, 20.75)); }),
            ("13o-lineup-50m-set-down", false, s => { s.ModeOn(); s.PlaceFirst50m(); s.LookFrom(new(20, 21.7f, -22), new(34, 27, 10), new(38.25, 20.25, 14.25)); s.Click(ShaperInput.Left); s.Run(1200); }),
            ("13p-lineup-50m-set-down-inside", false, s => { s.ModeOn(); s.PlaceFirst50m(); s.LookFrom(new(12, 21.7f, 18), new(30, 21.5f, 24), new(31.25, 20.25, 24.25)); s.Click(ShaperInput.Left); s.Run(1200); }),
            ("13q-lineup-50m-second-placed", false, s => { s.ModeOn(); s.PlaceFirst50m(); s.PlaceWithTwoClicks(new(20, 21.7f, -22), new(34, 27, 10), new(38.25, 20.25, 14.25)); s.LookFrom(new(-58, 72, -58), new(20, 34, 25), new(60.25, 20.25, -30.25)); }),
            ("14-blueprints-empty", true, s => { s.ModeOn(); s.Calm(); s.Open("blueprints"); }),
            ("15-blueprints-six", true, s => { s.SaveBlueprints(); s.ModeOn(); s.Calm(); s.Open("blueprints"); }),
            ("15b-blueprint-stopped", true, s => { s.SaveBlueprints(); s.ModeOn(); s.Calm(); s.Open("blueprints"); s.BlueprintStopped(); }),
            ("15c-blueprint-stopped-korean", true, s => { s.Korean(); s.SaveBlueprints(); s.ModeOn(); s.Calm(); s.Open("blueprints"); s.BlueprintStopped(); }),
            ("15d-blueprint-delete", true, s => { s.SaveBlueprints(); s.ModeOn(); s.Calm(); s.Open("blueprints"); s.AskToDelete(); }),
            ("15e-blueprint-delete-korean", true, s => { s.Korean(); s.SaveBlueprints(); s.ModeOn(); s.Calm(); s.Open("blueprints"); s.AskToDelete(); }),
            ("15f-blueprint-stopped-delete", true, s => { s.SaveBlueprints(); s.ModeOn(); s.Calm(); s.Open("blueprints"); s.BlueprintStopped(); s.AskToDelete(); }),
            // "Put it on the marked corner": beside Place it for a blueprint of this PC, your server copy and the server library; on the
            // Paste page; and what stands in the world after it.
            ("15g-blueprint-on-mark", true, s => { s.SaveBlueprints(); s.ModeOn(); s.MarkArea(); s.Calm(); s.Open("blueprints"); }),
            ("15h-blueprint-on-mark-copy", true, s => { s.ModeOn(); s.MarkArea(); s.Calm(); s.Open("blueprints"); s.Run(900); s.ServerBlueprint(library: false); }),
            ("15i-blueprint-on-mark-library", true, s => { s.ModeOn(); s.MarkArea(); s.Calm(); s.Open("blueprints"); s.Run(900); s.ServerBlueprint(library: true); }),
            ("15j-blueprint-on-mark-set-down", true, s => { s.SaveBlueprints(); s.ModeOn(); s.MarkArea(); s.Calm(); s.Open("blueprints"); s.Run(600); s.BlueprintOnMark(); }),
            ("13r-copy-on-mark-nothing", true, s => { s.ModeOn(); s.MarkArea(); s.House(); s.Copy(); s.Run(300); s.ClearArea(); s.Calm(); s.Open("copy"); s.Tile("copy", "copy.paste"); }),
            ("13s-copy-on-mark-set-down", true, s => { s.ModeOn(); s.MarkArea(); s.House(); s.Copy(); s.Calm(); s.Open("copy"); s.Tile("copy", "copy.paste"); s.Run(300); s.Do(p => p.PasteOnMark()); s.Run(1500); }),
            ("16-props", true, s => { s.ModeOn(); s.Calm(); s.Open("props"); }),
            ("16b-props-position", true, s => { s.ModeOn(); s.Calm(); s.Open("props"); s.Run(300); s.SetTab(ShaperTabs.Props, "page", 1); }),
            ("16c-props-move", true, s => { s.ModeOn(); s.Calm(); s.Open("props"); s.Run(300); s.SetTab(ShaperTabs.Props, "page", 2); }),
            ("16d-props-hammer", true, s => { s.ModeOn(); s.Calm(); s.Open("props"); s.Run(300); s.SetTab(ShaperTabs.Props, "page", 3); }),
            ("16e-props-stopped", true, s => { s.ModeOn(); s.PropInHand(); s.Calm(); s.Open("props"); s.Run(300); s.ZoneStops(); }),
            ("16f-props-stopped-position", true, s => { s.ModeOn(); s.PropInHand(); s.Calm(); s.Open("props"); s.Run(300); s.SetTab(ShaperTabs.Props, "page", 1); s.ZoneStops(); }),
            ("16g-props-stopped-move", true, s => { s.ModeOn(); s.MarkArea(); s.Calm(); s.Open("props"); s.Run(300); s.SetTab(ShaperTabs.Props, "page", 2); s.ZoneStops("prop-move"); }),
            ("16h-props-stopped-korean", true, s => { s.Korean(); s.ModeOn(); s.PropInHand(); s.Calm(); s.Open("props"); s.Run(300); s.ZoneStops(); }),
            ("16i-props-stopped-move-korean", true, s => { s.Korean(); s.ModeOn(); s.MarkArea(); s.Calm(); s.Open("props"); s.Run(300); s.SetTab(ShaperTabs.Props, "page", 2); s.ZoneStops("prop-move"); }),
            ("16j-remove-stopped", true, s => { s.ModeOn(); s.MarkArea(); s.ZoneOver("prop-delete"); s.Calm(); s.Open("fill"); s.Tile("fill", "fill.objects"); }),
            ("16k-props-remove-after-preview-clicked", false, s => { s.ModeOn(); s.MarkArea(); s.PropInHand(); s.Calm(); s.Open("props"); s.Run(300); s.ToRemove(); s.ToChoose(); s.PropPreviewed(); s.BackToRemove(); }),
            ("16l-props-choose-after-removal-clicked", false, s => { s.ModeOn(); s.MarkArea(); s.PropInHand(); s.Calm(); s.Open("props"); s.Run(300); s.ToRemove(); s.RemovalPreviewed(); s.ToChoose(); }),
            ("16m-props-opened-with-preview-clicked", false, s => { s.ModeOn(); s.MarkArea(); s.PropInHand(); s.Calm(); s.Open("props"); s.Run(300); s.ToRemove(); s.InWorld(s.PropPreview); s.PropShown(); }),
            // 1.13.0: an invisible wall or floor in the hand has its two sizes on the card
            ("16o-props-wall", true, s => { s.ModeOn(); s.PieceInHand(floor: false); s.Calm(); s.Open("props"); }),
            ("16p-props-floor-position", true, s => { s.ModeOn(); s.PieceInHand(floor: true); s.Calm(); s.Open("props"); s.Run(300); s.SetTab(ShaperTabs.Props, "page", 1); }),
            ("16q-props-floor-stopped", true, s => { s.ModeOn(); s.PieceInHand(floor: true); s.Calm(); s.Open("props"); s.Run(300); s.ZoneStops(); }),
            ("16r-props-wall-stopped-korean", true, s => { s.Korean(); s.ModeOn(); s.PieceInHand(floor: false); s.Calm(); s.Open("props"); s.Run(300); s.ZoneStops(); }),
            ("16s-props-wall-held-position", true, s => { s.ModeOn(); s.PieceHeld(); s.Calm(); s.Open("props"); s.Run(300); s.SetTab(ShaperTabs.Props, "page", 1); }),
            ("16t-props-wall-held-change", true, s => { s.ModeOn(); s.PieceHeld(); s.Calm(); s.Open("props"); s.Run(300); s.SetTab(ShaperTabs.Props, "page", 2); }),
            ("16u-props-wall-held-change-korean", true, s => { s.Korean(); s.ModeOn(); s.PieceHeld(); s.Calm(); s.Open("props"); s.Run(300); s.SetTab(ShaperTabs.Props, "page", 2); }),
            ("16v-props-wall-held-choose", true, s => { s.ModeOn(); s.PieceHeld(); s.Calm(); s.Open("props"); }),
            ("16w-props-wall-in-hand", false, s => { s.ModeOn(); s.PieceInHand(floor: false); s.Calm(); }),
            ("16x-props-floor-stopped-position", true, s => { s.ModeOn(); s.PieceInHand(floor: true); s.Calm(); s.Open("props"); s.Run(300); s.SetTab(ShaperTabs.Props, "page", 1); s.ZoneStops(); }),
            ("16y-props-wall-held-stopped-position", true, s => { s.ModeOn(); s.PieceHeld(); s.Calm(); s.Open("props"); s.Run(300); s.SetTab(ShaperTabs.Props, "page", 1); s.ZoneStops(); }),
            ("16z-props-wall-held-stopped-choose-korean", true, s => { s.Korean(); s.ModeOn(); s.PieceHeld(); s.Calm(); s.Open("props"); s.Run(300); s.ZoneStops(); }),
            // any other prop held on the same page, which has the most rows: moved, copied, at a size of its own, after a refusal
            ("16za-props-held-position", true, s => { s.ModeOn(); s.PropHeld(copy: false); s.Calm(); s.Open("props"); s.Run(300); s.SetTab(ShaperTabs.Props, "page", 1); }),
            ("16zb-props-held-copy-position", true, s => { s.ModeOn(); s.PropHeld(copy: true); s.Calm(); s.Open("props"); s.Run(300); s.SetTab(ShaperTabs.Props, "page", 1); }),
            ("16zc-props-held-copy-sized-position", true, s => { s.ModeOn(); s.PropHeld(copy: true, size: 1.5f); s.Calm(); s.Open("props"); s.Run(300); s.SetTab(ShaperTabs.Props, "page", 1); }),
            ("16zd-props-held-copy-sized-stopped-position", true, s => { s.ModeOn(); s.PropHeld(copy: true, size: 1.5f); s.Calm(); s.Open("props"); s.Run(300); s.SetTab(ShaperTabs.Props, "page", 1); s.ZoneStops(); }),
            ("16ze-props-held-copy-sized-position-korean", true, s => { s.Korean(); s.ModeOn(); s.PropHeld(copy: true, size: 1.5f); s.Calm(); s.Open("props"); s.Run(300); s.SetTab(ShaperTabs.Props, "page", 1); }),
            ("16zf-props-held-change", true, s => { s.ModeOn(); s.PropHeld(copy: false); s.Calm(); s.Open("props"); s.Run(300); s.SetTab(ShaperTabs.Props, "page", 2); }),
            ("16zg-props-wall-held-copy-position", true, s => { s.ModeOn(); s.PieceHeld(copy: true); s.Calm(); s.Open("props"); s.Run(300); s.SetTab(ShaperTabs.Props, "page", 1); }),
            ("16zh-props-floor-korean", true, s => { s.Korean(); s.ModeOn(); s.PieceInHand(floor: true); s.Calm(); s.Open("props"); }),
            // one that holds water, with its name over the world
            ("16zi-props-wall-water", true, s => { s.ModeOn(); s.PieceInHand(floor: false, water: true); s.Calm(); s.Open("props"); }),
            ("16zj-props-floor-water-korean", true, s => { s.Korean(); s.ModeOn(); s.PieceInHand(floor: true, water: true); s.Calm(); s.Open("props"); s.Run(300); s.SetTab(ShaperTabs.Props, "page", 1); }),
            ("16zk-props-wall-water-in-hand", false, s => { s.ModeOn(); s.PieceInHand(floor: false, water: true); s.Calm(); }),
            // what is in the hand along a marked Curve or Outline: a whole row, one at a time, nothing marked, and the fullest page
            ("16zl-props-line-wall", true, s => { s.ModeOn(); s.MarkCurve(); s.PieceInHand(floor: false); s.AlongLine(whole: true); s.Calm(); s.Open("props"); s.Run(300); s.SetTab(ShaperTabs.Props, "page", 1); }),
            ("16zm-props-line-wall-straight", true, s => { s.ModeOn(); s.MarkCurve(); s.PieceInHand(floor: false); s.AlongLine(whole: true, straight: true); s.Calm(); s.Open("props"); s.Run(300); s.SetTab(ShaperTabs.Props, "page", 1); }),
            ("16zn-props-line-outline", true, s => { s.ModeOn(); s.MarkOutline(); s.PieceInHand(floor: false); s.AlongLine(whole: true); s.Calm(); s.Open("props"); s.Run(300); s.SetTab(ShaperTabs.Props, "page", 1); }),
            ("16zo-props-line-wall-in-world", false, s => { s.ModeOn(); s.MarkCurve(); s.PieceInHand(floor: false); s.AlongLine(whole: true); s.Calm(); s.PropsInWorld(); }),
            ("16zp-props-line-outline-in-world", false, s => { s.ModeOn(); s.MarkOutline(); s.PieceInHand(floor: false); s.AlongLine(whole: true); s.Calm(); s.PropsInWorld(); }),
            ("16zq-props-line-floor-one-in-world", false, s => { s.ModeOn(); s.MarkCurve(); s.PieceInHand(floor: true); s.AlongLine(whole: false); s.Calm(); s.PropsInWorld(new(1.5, 20, 12)); }),
            ("16zv-props-line-wall-straight-in-world", false, s => { s.ModeOn(); s.MarkCurve(); s.PieceInHand(floor: false); s.AlongLine(whole: true, straight: true); s.Calm(); s.PropsInWorld(); }),
            // the strip's words for a row, and with no line marked
            ("16zw-props-line-wall-in-world-korean", true, s => { s.Korean(); s.ModeOn(); s.MarkCurve(); s.PieceInHand(floor: false); s.AlongLine(whole: true); s.Calm(); s.PropsInWorld(); }),
            ("16zx-props-line-none-in-world", true, s => { s.ModeOn(); s.PieceInHand(floor: false); s.AlongLine(whole: true); s.Calm(); s.PropsInWorld(); }),
            ("16zr-props-line-nothing-marked", true, s => { s.ModeOn(); s.PieceInHand(floor: false); s.AlongLine(whole: true); s.Calm(); s.Open("props"); s.Run(300); s.SetTab(ShaperTabs.Props, "page", 1); }),
            ("16zs-props-line-held-water-stopped", true, s => { s.ModeOn(); s.MarkCurve(); s.PieceHeld(); s.AlongLine(whole: false, water: true); s.Calm(); s.Open("props"); s.Run(300); s.SetTab(ShaperTabs.Props, "page", 1); s.ZoneStops(); }),
            ("16zt-props-line-held-water-stopped-korean", true, s => { s.Korean(); s.ModeOn(); s.MarkCurve(); s.PieceHeld(); s.AlongLine(whole: false, water: true); s.Calm(); s.Open("props"); s.Run(300); s.SetTab(ShaperTabs.Props, "page", 1); s.ZoneStops(); }),
            ("16zu-props-line-wall-stopped-korean", true, s => { s.Korean(); s.ModeOn(); s.MarkCurve(); s.PieceInHand(floor: false, water: true); s.AlongLine(whole: true); s.Calm(); s.Open("props"); s.Run(300); s.SetTab(ShaperTabs.Props, "page", 1); s.ZoneStops(); }),
            ("16n-props-opened-when-stopped-clicked", false, s => { s.ModeOn(); s.MarkArea(); s.PropInHand(); s.Calm(); s.Open("props"); s.Run(300); s.ToRemove(); s.InWorld(() => s.ZoneStops()); s.PropStopped(); }),
            ("17-area-box", true, s => { s.ModeOn(); s.MarkArea(); s.Calm(); s.Open("area"); }),
            ("17b-area-grid-card", true, s => { s.ModeOn(); s.MarkArea(); s.Do(p => p.SetBlockGrid(true)); s.Calm(); s.Open("area"); }),
            ("17c-area-grid-mode", false, s => { s.ModeOn(); s.MarkOddArea(); s.Do(p => p.SetBlockGrid(true)); s.Calm(); }),
            ("17d-area-grid-hand", false, s => { s.ModeOn(); s.MarkOddArea(); s.Do(p => p.SetBlockGrid(true)); s.ModeOff(); s.Calm(); }),
            ("17e-area-grid-marking", false, s => { s.ModeOn(); s.Do(p => p.SetBlockGrid(true)); s.Calm(); s.LookAt(ScreenStage.CornerA); s.Click(ShaperInput.Left); s.LookAt(new(4.5f, 20, 15.5f)); }),
            ("17f-area-grid-plan", false, s => { s.ModeOn(); s.MarkOddArea(); s.Do(p => p.SetBlockGrid(true)); s.Calm(); s.PlanOverlay(); }),
            ("17g-area-grid-empty", true, s => { s.ModeOn(); s.Calm(); s.Open("area"); }),
            // the line where the ground meets the marked area, and the card's word on an area that holds nothing
            ("40-ground-stands", true, s => { s.ModeOn(); s.MarkCells(new(-4, 40, 22), new(10, 47, 31)); s.Calm(); s.Open("area"); }),
            ("40b-ground-cut", true, s => { s.Mound(); s.ModeOn(); s.MarkCells(new(-4, 38, 20), new(11, 47, 33)); s.Calm(); }),
            ("40c-ground-cut-card", true, s => { s.Mound(); s.ModeOn(); s.MarkCells(new(-4, 38, 20), new(11, 47, 33)); s.Calm(); s.Open("area"); }),
            ("40d-ground-hangs", false, s => { s.ModeOn(); s.MarkCells(new(-4, 43, 22), new(10, 50, 31)); s.Calm(); s.Open("area"); }),
            ("40e-empty-replace", true, s => { s.ModeOn(); s.MarkCells(new(-4, 40, 22), new(10, 47, 31)); s.Calm(); s.Open("fill"); s.Tile("fill", "fill.replace"); s.Do(p => p.SetFromMaterial(10)); }),
            // the ground right under the area is what Replace was asked to change: the answer says so, and how to lower the area
            ("40h-under-replace", true, s => { s.ModeOn(); s.MarkCells(new(-4, 40, 22), new(10, 47, 31)); s.Calm(); s.Open("fill"); s.Tile("fill", "fill.replace"); s.Do(p => p.SetFromMaterial(3)); }),
            ("40f-empty-clear", true, s => { s.ModeOn(); s.MarkCells(new(-4, 40, 22), new(10, 47, 31)); s.Calm(); s.Open("fill"); s.Tile("fill", "fill.excavate"); }),
            ("40g-empty-smooth", true, s => { s.ModeOn(); s.MarkCells(new(-4, 40, 22), new(10, 47, 31)); s.Calm(); s.Open("ground"); s.Tile("ground", "ground.area.smooth"); }),
            ("40i-goo-replace", true, s => { s.ModeOn(); s.MarkCells(new(-4, 40, 22), new(10, 47, 31)); s.Calm(); s.Open("fill"); s.Tile("fill", "fill.replace"); s.Do(p => p.ApplyTerrainSample(new(16, Tools.GroundNames.Get(16), "Ground", default, default))); }),
            ("40j-goo-hand", true, s => { s.ModeOn(); s.Calm(); s.Pick("ground", "ground.paint"); s.Do(p => p.ApplyTerrainSample(new(34, Tools.GroundNames.Get(34), "Ground", default, default))); }),
            ("40k-goo-side-swap", true, s => { s.ModeOn(); s.Calm(); s.Pick("ground", "ground.replace"); s.Do(p => { p.ApplyTerrainSample(new(49, Tools.GroundNames.Get(49), "Ground", default, default)); p.SetMaterial(7); }); }),
            .. BigGrids(),
            ("18-area-curve", true, s => { s.ModeOn(); s.Pick("area", "area.curve"); s.Run(600); s.CurvePoints(); s.Calm(); s.Open("area"); }),
            ("19-history", true, s => { s.Edits(); s.ModeOn(); s.Calm(); s.Open("history"); }),
            ("19c-history-stopped", true, s => { s.Edits(); s.Stopped("undo"); s.ModeOn(); s.Calm(); s.Open("history"); s.Run(600); s.Do(p => p.StepHistory("undo")); }),
            ("19d-history-stopped-korean", true, s => { s.Korean(); s.Edits(); s.Stopped("undo"); s.ModeOn(); s.Calm(); s.Open("history"); s.Run(600); s.Do(p => p.StepHistory("undo")); }),
            ("20-settings", true, s => { s.ModeOn(); s.Calm(); s.Open("settings"); }),
            ("21-refusal", false, s => { s.Altar(); s.ModeOn(); s.MarkArea(); s.Calm(); s.Open("fill"); s.Run(600); s.Build(); }),
            ("21b-refusal-no-card", true, s => { s.Altar(); s.ModeOn(); s.Calm(); s.Pick("shapes", "shapes.sphere"); s.LookAt(new(.5f, 20, 12.5f)); s.Run(600); s.Click(ShaperInput.Left); s.Run(600); s.Click(ShaperInput.Left); }),
            ("20b-settings-kept", true, s => { s.ModeOn(); s.Calm(); s.Open("settings"); s.Set("settingsPage", 2); s.Refuse("release", RefusalCode.Protected, MadeUp.Text("errors.protected.in_the_way_admin_typed", MadeUp.Text("errors.protected.zone", "Town"))); s.Do(p => p.PreviewRelease(2)); }),
            ("20c-settings-saving", true, s => { s.ModeOn(); s.Calm(); s.Open("settings"); s.Set("settingsPage", 1); }),
            ("22-chests", true, s => { s.ModeOn(); s.Calm(); s.Open("chests"); }),
            ("22b-chests-loot", true, s => { s.ModeOn(); s.Calm(); s.Open("chests"); s.Run(300); s.SetTab(ShaperTabs.Chests, "page", 1); }),
            ("22c-chests-lock", true, s => { s.ModeOn(); s.Calm(); s.Open("chests"); s.Run(300); s.SetTab(ShaperTabs.Chests, "page", 2); }),
            ("22d-chests-saved", true, s => { s.ModeOn(); s.Calm(); s.Open("chests"); s.Run(300); s.SetTab(ShaperTabs.Chests, "page", 3); }),
            ("23-zones", true, s => { s.ModeOn(); s.MarkArea(); s.Calm(); s.Open("zones"); }),
            ("23b-zones-world", true, s => { s.ModeOn(); s.Calm(); s.Open("zones"); s.Run(300); s.SetTab(ShaperTabs.Zones, "page", 1); }),
            ("23c-zones-altars", true, s => { s.ModeOn(); s.Calm(); s.Open("zones"); s.Run(300); s.SetTab(ShaperTabs.Zones, "page", 2); }),
            ("24-tuning", true, s => { s.ModeOn(); s.Calm(); s.Open("tuning"); }),
            ("25-save-blueprint", true, s => { s.SaveBlueprints(); s.ModeOn(); s.MarkArea(); s.Calm(); s.Open("blueprints"); s.Run(600); s.Do(p => p.ToggleBlueprintRows(ShaperPanel.BlueprintRows.Save)); }),
            ("25c-save-replace", true, s => { s.SaveBlueprints(); s.ModeOn(); s.MarkArea(); s.Calm(); s.Open("blueprints"); s.Run(600); s.Do(p => { p.ToggleBlueprintRows(ShaperPanel.BlueprintRows.Save); p.BlueprintSaveName = "Garden-walls"; p.PressSaveBlueprint(); }); }),
            ("25b-blueprint-code", true, s => { s.SaveBlueprints(); s.ModeOn(); s.Calm(); s.Open("blueprints"); s.Run(600); s.Do(p => p.ToggleBlueprintRows(ShaperPanel.BlueprintRows.Code)); }),
            ("12b-copy-save", true, s => { s.SaveBlueprints(); s.ModeOn(); s.MarkArea(); s.Calm(); s.Open("copy"); s.Run(300); s.Set("blueprintSaveOpen", true); }),
            ("26c-side-raise", true, s => { s.ModeOn(); s.Calm(); s.Pick("ground", "ground.add"); }),
            ("26d-side-level-area", true, s => { s.ModeOn(); s.MarkArea(); s.Calm(); s.Pick("ground", "ground.area.flatten"); }),
            ("26-side-swap", true, s => { s.ModeOn(); s.Calm(); s.Pick("ground", "ground.replace"); s.Do(p => { p.SetFromMaterial(10); p.SetMaterial(7); }); }),
            ("26b-side-mix", true, s => { s.ModeOn(); s.Calm(); s.Pick("ground", "ground.replace"); s.Do(p => { p.SetFromMaterial(10); p.SetMaterial(3); p.PickMaterial(14, true); p.PickMaterial(14, true); p.PickMaterial(130, true); }); }),
            ("30-every-tool", true, s => { s.House(); s.ModeOn(); s.MarkArea(); s.Calm(); s.LongMix(); s.EveryToolFits(); }),
            ("30b-every-tool-korean", true, s => { s.Korean(); s.House(); s.ModeOn(); s.MarkArea(); s.Calm(); s.LongMix(); s.EveryToolFits(); }),
            ("31-chests-stay", true, s => { s.House(); s.ModeOn(); s.MarkArea(); s.Chests(3); s.Calm(); s.Open("fill"); s.Tile("fill", "fill.excavate"); }),
            ("31b-chests-too", true, s => { s.House(); s.ModeOn(); s.MarkArea(); s.Chests(3); s.Calm(); s.Open("fill"); s.Tile("fill", "fill.excavate"); s.Run(600); s.Do(p => p.AlsoChests = true); }),
            ("32-more-options", true, s => { s.ModeOn(); s.MarkArea(); s.Calm(); s.Open("fill"); s.Run(300); s.Do(p => p.ToggleMoreOptions()); }),
            ("32b-options-on", true, s => { s.ModeOn(); s.MarkArea(); s.Calm(); s.Open("fill"); s.Run(300); s.Set("maskCategory", "Ground"); s.Do(p => p.SetIncludeProtected(true)); }),
            ("32c-swap-material", true, s => { s.ModeOn(); s.Calm(); s.Open("ground"); s.Tile("ground", "ground.replace"); }),
            ("32d-arch", true, s => { s.ModeOn(); s.Calm(); s.Open("shapes"); s.Tile("shapes", "shapes.arch"); }),
            ("32e-last-used", true, s => { s.ModeOn(); s.MarkArea(); s.Calm(); s.Do(p => { foreach (byte m in new byte[] { 139, 9, 135, 136 }) p.SetMaterial(m); }); s.Open("fill"); }),
            ("32f-options-counted", true, s => { s.ModeOn(); s.Calm(); s.Open("ground"); s.Tile("ground", "ground.replace"); s.Run(300); s.Set("maskCategory", "Ground"); s.Set("maskSurface", true); s.Do(p => p.SetIncludeProtected(true)); }),
            ("33-arrow-move", true, s => { s.ModeOn(); s.MarkArea(); s.Calm(); s.Open("copy"); s.Tile("copy", "copy.move"); s.Do(p => p.PickSide("right")); }),
            ("33b-arrow-repeat", true, s => { s.ModeOn(); s.MarkArea(); s.Calm(); s.Do(p => p.PickSide("up")); s.Pick("copy", "copy.stack"); }),
            ("33c-arrow-ramp", true, s => { s.ModeOn(); s.MarkArea(); s.Calm(); s.Do(p => { p.FitMarkedArea(true); p.SetWedge("west", 0); }); s.Pick("shapes", "shapes.wedge"); }),
            ("33d-arrow-area", true, s => { s.ModeOn(); s.MarkArea(); s.Calm(); s.Open("area"); s.Run(300); s.Do(p => p.PickSide("left")); }),
            ("18b-area-curve-flat", true, s => { s.ModeOn(); s.Pick("area", "area.curve"); s.Run(600); s.CurvePoints(); s.Flat(); s.Calm(); s.Open("area"); }),
            ("18c-area-curve-start", true, s => { s.ModeOn(); s.Pick("area", "area.curve"); s.Run(600); s.LookAt(new(-3, 20, 9)); s.Click(ShaperInput.Left); s.Calm(); s.Open("area"); }),
            // the card at the size a player gave theirs, to compare text and button widths with their screenshot; last, because Shaper keeps the size
            ("99-check-player-size", false, s => { s.ModeOn(); s.Pick("area", "area.curve"); s.Run(600); s.CurvePoints(); s.Calm(); s.Open("area"); s.Run(600); s.Widen(793, 1005); }),
        ];
        return all.Where(s => s.Starred || !starredOnly).Select(s => (s.Name, s.Scene));
    }
}

/// <summary>One process's stage: a harness with one small mod that owns the client, and one scene after another on it.</summary>
internal sealed unsafe class ScreenStage : IDisposable
{
    public sealed class PictureMod : Mod { }

    public static readonly Vector3 Eye = new(-1.5f, 23.2f, 2), CornerA = new(-2, 20, 11);
    private static readonly Vector3 CornerB = new(5, 23, 15.5f), Rest = new(1.3f, 21.3f, 13);
    private const double Ground = 20;

    private readonly KilnHarness kiln;
    private readonly ModHandle mod;
    private readonly string output, suffix, home;
    private readonly bool allKorean;
    private readonly ModConfig<ShaperClientSettings> config;
    private readonly StringBuilder log = new();
    private readonly object budgets;
    private ShaperClient? client;
    private ScreenInput? input;
    private ScreenServer server = null!;
    private EventSubscription? frames, planFrames;
    private Preview.BlockGrid.Memory planGrid;
    private IDisposable? gallery;
    private SharePanelActions? bridge;
    private CrosshairTargetSource.CrosshairSample? aim;
    public List<string> Broken { get; } = [];

    public ShaperClient Client => client!;
    public ShaperPanel Panel { get; private set; } = null!;
    public ScreenInput Input => input!;

    public ScreenStage(string output, string suffix, bool allKorean)
    {
        (this.output, this.suffix, this.allKorean) = (output, suffix, allKorean);
        kiln = new KilnHarness(new KilnHarnessOptions { CallTimeout = TimeSpan.FromMinutes(10), TestTimeout = TimeSpan.FromMinutes(30), ThrowOnModFault = false, FaultLimit = 1_000_000 });
        mod = kiln.Load<PictureMod>(new ModManifest("kiln-shaper") { Name = "Kiln Shaper", Version = "1.7.2" });
        kiln.Step();
        Assert.True(mod.IsLoaded, mod.Error ?? kiln.DumpLogs());
        string root = TuningTests.FindRoot();
        foreach (string icon in new[] { "mod-icon.png", "icons/shaper-wand.png" })
            if (File.Exists(Path.Combine(root, icon))) File.Copy(Path.Combine(root, icon), Path.Combine(mod.Folder, "mod-icon.png"), true);
        budgets = ScreenLibrary.UiType("RenderDispatch").GetField("Budgets", ScreenLibrary.Any)!.GetValue(null)!;
        home = Path.Combine(On(() => Config.Directory), "kiln-shaper");
        config = On(() =>
        {
            ScreenLibrary.UiType("UiEngine").GetMethod("EnsureStarted", ScreenLibrary.Any)!.Invoke(null, null);
            MadeUp.Install();
            return Config.Register<ShaperClientSettings>(ConfigKind.Client);
        });
        config.Value.AirDistance = 14;
    }

    private string BlueprintFolder => Path.Combine(home, "schematics");

    private void On(Action work) => kiln.As(mod, work);
    private T On<T>(Func<T> work) => kiln.As(mod, work);

    // ---- one scene ----

    public void Play(string name, Action<ScreenStage> scene)
    {
        log.AppendLine($"== {name}{suffix}");
        try
        {
            if (allKorean) Korean();
            On(Begin);
            Run(300);
            Settle();
            beforeShot = null;
            scene(this);
            Run(1200);
            On(() => { beforeShot?.Invoke(); Shoot(name); });
        }
        catch (Exception e) { Broken.Add($"{name}: {e.Message}"); log.AppendLine("BROKEN " + e); }
        finally
        {
            if (server is not null) lock (server.Log) foreach (string line in server.Log) log.AppendLine("  server " + line);
            try { On(End); } catch (Exception e) { log.AppendLine("END " + e); }
            Run(100);
            File.WriteAllText(Path.Combine(output, $"log{suffix}.txt"), log + "\n" + kiln.DumpLogs());
        }
    }

    private void Begin()
    {
        config.Value.ShowBlockGrid = false;
        config.Value.LineUpPieces = false;
        server = new ScreenServer { Script = MadeUp.Answer };
        for (int z = 0; z < 70; z++) for (int x = -40; x < 50; x++) for (int y = 34; y < 40; y++)
            server.World.Cells[new CellPos(x, y, z)] = new Voxel((ushort)(3 | 0xFF00));
        server.World.HistoryList.Add(new(1, MadeUp.Text("ops.set.name"), 640, DateTimeOffset.UtcNow));
        server.Locator.Positions[ScreenServer.Me.Value] = new(Eye.X, Ground, Eye.Z + 3);
        server.Locator.Aims[ScreenServer.Me.Value] = Vector3.Normalize(Rest - Eye);
        typeof(ShaperToastSlot).GetFields(ScreenLibrary.Any).FirstOrDefault(f => f.FieldType == typeof(string))?.SetValue(ShaperToasts.Slot, null);
        ScreenLibrary.Mouse(-1, -1, false);
        LookAt(Rest);
        client = new ShaperClient(mod.Context, server, config)
        {
            BeginSession = o => input = new ScreenInput(o),
            TickPost = a => a(),
            GameLanguage = () => MadeUp.Language,
            WarnLine = l => log.AppendLine("  warn " + l),
        };
        client.TargetSource = new CrosshairTargetSource(() => aim);
        client.Start();
        Panel = (ShaperPanel)typeof(ShaperClient).GetField("panel", ScreenLibrary.Any)!.GetValue(client)!;
        var actions = new SharePanelActions(client, new ShareGalleryClient(new HttpClient(new EmptyGallery())), Path.Combine(home, "schematics"), Path.Combine(home, "exports"), new NoDesktop());
        gallery = ShaperSchematicActions.Register(bridge = actions);
        frames = Events.On<RenderFrameEvent>(client.OnFrame);
    }

    private void End()
    {
        korean?.Dispose();
        korean = null;
        MadeUp.Language = "en-us";
        planFrames?.Dispose();
        planFrames = null;
        frames?.Dispose();
        config.Value.ShowBlockGrid = false;
        config.Value.LineUpPieces = false;
        gallery?.Dispose();
        client?.Dispose();
        client = null;
        if (Directory.Exists(BlueprintFolder)) Directory.Delete(BlueprintFolder, true);
        Frame();
    }

    /// <summary>Ticks and frames for this many milliseconds (at least six), as the game would run them.</summary>
    public void Run(int milliseconds)
    {
        long until = Environment.TickCount64 + milliseconds;
        for (int n = 0; n < 6 || Environment.TickCount64 < until; n++)
        {
            On(() =>
            {
                ClientTable.Step();
                if (client is { } c) server.Pump(c);
                Frame();
            });
            kiln.Step();
            Thread.Sleep(5);
        }
    }

    private byte* Frame()
    {
        // drawn on the processor, a frame takes longer than Kiln lets a mod's drawing take in the game
        budgets.GetType().GetMethod("Clear")!.Invoke(budgets, null);
        return ScreenLibrary.Frame();
    }

    /// <summary>Waits for the fonts and frames Kiln's look makes the first time something needs them.</summary>
    private void Settle() { for (int i = 0; i < 100 && !ScreenLibrary.Ready; i++) Run(50); }

    private void Shoot(string name)
    {
        for (int i = 0; i < 100 && !ScreenLibrary.Ready; i++) { Frame(); Thread.Sleep(50); }
        string file = Path.Combine(output, "raw", $"now-{name}{suffix}");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        ScreenLibrary.WritePng(file + ".png", Frame(), ScreenLibrary.Width, ScreenLibrary.Height);
        File.WriteAllText(file + ".windows.txt", ScreenLibrary.Windows());
        log.AppendLine($"  drawn; message '{Panel.Message}', preview {Panel.State.Phase}, status {Panel.Status()}, selection {client!.Selection.Cells} cells; aim {client.AimTool.Kind}, side panel {Panel.SideState.Show}, Kiln menu {Ui.MenuOpen}, pointer taken {PanelChrome.OverlayCaptured}");
    }

    public void Finish() => File.WriteAllText(Path.Combine(output, $"log{suffix}.txt"), log + "\n" + kiln.DumpLogs());

    public void Dispose() => kiln.Dispose();

    // ---- what the player does ----

    /// <summary>The view turns to a point: the crosshair hits the ground there, or nothing (the point hangs in the air).</summary>
    public void LookAt(Vector3 to)
    {
        ScreenLibrary.Camera(Eye, to, 60, Ground);
        var d = Vector3.Normalize(to - Eye);
        float t = d.Y < 0 ? (float)(Ground - Eye.Y) / d.Y : float.MaxValue;
        var hit = Eye + d * t;
        aim = t < 20 ? new CrosshairTargetSource.CrosshairSample(true, false, new WorldPosition(hit.X, hit.Y, hit.Z), Vector3.UnitY)
            : new CrosshairTargetSource.CrosshairSample(false, false, null, null);
        if (client is not null) Run(150);
    }

    /// <summary>The view turns from <paramref name="eye"/> to <paramref name="to"/>, with the crosshair hitting <paramref name="hit"/>.</summary>
    public void LookFrom(Vector3 eye, Vector3 to, WorldPosition hit)
    {
        ScreenLibrary.Camera(eye, to, 60, Ground);
        aim = new CrosshairTargetSource.CrosshairSample(true, false, hit, Vector3.UnitY);
        if (client is not null) Run(200);
    }

    public void ClearArea() { On(() => client!.Send("sel", new ShaperArgs().Set("#0", "clear"))); Run(200); }

    /// <summary>A 100 × 100 × 100 (50 m) copy with a stone keep inside, copied and selection cleared.</summary>
    public void Copy50m()
    {
        for (int x = -8; x <= 8; x++) for (int z = 42; z <= 58; z++) for (int y = 40; y < 54; y++)
            if (x is -8 or 8 || z is 42 or 58 || y is 40 or 53)
                server.World.Cells[new CellPos(x, y, z)] = new Voxel((ushort)(132 | 0xFF00));
        On(() =>
        {
            client!.Send("pos1", new ShaperArgs().Set("pos", new CellPos(-50, 40, 0)));
            client.Send("pos2", new ShaperArgs().Set("pos", new CellPos(49, 139, 99)));
        });
        Run(300);
        Copy();
        Run(400);
        ClearArea();
        // Existing blocks overlapping part of the keep so the preview shows both green and yellow faces.
        for (int x = -4; x <= 4; x++) for (int z = 46; z <= 54; z++) for (int y = 40; y < 44; y++)
            server.World.Cells[new CellPos(x, y, z)] = new Voxel((ushort)(130 | 0xFF00));
    }

    /// <summary>Copies a 12 × 6 × 10 house, turns on "Line up with the last piece", and places the first piece at (-3..8, 40..45, 22..31).</summary>
    public void PlaceFirstHouse()
    {
        for (int x = -2; x <= 9; x++) for (int z = 22; z <= 31; z++) for (int y = 40; y < 46; y++)
            if (x is -2 or 9 || z is 22 or 31 || y == 45)
                server.World.Cells[new CellPos(x, y, z)] = new Voxel((ushort)(130 | 0xFF00));
        On(() =>
        {
            client!.Send("pos1", new ShaperArgs().Set("pos", new CellPos(-2, 40, 22)));
            client.Send("pos2", new ShaperArgs().Set("pos", new CellPos(9, 45, 31)));
        });
        Run(300);
        Copy();
        Run(300);
        ClearArea();
        Do(p => p.SetLineUpPieces(true));
        Pick("copy", "copy.paste");
        LookFrom(new(-4, 29, 2), new(1.5f, 21.5f, 13.5f), new(1.25, 20.25, 11.25));
        Click(ShaperInput.Left);
        Run(700);
        Build();
        Run(500);
        HasLastPiece();
    }

    /// <summary>Copies 50 m and places it with two clicks at X -49..50, Y 40..139, Z 0..99 (25 m to each side of the middle, from the
    /// ground at 20 m up); the next one lines up with it.</summary>
    public void PlaceFirst50m()
    {
        Copy50m();
        Do(p => p.SetLineUpPieces(true));
        Pick("copy", "copy.paste");
        LookFrom(new(-58, 72, -58), new(0, 34, 25), new(.25, 20.25, .25));
        Click(ShaperInput.Left);
        Run(1200);
        Click(ShaperInput.Left);
        Run(1200);
        HasLastPiece();
    }

    /// <summary>Clicks where the crosshair is and a little beside it, as a hand does, and says when that didn't place it.</summary>
    public void PlaceWithTwoClicks(Vector3 eye, Vector3 to, WorldPosition hit)
    {
        LookFrom(eye, to, hit);
        Click(ShaperInput.Left);
        Run(1200);
        var before = On(() => client!.AimTool.Shape?.AlignTo);
        LookFrom(eye, to, new(hit.X + 1.5, hit.Y, hit.Z + 1));
        Click(ShaperInput.Left);
        Run(1200);
        if (On(() => client!.AimTool.Shape?.AlignTo) == before) Broken.Add("the second click didn't place the piece");
        Calm();
    }

    private void HasLastPiece()
    {
        if (On(() => client!.AimTool.Shape?.AlignTo) is null) Broken.Add("the first piece was not placed");
        Calm();
    }

    public void ModeOn() { On(() => client!.SwitchMode(true)); Run(100); }
    public void ModeOff() { On(() => client!.SwitchMode(false)); Run(100); }

    /// <summary>Waits until the last toast has gone, so a picture shows only what its own moment says.</summary>
    public void Calm()
    {
        LookAt(Rest);
        for (int i = 0; i < 60 && ShaperToasts.Slot.At(Environment.TickCount64) is not null; i++) Run(200);
    }

    public void Hold(uint button) => On(() => input!.Key(button, true));

    public void Click(uint button)
    {
        On(() => input!.Key(button, true));
        Run(60);
        On(() => input!.Key(button, false));
        Run(300);
    }

    public void MarkArea()
    {
        LookAt(CornerA); Click(ShaperInput.Left);
        LookAt(CornerB); Click(ShaperInput.Right);
        LookAt(Rest);
    }

    /// <summary>An odd-sized 21 × 7 × 17 area centred in view so the gold centre square, every-8th lines and far walls all show.</summary>
    public void MarkOddArea()
    {
        On(() =>
        {
            client!.Send("pos1", new ShaperArgs().Set("pos", new CellPos(-8, 39, 18)));
            client.Send("pos2", new ShaperArgs().Set("pos", new CellPos(12, 45, 34)));
        });
        Run(300);
        LookAt(new(1.25f, 20.5f, 13.25f));
    }

    /// <summary>The area between two cells, marked by command.</summary>
    public void MarkCells(CellPos a, CellPos b)
    {
        On(() =>
        {
            client!.Send("pos1", new ShaperArgs().Set("pos", a));
            client.Send("pos2", new ShaperArgs().Set("pos", b));
        });
        Run(300);
    }

    /// <summary>A mound of stepped ground in front of the player, and a wall beside it.</summary>
    public void Mound()
    {
        for (int x = -10; x <= 16; x++)
        for (int z = 18; z <= 36; z++)
        for (int y = 40; y < 40 + Math.Max(0, 6 - Math.Max(Math.Abs(x - 8), Math.Abs(z - 28)) / 2); y++)
            server.World.Cells[new CellPos(x, y, z)] = new Voxel((ushort)(3 | 0xFF00));
        for (int z = 20; z <= 26; z++)
        for (int y = 40; y < 44; y++)
            server.World.Cells[new CellPos(-4, y, z)] = new Voxel((ushort)(130 | 0xFF00));
    }

    /// <summary>A square area this many cells across and high on the ground, its near side 10 m north of the world's middle.</summary>
    public void MarkBig(int across, int high)
    {
        On(() =>
        {
            client!.Send("pos1", new ShaperArgs().Set("pos", new CellPos(-across / 2, 39, 20)));
            client.Send("pos2", new ShaperArgs().Set("pos", new CellPos(across - across / 2 - 1, 38 + high, 19 + across)));
        });
        Run(300);
    }

    /// <summary>The game's camera behind a player who stands in the middle of <see cref="MarkBig"/>'s area or outside its corner, or
    /// 15 m over the ground at its near side.</summary>
    public void Stand(string where, int across)
    {
        float side = across / 2f, middle = 10 + side / 2;
        var (eye, to) = where switch
        {
            "middle" => (new Vector3(-2.5f, 22.6f, middle - 4), new Vector3(.25f, 20.9f, middle + .5f)),
            "corner" => (new Vector3(-side / 2 - 4, 22.6f, 6), new Vector3(.25f, 20, middle)),
            _ => (new Vector3(-side / 5, 35, 4), new Vector3(.25f, 20, middle)),
        };
        ScreenLibrary.Camera(eye, to, 60, Ground);
        aim = new CrosshairTargetSource.CrosshairSample(false, false, null, null);
        Run(150);
    }

    /// <summary>Overhead Plan View looking down at the marked area through the real <see cref="PlanView.PlanViewRenderer"/>
    /// and <see cref="Preview.WorldCanvas"/>.</summary>
    public void PlanOverlay()
    {
        var eye = new Vector3(1.25f, 34.5f, 5.5f);
        var focus = new Vector3(1.25f, 20.0f, 13.25f);
        ScreenLibrary.Camera(eye, focus, 60, Ground);
        var f = Vector3.Normalize(focus - eye);
        float yaw = MathF.Atan2(f.X, f.Z), pitch = -MathF.Asin(f.Y);
        var q = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, pitch);
        var pose = new CameraPose(new WorldPosition(eye.X, eye.Y, eye.Z), q);
        On(() =>
        {
            client!.TargetSource = new PlanOverlayTarget();
            planFrames = Events.On<RenderFrameEvent>(frame =>
            {
                if (!frame.PlayHudShown) return;
                var sink = new PlanView.RenderDrawPlanSink(frame.PlayHud);
                var visual = new CameraVisualSnapshot(pose, 60f, frame.Width / Math.Max(1f, frame.Height), 0.1f, 4000f,
                    frame.Frame, frame.Frame, 1, TimeSpan.FromMilliseconds(2));
                var world = new Preview.WorldCanvas(sink, Preview.ViewLens.Of(visual, PlanView.PlanViewport.Full(frame.Width, frame.Height)), frame.Scale);
                float u = ShaperHints.Scale(frame.Width, frame.Height);
                if (client.ShowBlockGrid && client.Selection.Selection is { } area)
                    Preview.BlockGrid.Draw(world, client.Grid, area.Bounds, pose.Position, walls: false, config.Value.SnapToFace, ref planGrid);
                PlanView.PlanViewRenderer.DrawSelection(world, sink, client.Grid, client.Selection, null, u);
                var bar = PlanView.PlanViewRenderer.LayTopBar(frame.Width, u, "F6", "Home", false, 16, sink.MeasureTextWidth, ShaperTextScale.Current);
                PlanView.PlanViewRenderer.DrawTopBar(sink, bar, null, false);
            });
        });
        Run(300);
    }

    private sealed class PlanOverlayTarget : IShaperTargetSource
    {
        public bool Active => true;
        public bool DrawsOwnMarker => true;
        public ShaperTarget? Read(in ShaperTargetFrame frame) => ShaperTarget.Unavailable(drawsOwnMarker: true);
    }

    public void CurvePoints()
    {
        foreach (var p in new Vector3[] { new(-3, 20, 9), new(-1, 20, 13), new(3, 20, 14), new(6, 20, 11) }) { LookAt(p); Click(ShaperInput.Left); }
        LookAt(Rest);
    }

    public void MarkCurve() { Pick("area", "area.curve"); Run(600); CurvePoints(); }

    /// <summary>An outline with a slanted side, marked corner by corner and finished.</summary>
    public void MarkOutline()
    {
        Pick("area", "area.polygon"); Run(600);
        foreach (var p in new Vector3[] { new(-4, 20, 10), new(5, 20, 10), new(6, 20, 15), new(-1, 20, 18), new(-4, 20, 15) }) { LookAt(p); Click(ShaperInput.Left); }
        Click(ShaperInput.Right);
        LookAt(Rest);
    }

    /// <summary>What the props tool draws in the world, with its crosshair on <paramref name="aim"/>. The harness has no living player,
    /// whom the tool asks for, so it is told that it is in the world for the picture itself.</summary>
    public void PropsInWorld(WorldPosition? aim = null)
    {
        LookFrom(new(-9, 29, 3), new(1.5f, 20, 12), aim ?? new(1.5, 20, 12));
        var before = beforeShot;
        beforeShot = () =>
        {
            before?.Invoke();
            var features = (List<IShaperClientFeature>)typeof(ShaperClient).GetField("features", ScreenLibrary.Any)!.GetValue(client)!;
            var props = features.OfType<KilnShaper.Props.PropsClientRuntime>().Single();
            typeof(KilnShaper.Props.PropsClientRuntime).GetField("modeOn", ScreenLibrary.Any)!.SetValue(props, true);
            if (aim is { } at && props.Model.OnLine(props.Model.Tool, null, at) is { } on) props.Model.Target(on.At, Vector3.UnitY, new(at, Vector3.UnitY));
            for (int i = 0; i < 3; i++) Frame();
        };
    }

    /// <summary>"Put it: Along the line", as the card sets it.</summary>
    public void AlongLine(bool whole, bool straight = false, bool water = false) => On(() => KilnShaper.Props.PropsClientModels.For(client!)
        .Edit(t => t with { Snap = KilnShaper.Props.PropSnap.Line, WholeLine = whole, Straight = straight, HoldsWater = water || t.HoldsWater }));

    public void HoldTab()
    {
        ScreenLibrary.Mouse(ScreenLibrary.Width / 2f, ScreenLibrary.Height / 2f, false);
        On(() => input!.Key(ShaperInput.Tab, true));
        Run(500);
    }

    public void PointAtSection(int section)
    {
        var layout = new ShaperUiLayout(ScreenLibrary.Width, ScreenLibrary.Height, ShaperHints.Scale(ScreenLibrary.Width, ScreenLibrary.Height), ShaperTextScale.Current);
        double a = (section * 45 - 90) * Math.PI / 180, r = (PaletteGeometry.InnerRadius + PaletteGeometry.OuterRadius) / 2 * layout.Unit;
        foreach (double part in new[] { .4, .7, 1 }) { ScreenLibrary.Mouse((float)(layout.CentreX + Math.Cos(a) * r * part), (float)(layout.CentreY + Math.Sin(a) * r * part), false); Run(60); }
        Run(400);
    }

    /// <summary>The wheel to the pointed section's first group, and its use.</summary>
    public void OpenGroup()
    {
        On(() => log.AppendLine($"  ring step {Panel.StepBand(1)}"));
        Run(150);
        On(() => typeof(ShaperPanel).GetMethod("Handle", ScreenLibrary.Any)!.Invoke(Panel, [Panel.Palette.Click(Panel.Palette.Hover)]));
        Run(300);
    }

    /// <summary>The pointer to a tool's tile in the open group.</summary>
    public void PointAtTool(int section, int group, string variant)
    {
        var layout = new ShaperUiLayout(ScreenLibrary.Width, ScreenLibrary.Height, ShaperHints.Scale(ScreenLibrary.Width, ScreenLibrary.Height), ShaperTextScale.Current);
        int tile = Enumerable.Range(0, RingBands.Count(section, group)).First(i => RingBands.Tile(section, group, i) is { Kind: BandTileKind.Tool } t && ShaperJobs.Ring[section].Fan[t.Index].Id == variant);
        var (x, y) = PaletteGeometry.Point((PaletteGeometry.ToolInnerRadius + PaletteGeometry.ToolOuterRadius) / 2, RingBands.Arc(section, group, tile).CentreDegrees);
        ScreenLibrary.Mouse(layout.CentreX + x * layout.Unit, layout.CentreY + y * layout.Unit, false);
        Run(500);
    }

    public void Open(string job) => On(() => log.AppendLine($"  card {job}: {Panel.OpenJob(job)}"));

    /// <summary>A pick on the ring: the panel closes and the tool is in hand.</summary>
    public void Pick(string job, string variant) => On(() => log.AppendLine($"  ring pick {variant}: {Panel.Choose(job, variant)}"));

    /// <summary>The player drags the card to this size (units).</summary>
    public void Widen(float width, float height) => On(() =>
    {
        var card = (UiWindow)typeof(ShaperPanel).GetField("card", ScreenLibrary.Any)!.GetValue(Panel)!;
        card.Resize(width, height);
        card.MoveTo((1 - width / ScreenLibrary.Width) / 2, (1 - height / ScreenLibrary.Height) / 2, 0, 0);
    });

    /// <summary>The panel's words in Korean, and the server's to this player. Their letters: tests/screens/korean_letters.py.</summary>
    public void Korean()
    {
        if (korean is not null) return;
        MadeUp.Language = "ko-kr";
        korean = ShaperLocale.Install(new KoreanTexts());
        if (On(() => ShaperLocale.Get("panel.footer.undo")) == ShaperLocale.In("en-us", "panel.footer.undo")) Broken.Add("the panel is not in Korean");
    }
    private IDisposable? korean;

    private sealed class KoreanTexts : ITextSource
    {
        private readonly JsonLocale files = JsonLocale.Beside(typeof(ShaperLocale).Assembly);
        public string Text(string key, object?[] args) => files.TextIn("ko", key, args);
        public string TextIn(string language, string key, object?[] args) => files.TextIn(language, key, args);
    }

    /// <summary>Every tool of every tool card in every state that adds rows: neither the body nor the footer may scroll. First an
    /// admin with a mix of long names, a marked area and chests that hold items; then the same with options on; then without a marked
    /// area; then a player whose group can use none of it.</summary>
    public void EveryToolFits()
    {
        Run(1200); // the language is read once a second
        Chests(3);
        Sweep("", options: true);
        On(() => { Panel.SetTemporaryOnce(true); Panel.SetIncludeProtected(true); });
        foreach (string mask in new[] { "maskSurface", "maskSolid" }) Set(mask, true);
        Set("maskCategory", "Ground");
        Sweep(" options on", options: false);
        foreach (string mask in new[] { "maskSurface", "maskSolid" }) Set(mask, false);
        Set("maskCategory", "All");
        On(() => { Panel.SetTemporaryOnce(false); Panel.SetIncludeProtected(false); client!.Send("sel", new ShaperArgs().Set("#0", "clear")); });
        Run(300);
        Sweep(" nothing marked", options: false);
        MarkArea();
        server.Say(new ShaperWelcome(ShaperProtocol.Version, server.Pipeline.Grant(ScreenServer.Me) with { Admin = false, MaxCells = 1000 }, server.World.CellSize, server.World.Origin));
        Run(300);
        Sweep(" no admin", options: false);
    }

    private void Sweep(string state, bool options)
    {
        foreach (string id in new[] { "fill", "shapes", "ground", "copy", "area" })
        {
            Open(id);
            foreach (var v in ShaperJobs.ById(id)!.Variants)
            {
                On(() => { Panel.PickTile(v); Panel.SetWedge("me", 30); });
                if (Panel.OffersChests || v.Op is "excavate" or "cut" or "move") { Run(400); if (Panel.OffersChests) On(() => Panel.AlsoChests = true); }
                Fits(v.Id + state);
                if (v.Op == "paste")
                {
                    On(() => { Panel.SetSiteFit(true); Panel.SetSiteReplaceBuildings(true); });
                    FitPreview();
                    Fits(v.Id + state + " fitted to the ground");
                    On(() => Panel.ToggleMoreOptions());
                    Fits(v.Id + state + " fitted to the ground with options");
                    On(() => { Panel.ToggleMoreOptions(); Panel.ResetSiteFit(); Panel.SetSiteFit(false); });
                }
                if (!options || id == "area" || !ShaperPanel.HasMoreOptions(v)) continue;
                On(() => Panel.ToggleMoreOptions());
                Fits(v.Id + state + " with options");
                On(() => Panel.ToggleMoreOptions());
            }
        }
    }

    /// <summary>The server's previews say that this many chests stay for their items, until the switch is on.</summary>
    public void Chests(int kept) => server.Also = (r, data) => r.Op is "excavate" or "clearcube" or "cut" or "move" && r.Args.Get("confirm") is null
        ? data.Set(Ops.AreaObjects.KeptItemsKey, kept) : data;

    // A card takes a few frames to settle on its height: only one that still scrolls after that does.
    private void Fits(string what)
    {
        string scrolls = "";
        for (int frames = 0; frames < 24; frames++)
        {
            On(() => { ClientTable.Step(); server.Pump(client!); Frame(); });
            kiln.Step();
            if (frames < 2) continue;
            scrolls = "";
            foreach (string line in ScreenLibrary.Windows().Split('\n'))
            {
                bool body = line.Contains("shaper.card.body", StringComparison.Ordinal);
                if (!body && !line.Contains("shaper.card.footer", StringComparison.Ordinal)) continue;
                string[] at = line.Split('\t');
                if (at[^1] != "0") scrolls += $" {(body ? "body" : "footer")} {at[^3]} of {at[^2]}";
                else if (body && scrolls.Length == 0) room = $"{at[^3]} of {at[^2]}";
            }
            if (scrolls.Length == 0) break;
        }
        log.AppendLine(scrolls.Length == 0 ? $"  fits {room} {what}" : $"  SCROLLS{scrolls} {what}");
    }
    private string room = "";

    public void OpenPicker() => On(() => Panel.OpenMaterialPicker());
    public void Build() => On(() => log.AppendLine($"  build: {Panel.Apply()}"));
    public void Copy() => On(() => client!.Send("copy"));
    public void Flat() => On(() => client!.Send("curve", new ShaperArgs().Set("#0", "flat")));

    /// <summary>What a server finds when it fits the copy to the ground (this one has no objects to measure, so it can't).</summary>
    public void FitPreview() => Set("<SitePreview>k__BackingField", SitePreviewState.Parse(new ShaperArgs().Set(SiteArgs.ResultMode, 1).Set(SiteArgs.ResultOk, 1)
        .Set(SiteArgs.ResultFootprint, "14,7,8").Set(SiteArgs.ResultAddWrites, 784).Set(SiteArgs.ResultClearWrites, 126).Set(SiteArgs.ResultSupportWrites, 38)
        .Set(SiteArgs.ResultDeepest, 5).Set(SiteArgs.ResultBill, MadeUp.Name("Stone") + " ×784, " + MadeUp.Name("Wood") + " ×38"), .5, default)!);

    /// <summary>A mix of materials with long names in the slot.</summary>
    public void LongMix() => Do(p => { p.SetMaterial(136); p.PickMaterial(139, true); p.PickMaterial(9, true); p.PickMaterial(135, true); });

    public void Do(Action<ShaperPanel> work) => On(() => work(Panel));

    /// <summary>One of the panel's own choices, as a click on its card sets it (a page, a fold).</summary>
    public void Set(string field, object value)
    {
        Run(300);
        On(() => typeof(ShaperPanel).GetField(field, ScreenLibrary.Any)!.SetValue(Panel, value));
    }

    /// <summary>The same on an admin card's own tab.</summary>
    public void SetTab(ShaperTabs tab, string field, object value) => On(() =>
    {
        var card = ShaperPanel.HostedTab(ShaperPanelTabs.All, tab)!;
        card.GetType().GetField(field, ScreenLibrary.Any)!.SetValue(card, value);
    });

    /// <summary>The server refuses this operation from now on.</summary>
    public void Refuse(string op, RefusalCode code, string text) =>
        server.Script = r => r.Op == op ? new ShaperRefusal(r.Id, r.Op, code, text) : MadeUp.Answer(r);

    // An answer to an admin with the mark that the panel's way past it helps (the server's half has its own tests).
    private void Protects(string op, Func<ShaperRequest, ShaperRefusal> no) => server.Script = r =>
        r.Op == op && !r.Flags.HasFlag(RequestFlags.IncludeProtected) ? no(r) : MadeUp.Answer(r);

    /// <summary>A zone covers the place: objects there change only with "include protected".</summary>
    public void ZoneOver(string op) => Protects(op, r => new(r.Id, r.Op, RefusalCode.WorldRefused, "", Data: new ShaperArgs().Set(ShaperProtocol.AnywayKey, 1)));

    /// <summary>A prop's preview, and the zone's no.</summary>
    public void ZoneStops(string op = "prop-place")
    {
        ZoneOver(op);
        Do(p => p.Stage(new(op, Parameters: new Dictionary<string, string> { ["x"] = "1", ["y"] = "20", ["z"] = "12" })));
    }

    /// <summary>A blueprint in the hand, set down where a flame altar stands.</summary>
    public void BlueprintStopped()
    {
        string language = korean is null ? "en-us" : "ko-kr";
        Refuse("paste", RefusalCode.Protected, ShaperLocale.In(language, "errors.protected.in_the_way_admin", ShaperLocale.In(language, "errors.protected.where",
            korean is null ? "Flame Altar" : "불꽃 제단", 12, ShaperLocale.In(language, "errors.protected.dir.north"))));
        Run(300);
        Do(p =>
        {
            typeof(ShaperPanel).GetMethod("HoldPlace", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(p, ["My hill house", false]);
            p.ArmedTool!.Primary(new(new(4, 40, 24), false, default, false));
        });
        Run(600);
    }

    /// <summary>Delete was clicked for the blueprint on the card.</summary>
    public void AskToDelete()
    {
        Run(300);
        Do(p => p.RunBlueprintAction(BlueprintAction.Delete));
        if (On(() => Panel.BlueprintAsks) is null) Broken.Add("the card asks nothing");
        Run(300);
    }

    /// <summary>The last change was made where a flame altar stands now.</summary>
    public void Stopped(string op) => Protects(op, r =>
    {
        string language = korean is null ? "en-us" : "ko-kr", typed = ShaperLocale.In(language, "ops.history_step.protected_typed", op);
        string why = ShaperLocale.In(language, "ops.history_step.protected", ShaperLocale.In(language, "errors.protected.where", korean is null ? "Flame Altar" : "불꽃 제단", 12,
            ShaperLocale.In(language, "errors.protected.dir.north")));
        return new(r.Id, r.Op, RefusalCode.Protected, why + " " + typed + " " + ShaperLocale.In(language, "ops.history_step.stays"),
            Data: new ShaperArgs().Set(ShaperProtocol.AnywayKey, 1008).Set(ShaperProtocol.AnywayWhyKey, why).Set(ShaperProtocol.AnywayTypedKey, typed));
    });

    // ---- a preview has the foot of the Props card, so its page must be the open one (1920 × 1080, text at 100 %, in English) ----

    /// <summary>The prop in the hand is set down as a preview.</summary>
    public void PropPreview() => Previewed("prop-place", new() { ["x"] = "1", ["y"] = "20", ["z"] = "12" });

    public void PropPreviewed()
    {
        PropPreview();
        FirstInFoot("hand.make.place", Props.PropsPages.Choose);
    }

    public void RemovalPreviewed()
    {
        Previewed("prop-delete", []);
        FirstInFoot("hand.make.objects", Props.PropsPages.Change);
    }

    /// <summary>The card is closed while the player does this, and opened again with the settings key.</summary>
    public void InWorld(Action work)
    {
        Do(p => p.Close());
        Run(300);
        work();
        Run(300);
        Do(p => p.OpenToolSettings());
        Run(300);
    }

    public void PropShown() => FirstInFoot("hand.make.place", Props.PropsPages.Position);

    /// <summary>The switch on the card is for the prop a zone stopped, so the card isn't on Remove.</summary>
    public void PropStopped()
    {
        if (!On(() => ((IAnywaySwitch)Panel).Offered)) Broken.Add("the card has no switch for the prop that was stopped");
        FirstInFoot("panel.footer.world", Props.PropsPages.Position);
    }

    // The pretend world has no props to place or remove: its answer to the preview is made up.
    private void Previewed(string op, Dictionary<string, string> asked)
    {
        server.Script = r => r.Op == op && r.Flags.HasFlag(RequestFlags.Preview)
            ? new ShaperResult(r.Id, r.Op, true, 0, 0, "Ready.", new ShaperArgs().Set(ShaperPreviewKeys.Marker, "point").Set(ShaperPreviewKeys.X, 1).Set(ShaperPreviewKeys.Y, 20).Set(ShaperPreviewKeys.Z, 12))
            : MadeUp.Answer(r);
        Do(p => p.Stage(new(op, Parameters: asked)));
        Run(300);
        if (On(() => Panel.State.Phase) != PreviewPhase.Ready) Broken.Add($"{op} has no preview");
    }

    /// <summary>The player's clicks: Move &amp; copy, then Remove.</summary>
    public void ToRemove()
    {
        Tap(405, 325);
        Tap(408, 449);
        FirstInFoot("props.panel.preview_removal", Props.PropsPages.Change);
    }

    /// <summary>Remove is still chosen from the last time: one click opens it.</summary>
    public void BackToRemove()
    {
        Tap(405, 325);
        FirstInFoot("props.panel.preview_removal", Props.PropsPages.Change);
    }

    public void ToChoose()
    {
        Tap(183, 325);
        FirstInFoot("panel.footer.world", Props.PropsPages.Choose);
    }

    private void Tap(float x, float y)
    {
        ScreenLibrary.Mouse(x, y, false); Run(100);
        ScreenLibrary.Mouse(x, y, true); Run(60);
        ScreenLibrary.Mouse(x, y, false); Run(300);
    }

    private void FirstInFoot(string key, params int[] pages) => On(() =>
    {
        var card = ShaperPanel.HostedTab(ShaperPanelTabs.All, ShaperTabs.Props)!;
        int page = (int)card.GetType().GetField("page", ScreenLibrary.Any)!.GetValue(card)!;
        string first = Panel.FooterLayout(672, 1, 1, new CardFooterTests.Font()).Buttons[0].Label.Split("##")[0], wanted = ShaperLocale.Get(key, "").Trim();
        if (!first.StartsWith(wanted, StringComparison.Ordinal) && !first.EndsWith(wanted, StringComparison.Ordinal)) Broken.Add($"the first button says '{first}', not '{wanted}'");
        if (!pages.Contains(page)) Broken.Add($"page {page} is open with '{first}'");
    });

    /// <summary>A prop picked from the pictures.</summary>
    public void PropInHand() => On(() =>
    {
        var model = KilnShaper.Props.PropsClientModels.For(client!);
        model.Tool = model.Tool with { Template = new(PropsCatalogueTests.ChairId, "Prop_Chair", MadeUp.Name("Medieval wooden chair"), MadeUp.Name("Furniture"), 123) };
    });

    /// <summary>One of Shaper's invisible pieces picked from the pictures.</summary>
    public void PieceInHand(bool floor, bool water = false) => On(() =>
    {
        var model = KilnShaper.Props.PropsClientModels.For(client!);
        model.ChoosePiece(floor ? KilnShaper.Props.InvisiblePieces.FloorTile : KilnShaper.Props.InvisiblePieces.WallTile);
        if (water) model.Edit(t => t with { HoldsWater = true });
    });

    /// <summary>One of them picked up from the world, as the pick-up key leaves the tool. The harness has no living player, so the
    /// hand is filled for the picture itself: a tick would put the object back.</summary>
    public void PieceHeld(bool copy = false)
    {
        PieceInHand(floor: false);
        On(() => KilnShaper.Props.PropsClientModels.For(client!).Edit(t => t with { Wall = new(16, 12) }));
        Held(new(41, "Invisible wall 16 × 12 m", KilnShaper.Props.InvisiblePieces.Of(16, 12)!.Template, System.Numerics.Quaternion.Identity, 1, copy, "shown")
            { Tile = KilnShaper.Props.InvisiblePieces.WallTile });
    }

    /// <summary>A prop picked up from the world, the same way.</summary>
    public void PropHeld(bool copy, float size = 1)
    {
        PropInHand();
        On(() => KilnShaper.Props.PropsClientModels.For(client!).Edit(t => t with { Scale = size }));
        var template = KilnShaper.Props.PropsClientModels.For(client!).Tool.Template!;
        Held(new(41, template.DisplayName, template, System.Numerics.Quaternion.Identity, size, copy, "shown"));
    }

    private void Held(KilnShaper.Props.PropHeld held) => beforeShot = () =>
    {
        var model = KilnShaper.Props.PropsClientModels.For(client!);
        model.GetType().GetField("held", ScreenLibrary.Any)!.SetValue(model, held);
        for (int i = 0; i < 24; i++) Frame(); // the card's height follows what it drew last
    };
    private Action? beforeShot;

    /// <summary>A click on a card's tile: the tool, and the card stays.</summary>
    public void Tile(string job, string variant)
    {
        Run(300);
        On(() =>
        {
            var j = ShaperJobs.ById(job)!;
            Panel.PickTile(j.Variants.First(v => v.Id == variant));
            log.AppendLine($"  tile {variant}: {Panel.CurrentVariant?.Id == variant}");
        });
    }

    // ---- what the world holds ----

    /// <summary>A small stone house in the marked area.</summary>
    public void House()
    {
        for (int x = -2; x <= 7; x++) for (int z = 23; z <= 28; z++) for (int y = 40; y < 45; y++)
            if (x is -2 or 7 || z is 23 or 28) server.World.Cells[new CellPos(x, y, z)] = new Voxel((ushort)(130 | 0xFF00));
    }

    public void Altar() => server.Guard.Protected.Add((new CellBox(1, 41, 25, 1, 1, 1), new GuardedObject(new EntityId(900), MadeUp.Text("errors.protected.flame_altar"), new WorldPosition(.5, 20.5, 12.5))));

    public void Edits()
    {
        var now = DateTimeOffset.UtcNow;
        server.World.HistoryList.Clear();
        (string Name, long Cells, int Minutes)[] edits = [("ops.set.name", 5_460, 1), ("ops.sphere.name", 4_189, 3), ("ops.walls.name", 1_312, 6), ("ops.brush.label.add", 268, 9), ("ops.paste.name", 12_800, 15),
            ("ops.brush.label.smooth", 911, 22), ("ops.excavate.name", 2_048, 41), ("ops.set.name", 96, 64)];
        for (int i = 0; i < edits.Length; i++) server.World.HistoryList.Add(new(1008 - i, MadeUp.Text(edits[i].Name), edits[i].Cells, now.AddMinutes(-edits[i].Minutes)));
    }

    /// <summary>"Put it on the marked corner" for the blueprint chosen on the card, its load ticked as the mod's tick does it.</summary>
    public void BlueprintOnMark()
    {
        Do(p => p.PlaceOnMark());
        for (int i = 0; i < 100 && On(() => Panel.ArmedTool) is null; i++) { On(() => bridge!.Tick()); Run(50); }
        if (On(() => Panel.ArmedTool) is null) Broken.Add("the blueprint never came to the hand");
        Run(1500);
    }

    /// <summary>A blueprint the server holds, chosen on the open card: the player's own copy there, or one of the server library.</summary>
    public void ServerBlueprint(bool library) => Do(p =>
    {
        p.Blueprints.SetServer(library, [new("Old_mill", "Ada", 4_000, 1)]);
        p.Blueprints.Tab = library ? BlueprintTab.ThisServer : BlueprintTab.Mine; // your own copy there counts as yours
        p.Blueprints.Select((library ? "lib:" : "copy:") + "Old_mill");
    });

    public void SaveBlueprints()
    {
        string folder = BlueprintFolder;
        Directory.CreateDirectory(folder);
        (string Name, int X, int Y, int Z, string Tag, Func<int, int, int, bool> In)[] builds =
        [
            ("My hill house", 14, 10, 12, "house", (x, y, z) => y == 0 || y < 6 && (x is 0 or 13 || z is 0 or 11) || y >= 6 && Math.Abs(z - 5.5) < 10 - y),
            ("Gatehouse with stairs", 18, 14, 8, "castle", (x, y, z) => x < 6 || x > 11 || y > 8),
            ("Bridge", 24, 6, 6, "bridge", (x, y, z) => y == 4 || y < 4 && x % 8 == 3 || y == 5 && z is 0 or 5),
            ("Watchtower", 8, 20, 8, "tower", (x, y, z) => (x - 3.5) * (x - 3.5) + (z - 3.5) * (z - 3.5) <= (y > 16 ? 17 : 10)),
            ("Garden walls", 20, 4, 16, "garden", (x, y, z) => x is 0 or 19 || z is 0 or 15 || y == 0),
            ("Hut", 8, 7, 8, "house", (x, y, z) => y < 4 && (x is 0 or 7 || z is 0 or 7) || y >= 4 && Math.Abs(x - 3.5) < 7.5 - y),
        ];
        int n = 0;
        foreach (var b in builds)
        {
            var cells = new ushort[b.X * b.Y * b.Z];
            for (int z = 0, i = 0; z < b.Z; z++) for (int y = 0; y < b.Y; y++) for (int x = 0; x < b.X; x++, i++) if (b.In(x, y, z)) cells[i] = 0xFF82;
            var raw = new byte[cells.Length * 2];
            Buffer.BlockCopy(cells, 0, raw, 0, raw.Length);
            var json = JsonSerializer.SerializeToUtf8Bytes(new { format = "kiln.schematic", version = 1, name = b.Name, size = new[] { b.X, b.Y, b.Z }, cellSize = .5,
                anchor = new[] { 0, 0, 0 }, cellOrder = "x,y,z", cellEncoding = "u16le material|fill<<8, deflate", props = Array.Empty<object>() });
            using var packed = new MemoryStream();
            using (var deflate = new DeflateStream(packed, CompressionLevel.SmallestSize, true)) deflate.Write(raw);
            string path = Path.Combine(folder, b.Name.ToLowerInvariant().Replace(' ', '-') + ".kschem");
            using (var writer = new BinaryWriter(File.Create(path)))
            {
                writer.Write("KSCHEM\r\n"u8); writer.Write(1u); writer.Write(json.Length); writer.Write(json); writer.Write((int)packed.Length); writer.Write(packed.ToArray());
            }
            SchematicHeaders.UpdateFile(path, new ShaperMetadata { Tags = [b.Tag], Author = "Ada", CellCount = cells.LongCount(c => c != 0),
                ThumbnailPng = SchematicThumbnails.Render(new(b.X, b.Y, b.Z), cells, new Dictionary<byte, ThumbnailColor> { [130] = new((byte)(150 + n * 9), 160, (byte)(175 - n * 14)) }).Png });
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(-(++n) * 7));
        }
    }

    private sealed class NoDesktop : IShareDesktop
    {
        public Task OpenUrlAsync(string url) => Task.CompletedTask;
        public void Copy(string text) { }
    }

    /// <summary>The web gallery with nothing in it.</summary>
    private sealed class EmptyGallery : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"blueprints":[],"page":1,"more":false,"tags":[],"total":0}""", Encoding.UTF8, "application/json") });
    }
}

/// <summary>What only the game knows, made up: materials, props and a flat picture for each.</summary>
internal static class MadeUp
{
    /// <summary>The language this player's client says, and the answers come in.</summary>
    public static string Language { get; set; } = "en-us";
    public static string Text(string key, params object?[] args) => ShaperLocale.In(Language, key, args);
    public static string Name(string english) => Language == "en-us" ? english : KoreanNames.Of(english);

    private static readonly (byte Id, string Name, byte R, byte G, byte B)[] Materials =
    [
        (3, "Stone", 128, 130, 134), (4, "Dirt", 112, 82, 56), (5, "Desert Sand", 206, 176, 118), (6, "Snow", 226, 234, 240), (7, "Clay", 164, 98, 70),
        (8, "Rubble", 104, 100, 96), (9, "Ancient Land Stone", 88, 104, 98), (10, "Grass", 92, 126, 62), (11, "Mud", 82, 66, 52), (12, "Salt", 214, 206, 200),
        (13, "Volcanic Stone", 62, 56, 60), (14, "Gravel", 140, 134, 124),
        (130, "Rough Wood Block", 136, 100, 64), (131, "Refined Wood Block", 158, 114, 70), (132, "Castle Stone Block", 150, 148, 142), (133, "Cobblestone Block", 118, 118, 122),
        (134, "Flintstone Block", 86, 92, 104), (135, "Clay Brick Block", 168, 88, 62), (136, "Plastered Wall Block", 214, 202, 178), (137, "Thatched Roof Block", 186, 154, 84),
        (138, "Fired Brick Block", 150, 72, 56), (139, "Dark Tile Roof Block", 66, 70, 84), (140, "Marble Block", 224, 220, 214), (141, "Desert Stone Block", 196, 160, 112),
    ];

    private static readonly string[] PropNames =
    [
        "Wooden Chair", "Wooden Table", "Small Bookshelf", "Candle Holder", "Standing Torch", "Rug with a Border", "Barrel", "Crate", "Tall Wardrobe", "Fireplace",
        "Hanging Lantern", "Flower Pot", "Weapon Rack", "Banner of the Flame", "Wall Shelf with Books", "Garden Bench", "Stone Well", "Market Stall", "Hay Bale", "Anvil",
        "Loom", "Pottery Wheel", "Wooden Fence", "Iron Gate", "Street Lamp", "Fountain", "Statue of a Knight", "Bird House", "Scarecrow", "Beehive", "Cooking Pot", "Bunk Bed",
    ];
    private static readonly string[] Kinds = ["Furniture", "Lights", "Storage", "Garden", "Workshop", "Decoration"];

    /// <summary>The answers the pretend world can't give; null: the real operation answers.</summary>
    public static object? Answer(ShaperRequest r)
    {
        switch (r.Op)
        {
            case "panel.catalog":
                var rows = Materials.Select(m => new MaterialChoice(m.Id, Name(m.Name), m.Id < 128 ? "Ground" : "Blocks", new ItemId(5000u + m.Id), new Color(m.R, m.G, m.B))).ToArray();
                return Ok(r, "Materials ready.", MaterialCatalogue.Page(rows, r.Args.GetInt("offset"), .5, default, 0));
            case "props-list":
                string kind = r.Args.Get("category") ?? "All", search = r.Args.GetString("search");
                var props = PropNames.Select((n, i) => new PropTemplate(new Guid(i + 1, 1, 1, new byte[8]), n.Replace(" ", ""), Name(n), Name(Kinds[i % Kinds.Length]), 6000u + (uint)i))
                    .Where(p => (kind == "All" || p.Category == kind) && p.DisplayName.Contains(search, StringComparison.OrdinalIgnoreCase)).ToArray();
                // Shaper's two pictures and the game's walls, first in the list as in their own category
                PropTemplate[] walls = [KilnShaper.Props.InvisiblePieces.WallTile, KilnShaper.Props.InvisiblePieces.FloorTile,
                    .. new[] { "", "_Wide", "_mini" }.Select((n, i) => new PropTemplate(new Guid(i + 1, 2, 1, new byte[8]), "Collider_OpenWorld_Blocking" + n, "Blocking" + n, KilnShaper.Props.InvisiblePieces.Category))];
                if (kind == "All" || kind == KilnShaper.Props.InvisiblePieces.Category) props = [.. walls, .. props];
                int offset = Math.Clamp(r.Args.GetInt("offset"), 0, props.Length);
                var page = props.Skip(offset).Take(PropChoiceWire.PageSize).ToArray();
                var data = new ShaperArgs().Set("kind", r.Op).Set("offset", offset).Set("next", offset + page.Length < props.Length ? offset + page.Length : -1).Set("total", props.Length)
                    .Set("categories", JsonSerializer.Serialize(Kinds.Select(Name).Append(KilnShaper.Props.InvisiblePieces.Category))).Set("cellSize", .5).Set("originX", 0d).Set("originY", 0d).Set("originZ", 0d);
                for (int i = 0; i < page.Length; i++) data.Set("p" + i, PropChoiceWire.Encode(page[i]));
                return Ok(r, Text("props.list_ready"), data);
            case "chest-catalog":
                string of = r.Args.GetString("kind", "looks"), term = r.Args.GetString("search");
                var choices = of switch
                {
                    "looks" => ChestLooks.Select((n, i) => new ChestPickerRow("look" + i, Name(n), 6100u + (uint)i)),
                    "loot" => ChestLoot.Select((n, i) => new ChestPickerRow("loot" + i, Name(n), 5200u + (uint)i)),
                    _ => PropNames.Select((n, i) => new ChestPickerRow((5300 + i).ToString(System.Globalization.CultureInfo.InvariantCulture), Name(n), 5300u + (uint)i)),
                };
                return Paged(r, ChestWire.Page(choices.Where(c => c.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase)), r.Args, Text("chests.choices_refreshed")));
            case "chest-list":
                return Paged(r, ChestWire.Page(ChestLooks.Take(5).Select((n, i) => new ChestListRow(700u + (uint)i, Name(n), 4 + i * 9, 20, 12 - i * 6, true, i == 1, i)), r.Args, Text("chests.list_refreshed")));
            case "zone.list": return Ok(r, Text("zones.list.done", ""), ZonesCatalog.Build(Zones, r.Args.GetInt("page")));
            case "kept":
                var kept = new ShaperArgs().Set("offset", 0).Set("next", -1).Set("count", 3).Set("total", 3).Set("visible", 3);
                string[] boxes = ["-8,40,60,12,6,10", "40,40,20,20,8,20", "-60,38,-30,9,9,9"];
                for (int i = 0; i < boxes.Length; i++) kept.Set($"area.{i}.index", i + 1).Set($"area.{i}.box", boxes[i]).Set($"area.{i}.chunks", 2 + i * 3).Set($"area.{i}.mine", i != 1);
                return Ok(r, "", kept);
            case "props-walls": return Ok(r, "", new ShaperArgs().Set("kind", r.Op));
            default: return null;
        }
    }

    private static readonly string[] ChestLooks = ["Wooden Chest", "Iron-bound Chest", "Golden Chest", "Small Coffer", "Old Crate", "Treasure of the Elixir Well", "Burlap Sack", "Stone Sarcophagus"];
    private static readonly string[] ChestLoot = ["Supplies", "Provisions", "Weapons", "Equipment", "Mage's Hoard", "Farmer's Seeds"];

    private static readonly ZoneFake Zones = MadeZones();
    private static ZoneFake MadeZones()
    {
        var world = new ZoneFake();
        (string Name, ZoneRules Rules, double X)[] all = [("Town", ZoneRules.NoBuilding | ZoneRules.NoTerraforming, 20), ("Arena", ZoneRules.NoGlider | ZoneRules.NoRespawn, -45), ("Old bridge", ZoneRules.VisitorsOnly, 90)];
        long order = 1;
        foreach (var (name, rules, x) in all)
        {
            var zone = new RuleZone { Name = name, Shape = ZoneShape.Box, Center = new(x, 24, 40), Radius = 12, Min = new(x - 10, 18, 30), Max = new(x + 10, 30, 50), Rules = rules, Exempt = new() { Groups = ["builders"] } };
            world.Entries.Add(new ZoneEntry(name.ToLowerInvariant().Replace(' ', '-'), "kiln-shaper", zone, order++, true, rules, "", zone.Min, zone.Max, 4800));
        }
        return world;
    }

    private static ShaperResult Paged(ShaperRequest r, KilnShaper.Operations.OperationOutcome o) => Ok(r, o.Text, o.Data ?? ShaperArgs.Empty);

    private static ShaperResult Ok(ShaperRequest r, string text, ShaperArgs data) => new(r.Id, r.Op, true, 0, 0, text, data);

    /// <summary>Kiln's item pictures come from here instead of the game's files: a bevelled square in the material's colour, a
    /// round one for a prop.</summary>
    public static unsafe void Install()
    {
        void Set(string field, object value) => ScreenLibrary.UiType("ItemIcons").GetField(field, ScreenLibrary.Any)!.SetValue(null, value);
        Set("GameItem", (Func<ItemId, Guid?>)(id => new Guid((int)id.Value, 0, 0, new byte[8])));
        Set("IconState", (Func<Guid, int>)(_ => 0));
        Set("Session", (Func<uint>)(() => 1));
        Set("Decode", (Func<Guid, int, (byte[] Rgba, int W, int H)?>)Draw);
        Set("Synchronous", true);
        // the kit's kiln.assets says it can't read textures; the pictures above come from Decode, so nothing calls this
        var store = typeof(ModContext).Assembly.GetType("Kiln.ResourceStore", true)!;
        int slot = (int)Marshal.OffsetOf(store.GetNestedType("TableReads", ScreenLibrary.Any)!, "TextureRgba");
        var table = store.GetProperty("T", ScreenLibrary.Any)?.GetValue(null) ?? store.GetField("T", ScreenLibrary.Any)!.GetValue(null)!;
        byte* reads = (byte*)Pointer.Unbox(table);
        if (reads != null) *(nint*)(reads + slot) = 1;
    }

    private static (byte[] Rgba, int W, int H)? Draw(Guid id, int pixels)
    {
        const int n = 128;
        uint item = BitConverter.ToUInt32(id.ToByteArray());
        var m = Materials.FirstOrDefault(x => x.Id + 5000u == item);
        bool prop = m.Name is null;
        if (prop) { int h = (int)(item * 47 % 360); var c = Hue(h); m = ((byte)0, "", c.R, c.G, c.B); }
        var rgba = new byte[n * n * 4];
        var random = new Random((int)item);
        for (int y = 0; y < n; y++) for (int x = 0; x < n; x++)
        {
            double dx = (x - 63.5) / 58, dy = (y - 63.5) / 58;
            if (prop ? dx * dx + dy * dy > 1 : Math.Abs(dx) > 1 || Math.Abs(dy) > 1) continue;
            double light = 1.12 - .3 * (dy + 1) / 2 + (random.NextDouble() - .5) * .16;
            int o = (y * n + x) * 4;
            rgba[o] = (byte)Math.Clamp(m.R * light, 0, 255); rgba[o + 1] = (byte)Math.Clamp(m.G * light, 0, 255); rgba[o + 2] = (byte)Math.Clamp(m.B * light, 0, 255); rgba[o + 3] = 255;
        }
        return (rgba, n, n);
    }

    private static (byte R, byte G, byte B) Hue(int h)
    {
        double C(double k) { k = (k + h / 30.0) % 12; return .55 - .18 * Math.Max(-1, Math.Min(Math.Min(k - 3, 9 - k), 1)); }
        return ((byte)(C(0) * 255), (byte)(C(8) * 255), (byte)(C(4) * 255));
    }
}
