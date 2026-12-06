using System.Text.RegularExpressions;
using Kiln;
using KilnShaper.Core.Texts;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>Lane B of the locales: the server's replies, refusals and help come from en.json in the asking player's language;
/// every operation's name and usage are in en.json word for word; core's player-facing errors carry en.json's English.</summary>
public sealed class LocaleLaneBTests
{
    private static readonly EntityId Ada = new(3), Bo = new(4);

    private static Dictionary<string, string> English =>
        JsonLocale.Parse(File.ReadAllText(Path.Combine(TuningTests.FindRoot(), "locales", "en.json")));

    private static JsonLocale WithKorean() => JsonLocale.FromJson("en-us",
        ("en", File.ReadAllText(Path.Combine(TuningTests.FindRoot(), "locales", "en.json"))),
        ("ko", """
               {
                 "errors": { "unknown_action": "\"{0}\"라는 셰이퍼 동작은 없습니다. /sh help를 입력해 보세요." },
                 "ops": {
                   "pos": { "set": "모서리 {0}을(를) {1}에 지정했습니다." },
                   "resize": { "grew_other": "선택 영역을 {1}쪽으로 {0}칸 늘렸습니다." },
                   "history_step": { "nothing_to_redo": "다시 할 것이 없습니다.", "undid_parts": "{0} 되돌림: {1}.", "cells_back_other": "{0:N0}칸 원래대로" },
                   "words": {
                     "selection": "선택: {0}, {1}.",
                     "size_other": "{0} × {1} × {2}칸 ({3:0.##} × {4:0.##} × {5:0.##} m), 총 {6:N0}칸",
                     "shape": { "box": "상자" },
                     "face": { "up": "위" },
                   },
                 },
               }
               """));

    private static (RequestPipeline Pipe, FakeWorld World) Pipeline()
    {
        var settings = new ShaperServerSettings();
        var registry = new OperationRegistry();
        var world = new FakeWorld();
        var services = new ShaperServices(world, new FakeGuard(), new FakeLocator(), () => settings, registry);
        registry.Discover(services);
        var perms = new FakePermissions();
        perms.Grant(Ada, ShaperNodes.Use);
        perms.Grant(Bo, ShaperNodes.Use);
        return (new RequestPipeline(services, new ShaperPolicy(perms, () => settings), new FakeReplies()), world);
    }

    private static OperationOutcome Run(RequestPipeline pipe, EntityId who, params string[] words)
    {
        var p = KilnShaper.CommandLine.ShaperCommandLine.Parse(words, null, false, out var error) ?? throw new InvalidOperationException(error);
        return pipe.Submit(new ShaperCaller(who, "p"), new ShaperRequest(1, p.Op, null, p.Args, p.Flags)).GetAwaiter().GetResult();
    }

    [Fact]
    public void A_korean_player_hears_real_operations_in_korean_and_an_english_player_in_english()
    {
        var (pipe, _) = Pipeline();
        using (ShaperLocale.Scope(WithKorean())) // a dedicated server: its own language is en-us
        {
            Assert.True(pipe.SetLanguage(Ada, "ko-KR"));

            Assert.Equal("모서리 1을(를) 0, 0, 0에 지정했습니다.", Run(pipe, Ada, "pos1", "0", "0", "0").Text);
            Assert.Equal("모서리 2을(를) 3, 3, 3에 지정했습니다. 선택: 상자, 4 × 4 × 4칸 (2 × 2 × 2 m), 총 64칸.",
                Run(pipe, Ada, "pos2", "3", "3", "3").Text);
            Assert.Equal("선택 영역을 위쪽으로 2칸 늘렸습니다. 선택: 상자, 4 × 6 × 4칸 (2 × 3 × 2 m), 총 96칸.",
                Run(pipe, Ada, "expand", "2", "up").Text);
            Assert.Equal("Fill 되돌림: 10칸 원래대로.", Run(pipe, Ada, "undo").Text); // "Fill": the undo entry's own label
            var nothing = Run(pipe, Ada, "redo");
            Assert.Equal(RefusalCode.Nothing, nothing.Code);
            Assert.Equal("다시 할 것이 없습니다.", nothing.Text);
            Assert.Equal("\"nope\"라는 셰이퍼 동작은 없습니다. /sh help를 입력해 보세요.", Run(pipe, Ada, "nope").Text);

            // Bo's client never said a language: the same operations answer in English, byte for byte as before.
            Assert.Equal("Corner 1 set at 0, 0, 0.", Run(pipe, Bo, "pos1", "0", "0", "0").Text);
            Assert.Equal("Corner 2 set at 3, 3, 3. Selection: box, 4 × 4 × 4 cells (2 × 2 × 2 m), 64 cells.",
                Run(pipe, Bo, "pos2", "3", "3", "3").Text);
            Assert.Equal("Grew the selection 2 cells up. Selection: box, 4 × 6 × 4 cells (2 × 3 × 2 m), 96 cells.",
                Run(pipe, Bo, "expand", "2", "up").Text);
            Assert.Equal("Undid Fill: 10 cells back as they were.", Run(pipe, Bo, "undo").Text);
            Assert.Equal("Nothing to redo.", Run(pipe, Bo, "redo").Text);
            Assert.Equal("There's no Shaper action called \"nope\". Try /sh help.", Run(pipe, Bo, "nope").Text);
        }
    }

    [Fact]
    public void Every_operation_s_name_and_usage_are_in_en_json_word_for_word()
    {
        var settings = new ShaperServerSettings();
        var registry = new OperationRegistry();
        registry.Discover(new ShaperServices(new FakeWorld(), new FakeGuard(), new FakeLocator(), () => settings, registry));
        var en = English;
        var wrong = new List<string>();
        foreach (var op in registry.All)
        {
            string key = "ops." + OperationText.KeyOf(op.Id);
            if (en.GetValueOrDefault(key + ".name") != op.DisplayName) wrong.Add($"{key}.name: \"{op.DisplayName}\"");
            if (en.GetValueOrDefault(key + ".usage") != op.Usage) wrong.Add($"{key}.usage: \"{op.Usage}\"");
            Assert.Equal(op.DisplayName, OperationText.Name(op, null));
            Assert.Equal(op.Usage, OperationText.Usage(op, "en"));
        }
        Assert.Empty(wrong);
    }

    private static readonly Regex CoreError = new(
        @"TextErrors\.\w+\(TextRef\.Of\(""(?<key>[^""]+)""(?:,[^)]*)?\),\s*""(?<english>(?:[^""\\]|\\.)*)""", RegexOptions.CultureInvariant);

    [Fact]
    public void Core_s_player_facing_errors_carry_en_json_s_english_and_answer_in_the_player_s_language()
    {
        var en = English;
        int seen = 0;
        foreach (var file in Directory.EnumerateFiles(Path.Combine(TuningTests.FindRoot(), "core"), "*.cs", SearchOption.AllDirectories))
            foreach (Match m in CoreError.Matches(string.Join("\n", File.ReadAllLines(file).Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)))))
            {
                seen++;
                string key = m.Groups["key"].Value, english = Regex.Unescape(m.Groups["english"].Value);
                Assert.True(en.TryGetValue(key, out var text), $"{key}: not in en.json");
                Assert.Equal(text, english);
            }
        Assert.True(seen >= 20, $"only {seen} core errors found");

        var bad = Assert.Throws<InvalidDataException>(() => KilnShaper.Core.Schematics.SchematicHeaders.Read(new MemoryStream(new byte[32])));
        Assert.Equal("This is not a supported Kiln blueprint.", bad.Message);
        Assert.Equal("지원되는 Kiln 설계도가 아닙니다.", OperationText.Error("ko", bad)); // the shipped ko.json
        Assert.Equal("This is not a supported Kiln blueprint.", OperationText.Error("en", bad));
        using (ShaperLocale.Scope(JsonLocale.FromJson("en-us",
            ("en", File.ReadAllText(Path.Combine(TuningTests.FindRoot(), "locales", "en.json"))),
            ("ko", """{ "errors": { "blueprint": { "not_supported": "지원하지 않는 Kiln 청사진입니다." } } }"""))))
        {
            Assert.Equal("지원하지 않는 Kiln 청사진입니다.", OperationText.Error("ko-kr", bad));
            Assert.Equal("This is not a supported Kiln blueprint.", OperationText.Error(null, bad));
        }
        Assert.Equal("plain", OperationText.Error("ko", new InvalidOperationException("plain")));
    }

    [Fact]
    public void The_protocol_mismatch_is_one_key_the_server_says_in_the_player_s_language_and_the_client_in_its_own()
    {
        Assert.Equal(English["errors.protocol_mismatch"], ShaperProtocol.MismatchText);
        using (ShaperLocale.Scope(JsonLocale.FromJson("ko-kr",
            ("en", File.ReadAllText(Path.Combine(TuningTests.FindRoot(), "locales", "en.json"))),
            ("ko", """{ "errors": { "protocol_mismatch": "버전이 다릅니다." } }"""))))
        {
            Assert.Equal("버전이 다릅니다.", ShaperProtocol.MismatchIn("ko"));
            Assert.Equal(English["errors.protocol_mismatch"], ShaperProtocol.MismatchIn(null));
            var old = ShaperProtocol.ClientGrant(new ShaperWelcome(ShaperProtocol.Version + 1, ShaperGrant.None));
            Assert.Equal("버전이 다릅니다.", old.Text); // the client: its game language
        }
    }
}
