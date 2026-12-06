using System.Reflection;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Core.Texts;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>Kiln Shaper's texts (src/Texts/ShaperLocale.cs): the helper, the fake locale the tests use, the shipped
/// en.json, and a second language reaching the hint row, the badge and a server refusal.</summary>
public sealed class LocaleTests
{
    /// <summary>A small Korean beside the real en.json: what a test scopes to see a second language.</summary>
    internal static JsonLocale WithKorean(string gameLanguage = "ko-kr") => JsonLocale.FromJson(gameLanguage,
        ("en", File.ReadAllText(Path.Combine(TuningTests.FindRoot(), "locales", "en.json"))),
        ("ko", """
               {
                 "badge": { "mode": "셰이퍼 모드 · {0}", "select": "선택" },
                 "hints": { "corner1": "모서리 1", "status": { "nothing": "선택 없음" } },
                 "errors": { "no_selection": "먼저 영역을 선택하세요." },
               }
               """));

    // ---- the fake locale (JsonLocale) and Kiln's own rules ----

    [Fact]
    public void The_fake_locale_reads_nested_keys_comments_and_trailing_commas_and_falls_back_like_kiln()
    {
        var l = JsonLocale.FromJson("de-at",
            ("en", """
                   { // English
                     "shop": { "buy": "Buy ({0} gold)", "sell": "Sell" }, "only.en": "x", }
                   """),
            ("de", """{ "shop": { "buy": "Kaufen ({0} Gold)" } }"""));
        Assert.Equal("Kaufen (12 Gold)", l.Text("shop.buy", [12])); // de-at -> de
        Assert.Equal("Sell", l.Text("shop.sell", [])); // -> en
        Assert.Equal("Buy (3 gold)", l.TextIn("fr-fr", "shop.buy", [3]));
        Assert.Equal("Kaufen (1 Gold)", l.TextIn("DE_de", "shop.buy", [1]));
        Assert.Equal("no.such.key", l.TextIn("de", "no.such.key", []));
        Assert.Equal(["de", "en"], l.Languages.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("Hello {name}")]
    [InlineData("{0} of {1}, {2}")]
    [InlineData("{count:N0} cells")]
    [InlineData("{0:0.##} m · {1:Q} bad format")]
    [InlineData("{{braces}} {missing} {}")]
    [InlineData("open { without end")]
    [InlineData("{ 0 } spaced")]
    public void The_fake_locale_fills_placeholders_exactly_as_kilns_own_fill(string template)
    {
        // Kiln.Api's ModLocale.Fill is internal: the fake's port is checked against it, so the tests' English is the game's.
        var kiln = typeof(ModLocale).GetMethod("Fill", BindingFlags.Static | BindingFlags.NonPublic)!;
        object?[][] cases = [[], [1234567, "b", null], [new { name = "Ada", count = 4096 }],
            [new Dictionary<string, object?> { ["NAME"] = "Bo", ["count"] = 1.5 }], [3.14159, 2.0]];
        foreach (var args in cases)
            Assert.Equal((string)kiln.Invoke(null, [template, args])!, JsonLocale.Fill(template, args));
    }

    [Fact]
    public void Placeholders_are_read_as_kiln_fills_them()
    {
        Assert.Equal(["0", "name", "count"], JsonLocale.Placeholders("{0} {name} {count:N0} {{not}} }} {"));
    }

    // ---- the helper ----

    [Fact]
    public void Without_a_mod_the_helper_reads_the_shipped_en_json_beside_the_assembly()
    {
        // tests/ gets locales/en.json through the project reference (KilnShaper.csproj copies locales/*.json).
        Assert.True(File.Exists(Path.Combine(AppContext.BaseDirectory, "locales", "en.json")));
        Assert.Equal("Select", ShaperLocale.Get("badge.select"));
        Assert.Equal("Shaper mode · Fill", ShaperLocale.Get("badge.mode", "Fill"));
        Assert.Equal("Select", ShaperLocale.In(null, "badge.select"));
        Assert.Equal("선택", ShaperLocale.In("ko-kr", "badge.select")); // the shipped ko.json
        Assert.Equal("no.such.key", ShaperLocale.Get("no.such.key"));
    }

    [Fact]
    public void A_scoped_locale_answers_on_its_own_flow_only()
    {
        using (ShaperLocale.Scope(WithKorean()))
        {
            Assert.Equal("선택", ShaperLocale.Get("badge.select"));
            Assert.Equal("Select", ShaperLocale.In("en-us", "badge.select"));
            Assert.Equal("Select", ShaperLocale.In(null, "badge.select"));
            Assert.Equal("선택", ShaperLocale.In("ko", "badge.select"));
            Assert.Equal("Tools", ShaperLocale.Get("hints.tools")); // not translated: English
            string other = "";
            var t = new Thread(() => other = ShaperLocale.Get("badge.select"));
            t.UnsafeStart(); // no flow of this test's context: as another test's thread
            t.Join();
            Assert.Equal("Select", other); // another test's thread keeps the shipped English
        }
        Assert.Equal("Select", ShaperLocale.Get("badge.select"));
    }

    [Fact]
    public void Core_hands_over_a_key_and_its_values_and_the_edge_makes_the_words()
    {
        var text = TextRef.Of("badge.mode", "Dig");
        Assert.Equal("badge.mode", text.ToString());
        Assert.Equal("Shaper mode · Dig", ShaperLocale.Resolve(text));
        using (ShaperLocale.Scope(WithKorean()))
        {
            Assert.Equal("셰이퍼 모드 · Dig", ShaperLocale.Resolve(text));
            Assert.Equal("Shaper mode · Dig", ShaperLocale.ResolveIn("en", text));
        }
        Assert.Throws<ArgumentException>(() => TextRef.Of(""));
    }

    // ---- the starter strings: English unchanged, a second language reaches them ----

    [Fact]
    public void The_badge_and_the_hint_row_read_the_locale()
    {
        var none = new ShaperSelectionState(0, null, null, null, 0);
        var grid = new ShaperGrid(.5, default);
        var english = ShaperHud.ModeRow(none, true, true, true, grid, 12.4, null, EscapeStep.None);
        Assert.Equal("Shaper mode · Select", ShaperModeText.Badge(null));
        Assert.Equal(["Corner 1", "Corner 2", "Tools", "Settings"], english.Hints.Select(h => h.Label));
        Assert.Equal("Nothing selected · aim 12 m · Temporary", english.Status);
        Assert.Equal("Waiting for the server", ShaperHud.ModeRow(none, false, false, true, grid, null, null, EscapeStep.None).Status);
        using (ShaperLocale.Scope(WithKorean()))
        {
            Assert.Equal("셰이퍼 모드 · 선택", ShaperModeText.Badge(" "));
            var korean = ShaperHud.ModeRow(none, false, true, true, grid, null, null, EscapeStep.None);
            Assert.Equal(["모서리 1", "Corner 2", "Tools", "Settings"], korean.Hints.Select(h => h.Label));
            Assert.Equal("선택 없음", korean.Status);
        }
    }

    [Fact]
    public void The_server_refuses_in_each_player_s_own_language_and_in_english_for_one_who_never_said()
    {
        var ada = new EntityId(3);
        var bo = new EntityId(4);
        var settings = new ShaperServerSettings();
        var registry = new OperationRegistry();
        var services = new ShaperServices(new FakeWorld(), new FakeGuard(), new FakeLocator(), () => settings, registry);
        registry.Discover(services);
        var perms = new FakePermissions();
        perms.Grant(ada, ShaperNodes.Use);
        perms.Grant(bo, ShaperNodes.Use);
        var pipe = new RequestPipeline(services, new ShaperPolicy(perms, () => settings), new FakeReplies());
        string Refusal(EntityId who)
        {
            var p = KilnShaper.CommandLine.ShaperCommandLine.Parse(["set", "stone"], null, false, out var error) ?? throw new InvalidOperationException(error);
            var outcome = pipe.Submit(new ShaperCaller(who, "p"), new ShaperRequest(1, p.Op, null, p.Args, p.Flags)).GetAwaiter().GetResult();
            Assert.Equal(RefusalCode.NoSelection, outcome.Code);
            return outcome.Text;
        }

        Assert.Equal("Select an area first: set two corners (left and right click in Shaper mode, or /sh pos1 and /sh pos2).", Refusal(ada));
        using (ShaperLocale.Scope(WithKorean(gameLanguage: "en-us"))) // a dedicated server: its own language is en-us
        {
            Assert.True(pipe.SetLanguage(ada, "ko_KR"));
            Assert.Equal("ko-kr", pipe.StateOf(ada).Language);
            Assert.Equal("먼저 영역을 선택하세요.", Refusal(ada));
            Assert.StartsWith("Select an area first", Refusal(bo)); // an older client never says: English
            Assert.False(pipe.SetLanguage(ada, "ko-kr")); // the same again: no change
            Assert.False(pipe.SetLanguage(ada, "not a tag!"));
            Assert.False(pipe.SetLanguage(ada, ""));
            Assert.Equal("ko-kr", pipe.StateOf(ada).Language);
            Assert.True(pipe.SetLanguage(ada, "de-de")); // no German: English
            Assert.StartsWith("Select an area first", Refusal(ada));
        }
    }

    [Fact]
    public void An_operation_reads_the_asking_player_s_language()
    {
        var state = new PlayerShaperState(new EntityId(1));
        var ctx = new OperationContext(new ShaperCaller(state.Player, "p"), new ShaperRequest(1, "x", null, new ShaperArgs(), RequestFlags.None),
            state, new FakeWorld(), ShaperGrant.None, null, null, null, CancellationToken.None);
        Assert.Equal("en", ctx.Language);
        state.Language = "ko-kr";
        Assert.Equal("ko-kr", ctx.Language);
    }
}

/// <summary>The installed source (Kiln's Mod.Text and TextIn, KilnShaperMod.OnLoad) is process-wide: these run alone, so no
/// test running at the same time reads through it.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class LocaleInstallCollection
{
    public const string Name = "locale install";
}

[Collection(LocaleInstallCollection.Name)]
public sealed class LocaleInstallTests
{
    [Fact]
    public void An_installed_source_answers_until_disposed_and_a_scope_wins_over_it()
    {
        var calls = new List<string>();
        var kiln = new KilnTextSource((k, a) => { calls.Add("Text " + k); return "T:" + k; },
            (l, k, a) => { calls.Add($"TextIn {l} {k} {a.Length}"); return "I:" + k; });
        using (ShaperLocale.Install(kiln))
        {
            Assert.Equal("T:a.b", ShaperLocale.Get("a.b"));
            Assert.Equal("I:c.d", ShaperLocale.In(null, "c.d", 1, 2));
            Assert.Equal("I:c.d", ShaperLocale.In("ko-kr", "c.d"));
            using (ShaperLocale.Scope(LocaleTests.WithKorean())) Assert.Equal("선택", ShaperLocale.Get("badge.select"));
            // A second install (a hot reload's new copy) answers; the first one's dispose leaves it in place.
            var newer = ShaperLocale.Install(new KilnTextSource((k, _) => "N:" + k, (_, k, _) => "N:" + k));
            Assert.Equal("N:a.b", ShaperLocale.Get("a.b"));
            newer.Dispose();
            Assert.Equal("T:a.b", ShaperLocale.Get("a.b"));
        }
        Assert.Equal(["Text a.b", "TextIn en c.d 2", "TextIn ko-kr c.d 0", "Text a.b"], calls);
        Assert.Equal("Select", ShaperLocale.Get("badge.select")); // disposed: the shipped English again
    }
}
