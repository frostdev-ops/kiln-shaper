using Kiln;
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
        Assert.Equal([BlueprintAction.Place, BlueprintAction.Share, BlueprintAction.DataPack, BlueprintAction.Delete], BlueprintBrowser.Actions(card["Stone cottage"], Player));
        Assert.Equal([BlueprintAction.Place, BlueprintAction.SaveToPc, BlueprintAction.AddToServerLibrary, BlueprintAction.Delete], BlueprintBrowser.Actions(card["village well"], Player));
        Assert.Equal([BlueprintAction.Place, BlueprintAction.SaveToPc], BlueprintBrowser.Actions(card["arch bridge"], Player));
        Assert.Equal([BlueprintAction.Place, BlueprintAction.SaveToPc, BlueprintAction.Remove], BlueprintBrowser.Actions(card["arch bridge"], Player with { Admin = true }));
        Assert.Equal([BlueprintAction.Place, BlueprintAction.SaveToPc, BlueprintAction.CopyCode], BlueprintBrowser.Actions(card["Garden wall"], Player));
        Assert.Equal([BlueprintAction.Place, BlueprintAction.DataPack, BlueprintAction.Delete], BlueprintBrowser.Actions(card["Stone cottage"], Player with { Share = false }));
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

    [Fact] public void A_server_s_pictures_make_room_one_by_one_and_the_one_that_went_can_be_asked_for_again()
    {
        var b = new BlueprintBrowser();
        string? Seen(int i) => b.SetPreview("lib:" + i, new(1, 1, 1), 0, null, null);
        for (int i = 0; i < BlueprintBrowser.PreviewsMax; i++) Assert.Null(Seen(i));
        Assert.Null(Seen(5)); // known: nothing has to go
        Assert.Equal("lib:0", Seen(1_000));
        Assert.Equal("lib:1", Seen(1_001));
        b.ClearPreviews();
        Assert.Null(Seen(0));
    }

    [Fact] public void A_long_library_s_pictures_come_back_when_their_page_is_shown_again()
    {
        long now = 1_000; var session = new PanelSessionTests.Session(); var server = new ListServer(session, held: 230);
        using var panel = new ShaperPanel(session) { Clock = () => now };
        int answered = 0;
        int Pictures(string name) => session.Sent.Count(x => x.Args.GetString("phase") == "picture" && x.Args.GetString("name") == name);
        void Pass(int ticks)
        {
            for (int i = 0; i < ticks; i++)
            {
                now += 400; server.Serve(now);
                for (; answered < session.Sent.Count; answered++)
                    if (session.Sent[answered] is { Args: var a } sent && a.GetString("phase") == "picture")
                        session.Answer(sent.Id, data: new ShaperArgs().Set("sizeX", 1).Set("sizeY", 1).Set("sizeZ", 1));
                panel.Tick();
            }
        }
        panel.OpenJob("blueprints"); panel.Blueprints.Tab = BlueprintTab.ThisServer;
        Pass(100);
        Assert.Equal(230, panel.Blueprints.Count(BlueprintTab.ThisServer));
        string first = panel.Blueprints.PageItems[0].ServerName!;
        Assert.Equal(1, Pictures(first));
        for (int page = 1; page < panel.Blueprints.PageCount; page++) { panel.Blueprints.Page = page; Pass(9); }
        panel.Blueprints.Page = 0; Pass(9);
        Assert.Equal(2, Pictures(first));
        Assert.NotEqual(ShaperLocale.Get("panel.blueprints.size_unknown"), panel.Blueprints.PageItems[0].Size);
        Pass(20);
        Assert.Equal(2, Pictures(first)); // once more, not for ever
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

    /// <summary>PERF-4: every page of Crucible results looked at every local file again (76 ms for 66 files and 120 results).</summary>
    [Fact] public void A_refresh_looks_at_each_local_file_once_however_many_Crucible_results_are_loaded()
    {
        string root = Path.Combine(AppContext.BaseDirectory, "bp-checks-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            const string code = "KS-AAAA-2345";
            for (int i = 0; i < 20; i++)
                File.WriteAllBytes(Path.Combine(root, (i == 7 ? code : "build" + i) + ".kschem"), new Schematic(1, 1, 1, [Voxel.Of(5)]) { Name = "Build " + i }.ToBytes());
            var library = new SchematicLibrary(root); library.Rescan();
            var index = new BlueprintLocalIndex();
            var results = Enumerable.Range(0, 120).Select(i => new ShareGalleryEntry("KS-BBBB-" + (1000 + i), "Remote " + i, "Mina", new(1, 1, 1), 0, [], 0))
                .Append(new ShareGalleryEntry(code, "Build 7", "Mina", new(1, 1, 1), 0, [], 0)).ToArray();

            var browser = new BlueprintBrowser();
            browser.SetGallery(results, false, index);
            browser.SetLocal(library.Entries, index);
            Assert.Equal(21, browser.FileChecks); // each file, and the one that can be a copy
            Assert.Equal(BlueprintLocalMatchKind.SameCodeUnverified, Assert.Single(browser.Items, c => c.Code == code && c.Source == BlueprintSource.Gallery).LocalMatch);
            Assert.All(browser.Items.Where(c => c.Name.StartsWith("Remote")), c => Assert.Equal(BlueprintLocalMatchKind.None, c.LocalMatch));

            // read by a worker beforehand: nothing left to look at but the possible copy
            var read = library.Entries.ToDictionary(e => e.Path, index.Inspect);
            var again = new BlueprintBrowser();
            again.SetGallery(results, false, index);
            again.SetLocal(library.Entries, index, read);
            Assert.Equal(1, again.FileChecks);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact] public void A_frame_gets_the_same_list_until_something_in_it_changes()
    {
        var browser = new BlueprintBrowser();
        browser.SetServer(false, Enumerable.Range(0, 9).Select(i => new BlueprintServerRow("copy" + i, "Mina", 1, i)));
        Assert.Same(browser.Items, browser.Items);
        Assert.Same(browser.PageItems, browser.PageItems);
        var first = browser.PageItems;
        browser.Page = 1;
        Assert.Equal(3, browser.PageItems.Count);
        browser.Page = 0;
        Assert.Equal(first, browser.PageItems);
        browser.SetSearch("copy3");
        Assert.Single(browser.Items);
        Assert.Equal(1, browser.Count(BlueprintTab.Mine));
        browser.ClearFilters();
        Assert.Equal(9, browser.Count(BlueprintTab.Mine));
        browser.Tab = BlueprintTab.ThisServer;
        Assert.Empty(browser.Items);
        browser.SetServer(true, [new("shared", "Mina", 1, 1)]);
        Assert.Single(browser.Items);
        browser.SetPreview("lib:shared", new(2, 3, 4), 1, null);
        Assert.Equal(BlueprintBrowser.SizeText(new(2, 3, 4)), browser.Items[0].Size);
    }

    [Fact] public void Crucible_s_tags_are_words_of_the_language_and_a_player_s_own_tag_stays()
    {
        foreach (string lang in new[] { "en-us", "ko-kr" })
        {
            using var locale = ShaperLocale.Scope(JsonLocale.FromFolder(Path.Combine(TuningTests.FindRoot(), "locales"), lang));
            foreach (string tag in ShareGalleryClient.AllowedTags)
            {
                string shown = BlueprintBrowser.TagText(tag);
                Assert.False(shown.Contains("tag_names"), tag);
                Assert.True(lang == "en-us" == shown.All(char.IsAscii), $"{lang}: {tag} is \"{shown}\"");
            }
        }
        Assert.Equal("my own tag", BlueprintBrowser.TagText("my own tag"));
    }

    [Fact] public void A_name_from_a_file_or_a_server_is_shown_short_and_on_one_line()
    {
        var b = new BlueprintBrowser();
        string book = string.Concat(Enumerable.Repeat("word ", 40_000));
        b.SetLocal([Local("Hut", 1) with { Name = book, Author = book, Tags = [book] }, Local("mill", 2) with { Name = "Mill\r\nby the\triver" },
            Local("blank", 3) with { Name = "\u0001\u0002" }]);
        b.SetServer(true, [new(new string('x', 5_000), book, 1, 1)]);
        Assert.All(b.Items, c => Assert.InRange(c.Name.Length, 1, BlueprintBrowser.ShownMax));
        Assert.All(b.Items, c => Assert.InRange(c.Author.Length, 0, BlueprintBrowser.ShownMax));
        Assert.All(b.Items, c => Assert.DoesNotContain(c.Name, char.IsControl));
        Assert.Contains(b.Items, c => c.Name.StartsWith("word word", StringComparison.Ordinal) && c.Name.EndsWith('…'));
        Assert.Contains(b.Items, c => c.Name == "blank"); // nothing to show: the file's own name
        Assert.InRange(BlueprintBrowser.TagText(book).Length, 1, BlueprintBrowser.ShownMax);
        // the server is still asked for the building by its whole name
        Assert.Equal(5_000, b.Items.Single(c => c.Source == BlueprintSource.ServerLibrary).ServerName!.Length);
        string whole = new('가', BlueprintBrowser.ShownMax);
        Assert.Same(whole, BlueprintBrowser.Shown(whole));
        Assert.DoesNotContain(BlueprintBrowser.Shown(new string('a', BlueprintBrowser.ShownMax - 2) + "😀😀"), char.IsSurrogate); // no half of an emoji
    }

    /// <summary>A server with <paramref name="held"/> blueprints that lets a player read as often as the real one.</summary>
    private sealed class ListServer(PanelSessionTests.Session session, int held)
    {
        private readonly KilnShaper.Server.TokenBucket reads = new();
        private int answered;
        public int Refused { get; private set; }
        public int Asked { get; private set; }
        /// <summary>A read of the player's own (a copy, a placement, a brush sample), from the same allowance.</summary>
        public bool Read(long now) => reads.TryTake(now);

        public void Serve(long now)
        {
            reads.Configure(KilnShaper.Server.RequestPipeline.ReadBurst, KilnShaper.Server.RequestPipeline.ReadsPerMinute / 60.0);
            while (answered < session.Sent.Count)
            {
                var (id, op, args, _, _, _) = session.Sent[answered++];
                bool library = op == "share.library" && args.GetString("action") == "list";
                if (!library && !(op == "share.transfer" && args.GetString("phase") == "list")) continue;
                Asked++;
                if (!reads.TryTake(now)) { Refused++; session.Refuse(id, RefusalCode.RateLimited, "Too fast."); continue; }
                int total = library ? held : 1, offset = args.GetInt("offset"), count = Math.Clamp(total - offset, 0, 12);
                var data = new ShaperArgs().Set("offset", offset).Set("count", count).Set("total", total);
                for (int i = 0; i < count; i++)
                    data.Set($"row.{i}.name", (library ? "lib" : "copy") + (offset + i)).Set($"row.{i}.author", "Mina").Set($"row.{i}.bytes", 1L).Set($"row.{i}.saved", 1L);
                session.Answer(id, data: data);
            }
        }
    }

    [Fact] public void Every_blueprint_of_a_long_server_library_is_listed_within_the_server_s_read_limit()
    {
        long now = 1_000; var session = new PanelSessionTests.Session(); var server = new ListServer(session, held: 300);
        using var panel = new ShaperPanel(session) { Clock = () => now };
        void Pass(int seconds) { for (int i = 0; i < seconds * 4; i++) { now += 250; server.Serve(now); panel.Tick(); } }
        panel.OpenJob("blueprints");
        Pass(60);
        Assert.Equal(300, panel.Blueprints.Count(BlueprintTab.ThisServer));
        Assert.Equal(1, panel.Blueprints.Count(BlueprintTab.Mine));
        Assert.Equal(0, server.Refused);
        int asked = server.Asked;
        Pass(30);
        Assert.Equal(asked, server.Asked); // the end of the list is the end of the questions
    }

    /// <summary>Opening the card reads the lists again: on a long library a few visits in a row used up the player's allowance.</summary>
    [Fact] public void The_lists_leave_the_player_reads_of_their_own_however_often_the_card_is_opened()
    {
        long now = 1_000; var session = new PanelSessionTests.Session(); var server = new ListServer(session, held: 300);
        using var panel = new ShaperPanel(session) { Clock = () => now };
        int refused = 0;
        for (int second = 0; second < 60; second++)
        {
            if (second is 0 or 3 or 6 or 9 or 20 or 21) panel.OpenJob("blueprints");
            for (int i = 0; i < 20; i++) { now += 50; server.Serve(now); panel.Tick(); } // long enough for every page asked at once
            if (second is 2 or 10 or 21 or 30) for (int i = 0; i < 4; i++) if (!server.Read(now)) refused++;
        }
        Assert.Equal(0, refused);
        Assert.Equal(0, server.Refused);
        for (int i = 0; i < 80; i++) { now += 500; server.Serve(now); panel.Tick(); }
        Assert.Equal(300, panel.Blueprints.Count(BlueprintTab.ThisServer)); // the last visit's list is whole
        Assert.Equal(1, panel.Blueprints.Count(BlueprintTab.Mine));
    }

    [Fact] public void A_page_of_the_list_before_a_refresh_is_not_taken_for_one_of_the_new_list()
    {
        long now = 1_000; var session = new PanelSessionTests.Session(); var server = new ListServer(session, held: 200);
        using var panel = new ShaperPanel(session) { Clock = () => now };
        panel.OpenJob("blueprints");
        for (int i = 0; i < 5; i++) { server.Serve(now); panel.Tick(); }
        var late = session.Sent[^1];
        Assert.Equal("share.library", late.Op); Assert.Equal(60, late.Args.GetInt("offset")); // still on its way
        panel.OpenJob("blueprints"); // the lists' share is used up: the new list has to wait, and the late page comes first
        Assert.DoesNotContain(session.Sent, x => x.Id > late.Id && x.Op == "share.library");
        for (int i = 0; i < 240; i++) { server.Serve(now); panel.Tick(); now += 250; }
        Assert.Equal(200, panel.Blueprints.Count(BlueprintTab.ThisServer));
    }

    [Fact] public void A_list_the_server_s_read_limit_refused_is_asked_for_again_and_a_closed_library_is_not()
    {
        long now = 1_000; var session = new PanelSessionTests.Session();
        using var panel = new ShaperPanel(session) { Clock = () => now };
        panel.OpenJob("blueprints");
        var library = session.Sent.Last(x => x.Op == "share.library"); var copies = session.Sent.Last(x => x.Op == "share.transfer" && x.Args.GetString("phase") == "list");
        session.Refuse(copies.Id, RefusalCode.RateLimited, "Too fast.");
        session.Refuse(library.Id, RefusalCode.NoPermission, "Closed.");
        int Lists(string op) => session.Sent.Count(x => x.Op == op && (x.Args.GetString("action") == "list" || x.Args.GetString("phase") == "list"));
        int libraries = Lists("share.library"), mine = Lists("share.transfer");
        panel.Tick();
        Assert.Equal(mine, Lists("share.transfer"));
        now += 2_000; panel.Tick(); now += 2_000; panel.Tick();
        Assert.Equal(mine + 1, Lists("share.transfer"));
        Assert.Equal(libraries, Lists("share.library"));
    }
}
