using KilnShaper.Core.Schematics;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using KilnShaper.Share;
using Xunit;
namespace KilnShaper.Tests;

/// <summary>panel-a: Blueprints, one browse view over this PC, your server copies, the server library and the gallery.</summary>
public sealed class PanelBlueprintTests
{
    private static readonly ShaperGrant Player = new(true, false, "builder", ShaperTabs.Builder, 4_000_000, 100, 10, false, true, true, true, true, false, 64, "Ready");

    private static SchematicLibraryEntry Local(string name, int day, params string[] tags) =>
        new($"/lib/{name}.kschem", name, new(11, 11, 7), 400, 6, "Me", tags, null, null, 100, new DateTime(2026, 12, day, 0, 0, 0, DateTimeKind.Utc));

    private static BlueprintBrowser Filled()
    {
        var b = new BlueprintBrowser();
        b.SetLocal([Local("Stone cottage", 1, "house"), Local("Garden shed", 3)]);
        b.SetServer(false, [new("village_well", "Me", 0, 0)]);
        b.SetServer(true, [new("arch_bridge", "Marshall", 2048, 1_700_000_000_000), new("market_stall", "Ana", 4096, 1_800_000_000_000)]);
        b.SetGallery([new("KS-AAAA-BBBB", "Garden wall", "Rook", new(14, 5, 4), 4, ["garden"], 12), new("KS-CCCC-DDDD", "Lookout ring", "Ivy", new(11, 7, 11), 0, ["tower"], 3)]);
        return b;
    }

    [Fact] public void All_lists_every_source_with_a_badge_yours_first_then_this_server_then_the_gallery()
    {
        var b = Filled();
        Assert.Equal(["Garden shed", "Stone cottage", "village well", "market stall", "arch bridge", "Garden wall", "Lookout ring"], b.Items.Select(c => c.Name));
        Assert.Equal(["On this PC", "On this PC", "Your server copy", "Server library", "Server library", "Crucible", "Crucible"], b.Items.Select(c => c.Badge));
        Assert.Equal(3, b.Count(BlueprintTab.Mine)); Assert.Equal(2, b.Count(BlueprintTab.ThisServer)); Assert.Equal(2, b.Count(BlueprintTab.Gallery));
        b.Tab = BlueprintTab.ThisServer; Assert.All(b.Items, c => Assert.Equal(BlueprintSource.ServerLibrary, c.Source));
        b.Tab = BlueprintTab.Mine; Assert.All(b.Items, c => Assert.Contains(c.Source, new[] { BlueprintSource.ThisPc, BlueprintSource.ServerCopy }));
    }

    [Fact] public void One_search_filters_yours_and_the_servers_while_the_gallery_answers_it_online()
    {
        var b = Filled();
        Assert.True(b.SetSearch("  garden ")); Assert.False(b.SetSearch("garden"));
        Assert.Equal(["Garden shed", "Garden wall", "Lookout ring"], b.Items.Select(c => c.Name));
        b.SetSearch("house"); Assert.Contains(b.Items, c => c.Name == "Stone cottage");   // tags count
        b.SetSearch("marshall"); Assert.Contains(b.Items, c => c.Name == "arch bridge");  // so does the author
        b.SetSearch(new string('x', 300)); Assert.Equal(100, b.Search.Length);
    }

    [Fact] public void Place_it_is_always_first_and_the_other_buttons_depend_on_where_it_lives()
    {
        var b = Filled();
        var card = b.Items.ToDictionary(c => c.Name);
        Assert.Equal([BlueprintAction.Place, BlueprintAction.Share, BlueprintAction.DataPack], BlueprintBrowser.Actions(card["Stone cottage"], Player));
        Assert.Equal([BlueprintAction.Place, BlueprintAction.SaveToPc, BlueprintAction.AddToServerLibrary], BlueprintBrowser.Actions(card["village well"], Player));
        Assert.Equal([BlueprintAction.Place, BlueprintAction.SaveToPc], BlueprintBrowser.Actions(card["arch bridge"], Player));
        Assert.Equal([BlueprintAction.Place, BlueprintAction.SaveToPc, BlueprintAction.Remove], BlueprintBrowser.Actions(card["arch bridge"], Player with { Admin = true }));
        Assert.Equal([BlueprintAction.Place, BlueprintAction.SaveToPc, BlueprintAction.CopyCode], BlueprintBrowser.Actions(card["Garden wall"], Player));
        Assert.DoesNotContain(BlueprintAction.Share, BlueprintBrowser.Actions(card["Stone cottage"], Player with { Share = false }));
    }

    [Fact] public void Details_do_not_keep_showing_a_blueprint_hidden_by_a_new_tab_or_search()
    {
        var b = Filled();
        b.Select("copy:village_well");
        Assert.NotNull(b.Selected);
        b.Tab = BlueprintTab.ThisServer;
        Assert.Null(b.Selected);
        b.Tab = BlueprintTab.All;
        b.SetSearch("garden");
        Assert.Null(b.Selected);
    }

    [Fact] public void A_server_preview_updates_both_the_grid_card_and_the_selected_details()
    {
        var b = Filled(); b.Select("copy:village_well");
        var png = ShaperPanel.ShapeThumbnail(ShapeChoices.All[0]);
        b.SetPreview("copy:village_well", new(12, 8, 20), 3, png);
        Assert.Equal("12 × 8 × 20 cells", b.Selected!.Size);
        Assert.Same(png, b.Selected.ThumbnailPng);
        Assert.Same(png, b.Items.Single(c => c.Key == b.Selected.Key).ThumbnailPng);
    }

    [Fact] public void Pages_hold_six_cards_and_the_choice_survives_a_refresh()
    {
        var b = Filled();
        Assert.Equal(6, b.PageItems.Count); Assert.Equal(2, b.PageCount);
        b.Page = 5; Assert.Equal(1, b.Page); Assert.Single(b.PageItems);
        b.Select(b.Items[3].Key); var key = b.Selected!.Key;
        b.SetServer(true, [new("market_stall", "Ana", 4096, 1_800_000_000_000)]);
        Assert.Equal(key, b.Selected?.Key);
        b.SetServer(true, []); Assert.Null(b.Selected);
        Assert.Equal("15 × 8 × 3 cells", BlueprintBrowser.SizeText(new(15, 8, 3)));
    }
}
