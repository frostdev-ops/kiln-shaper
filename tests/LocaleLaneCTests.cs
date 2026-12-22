using System.Text.RegularExpressions;
using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using KilnShaper.Share;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>Locales lane C (blueprints and sharing, props, loot chests, zones): a Korean player gets the server's blueprint
/// replies and its selection-too-big reason in Korean from the real operations, an English player the same words as before,
/// and the mod's own player-facing errors (src/, beside core/'s) carry en.json's English word for word.</summary>
public sealed class LocaleLaneCTests : IDisposable
{
    private readonly string root = Path.Combine(Environment.GetEnvironmentVariable("SHAPER_TEST_TEMP") ?? AppContext.BaseDirectory, "locale-c-" + Guid.NewGuid().ToString("N"));
    private static readonly EntityId Ada = new(3), Bo = new(4);
    private uint id;

    private static Dictionary<string, string> English =>
        JsonLocale.Parse(File.ReadAllText(Path.Combine(TuningTests.FindRoot(), "locales", "en.json")));

    private static JsonLocale WithKorean() => JsonLocale.FromJson("en-us",
        ("en", File.ReadAllText(Path.Combine(TuningTests.FindRoot(), "locales", "en.json"))),
        ("ko", """
               {
                 "share": {
                   "not_in_library": "그 청사진은 서버 보관함에 없습니다.",
                   "library": {
                     "saved": "청사진을 서버 보관함에 저장했습니다.",
                     "confirm_replace": "서버 보관함의 {0}을(를) 바꿀까요? 아직 바뀐 것은 없습니다.",
                     "confirm_choose": "계속하려면 확인을 고르세요."
                   }
                 },
                 "tools": { "area": { "refusals": { "too_big": "그 {0}은(는) 한 번에 바꿀 수 있는 것({1:N0}칸)보다 훨씬 큽니다. 더 작게 만드세요." } } },
                 "units": { "shape_word": { "ellipsoid": "구" } }
               }
               """));

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }

    [Fact]
    public async Task A_korean_player_gets_the_server_library_s_replies_in_korean_and_an_english_player_the_same_words_as_before()
    {
        var settings = new ShaperServerSettings(); var registry = new OperationRegistry(); var permissions = new FakePermissions();
        var services = new ShaperServices(new FakeWorld(), new FakeGuard(), new FakeLocator(), () => settings, registry) { Library = new ShareServerLibrary(root) };
        registry.Register(new ShareLibraryOperation(services)); registry.Register(new ShareTransferOperation(services)); registry.Register(new SharePullOperation(services));
        var pipe = new RequestPipeline(services, new ShaperPolicy(permissions, () => settings), new FakeReplies());
        foreach (var who in new[] { Ada, Bo })
        {
            permissions.Grant(who, ShaperNodes.Use); permissions.Grant(who, ShareLibraryOperation.Permission);
            services.Schematics.Accept(who, "tower", ShareTests.FileBytes());
        }
        Task<OperationOutcome> Send(EntityId who, ShaperArgs args) =>
            pipe.Submit(new(who, "builder"), new(++id, "share.library", null, args, RequestFlags.None));
        ShaperArgs Save() => new ShaperArgs().Set("action", "save").Set("name", "tower");
        ShaperArgs Missing() => new ShaperArgs().Set("action", "pull").Set("phase", "begin").Set("token", "t" + id).Set("name", "nothing");

        using (ShaperLocale.Scope(WithKorean()))
        {
            Assert.True(pipe.SetLanguage(Ada, "ko-kr"));
            var saved = await Send(Ada, Save());
            Assert.True(saved.Ok, saved.Text);
            Assert.Equal("청사진을 서버 보관함에 저장했습니다.", saved.Text);
            var replace = await Send(Ada, Save());
            Assert.Equal("서버 보관함의 tower을(를) 바꿀까요? 아직 바뀐 것은 없습니다. 계속하려면 확인을 고르세요.", replace.Text);
            // A file error (TextErrors) thrown off the tick, in the asking player's language.
            var missing = await Send(Ada, Missing());
            Assert.Equal(RefusalCode.BadArguments, missing.Code);
            Assert.Equal("그 청사진은 서버 보관함에 없습니다.", missing.Text);

            // Bo's client never said a language: English, word for word as before.
            Assert.Equal("Replace tower in the server library? Nothing has changed yet. Choose Confirm to continue.", (await Send(Bo, Save())).Text);
            Assert.Equal("That blueprint is not in the server library.", (await Send(Bo, Missing())).Text);
        }
        Assert.Equal("Blueprint saved in the server library.", services.Library.Save("other", ShareTests.FileBytes(), "Bo").Text);
    }

    [Fact]
    public async Task A_korean_player_s_shape_that_is_far_too_big_is_refused_in_korean()
    {
        CoreSelection.Register();
        var f = new ClipboardFixture();
        f.Permissions.Grant(Ada, ShaperNodes.Use); f.Permissions.Grant(Bo, ShaperNodes.Use);
        f.Settings.Builder.MaxSelectionCells = 2000;
        var sphere = new SelectionWire(SelectionShape.Ellipsoid, new CellBox(0, 0, 0, 30, 30, 30), 1, []);
        Task<OperationOutcome> Send(EntityId who, string op, params string[] words)
        {
            var args = new ShaperArgs();
            for (int i = 0; i < words.Length; i++) args.Set(ShaperArgs.PositionalKey(i), words[i]);
            return f.Pipe.Submit(new ShaperCaller(who, "player"), new ShaperRequest(++id, op, sphere, args, RequestFlags.None));
        }
        using (ShaperLocale.Scope(WithKorean()))
        {
            Assert.True(f.Pipe.SetLanguage(Ada, "ko-kr"));
            foreach (var (op, words) in new[] { ("sel", Array.Empty<string>()), ("set", new[] { "9" }) })
            {
                var r = await Send(Ada, op, words);
                Assert.Equal(RefusalCode.TooLarge, r.Code);
                Assert.Equal("그 구은(는) 한 번에 바꿀 수 있는 것(2,000칸)보다 훨씬 큽니다. 더 작게 만드세요.", r.Text);
                var en = await Send(Bo, op, words);
                Assert.Equal("That ball or oval spans far more than you can change at once (2,000 cells). Make it smaller.", en.Text);
            }
        }
        Assert.Null(f.Pipe.StateOf(Ada).Selection);
    }

    private static readonly Regex ModError = new(
        @"TextErrors\.\w+\(TextRef\.Of\(""(?<key>[^""]+)""(?:,[^)]*)?\),\s*""(?<english>(?:[^""\\]|\\.)*)""", RegexOptions.CultureInvariant);

    [Fact]
    public void The_mod_s_player_facing_errors_carry_en_json_s_english_and_answer_in_the_player_s_language()
    {
        var en = English;
        int seen = 0;
        foreach (var file in Directory.EnumerateFiles(Path.Combine(TuningTests.FindRoot(), "src"), "*.cs", SearchOption.AllDirectories))
            foreach (Match m in ModError.Matches(string.Join("\n", File.ReadAllLines(file).Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)))))
            {
                seen++;
                string key = m.Groups["key"].Value, english = Regex.Unescape(m.Groups["english"].Value);
                Assert.True(en.TryGetValue(key, out var text), $"{key}: not in en.json");
                Assert.Equal(text, english);
            }
        Assert.True(seen >= 40, $"only {seen} errors found in src/");

        // A blueprint file's error: English in its message (logs, older callers), the player's language through OperationText.
        var bad = Assert.Throws<InvalidDataException>(() => ShareFiles.Validate(new byte[32]));
        Assert.Equal("This is not a Kiln blueprint file.", bad.Message);
        var over = Assert.Throws<InvalidDataException>(() => ShareFiles.Validate(ShareTests.FileBytes(), 1));
        Assert.Matches(@"^This blueprint has \d[\d,]* cells\. Your limit is 1 cells\.$", over.Message);
        using (ShaperLocale.Scope(JsonLocale.FromJson("en-us",
            ("en", File.ReadAllText(Path.Combine(TuningTests.FindRoot(), "locales", "en.json"))),
            ("ko", """{ "share": { "files": { "not_kiln": "Kiln 청사진 파일이 아닙니다." } } }"""))))
        {
            Assert.Equal("Kiln 청사진 파일이 아닙니다.", OperationText.Error("ko-kr", bad));
            Assert.Equal("This is not a Kiln blueprint file.", OperationText.Error(null, bad));
            Assert.Equal(over.Message, OperationText.Error("ko-kr", over)); // no Korean for it: English
        }
    }
}
