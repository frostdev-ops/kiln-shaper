using System.Text.RegularExpressions;
using KilnShaper.Protocol;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>One word per thing: the words a player no longer meets in Shaper, per language, and the texts that have to stay as
/// they are.</summary>
public sealed class WordsTests
{
    private static Dictionary<string, string> Texts(string language) =>
        JsonLocale.Parse(File.ReadAllText(Path.Combine(TuningTests.FindRoot(), "locales", language + ".json")));

    // An old word, and the keys that may keep it: usage lines and lists of what can be typed, and choosing props or chests.
    private static readonly (string Word, string[] May)[] English =
    [
        (@"mak(e|es|ing) (the |this |a )?change", []),
        (@"appl(y|ies|ied|ying)", ["*.usage"]),
        (@"selections?", ["*.usage", "chat.*"]),
        (@"select(s|ed|ing)?", ["*.usage", "chat.*", "props.*", "chests.panel.*"]),
        (@"clipboard", []),
        (@"spheres?", ["*.usage", "chat.*", "ops.sel.pick_shape"]),
        (@"site", ["*.usage", "chat.*", "*_typed"]),
        (@"sampl(e|es|ed|ing)", ["*.usage"]),
        (@"cancel(s|l?ed|l?ing)?", ["chat.*", "*_typed", "panel.blueprints.conflict_cancel"]), // a change is stopped
    ];

    private static readonly (string Word, string[] May)[] Korean =
    [
        ("선택 영역", []), ("클립보드", []), ("미리 보기", []), ("세계", []), ("강도", []), ("물체", []), ("부지", []), ("추출", []),
        ("소속 그룹", []), ("권한 그룹", []), ("새로 고침", []), ("반경", []), ("구체", []), ("선택기", []),
    ];

    // What only a typed command answers; everything else can stand in the panel or a toast after a click.
    private static readonly string[] Typed =
    [
        "*.usage", "chat.*", "commands.*", "*_typed", "plan.ops.bad_action", "errors.unknown_action", "tools.curve.none_yet", "tools.curve.bad_size",
        "ops.arch.bad_*", "ops.wedge.bad_*", "ops.line.bad_ends", "ops.smooth.bad_fragments", "ops.clearcube.bad_a*", "ops.clearcube.where_are_you",
        "ops.brush.bad_ray", "ops.brush.bad_at", "ops.brush.unknown_*", "ops.brush.too_many_numbers", "ops.fill.say_radius", "ops.kept.more",
        "ops.kept.release_hint", "ops.release.which", "ops.release.no_such_area", "ops.release.look_first", "ops.polygon.status_none",
        "ops.survival.usage_hint", "ops.wand.mode_on", "ops.materials.no_water", "share.library.confirm_command",
        // how to get the items, and the owner's own words for T
        "ops.items.shaper_wand.source", "ops.items.shaper_brush.*", "toasts.mode_key_needs_wand", "toasts.kiln_too_old",
    ];

    private static bool Any(string[] globs, string key) =>
        globs.Any(g => Regex.IsMatch(key, "^" + Regex.Escape(g).Replace(@"\*", ".*") + "$", RegexOptions.CultureInvariant));

    [Fact]
    public void No_text_uses_a_word_the_plan_took_out()
    {
        var en = Texts("en");
        var old = English.SelectMany(w => en.Where(t => !Any(w.May, t.Key) &&
                Regex.IsMatch(t.Value, @"\b(" + w.Word + @")\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            .Select(t => $"en {t.Key}: {t.Value}"));
        var ko = Texts("ko");
        old = old.Concat(Korean.SelectMany(w => ko.Where(t => !Any(w.May, t.Key) && t.Value.Contains(w.Word, StringComparison.Ordinal))
            .Select(t => $"ko {t.Key}: {t.Value}")));
        Assert.Empty(old);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ko")]
    public void No_text_has_a_long_dash(string language) =>
        Assert.Empty(Texts(language).Where(t => t.Value.IndexOfAny(['—', '–']) >= 0).Select(t => $"{t.Key}: {t.Value}"));

    [Theory]
    [InlineData("en")]
    [InlineData("ko")]
    public void Only_answers_to_a_typed_command_tell_a_player_what_to_type(string language)
    {
        var command = new Regex(@"(?<![:/\w])//?[a-z][a-z-]*\b|\b[a-z_]+=[a-z0-9<]|(?<!\S)-[pt]\b", RegexOptions.CultureInvariant);
        Assert.Empty(Texts(language).Where(t => !Any(Typed, t.Key) && command.IsMatch(t.Value)).Select(t => $"{t.Key}: {t.Value}"));
    }

    [Fact]
    public void The_word_guard_sees_the_old_words()
    {
        Assert.Contains(English, w => Regex.IsMatch("Make change", @"\b(" + w.Word + @")\b", RegexOptions.IgnoreCase));
        Assert.True(Any(["*.usage"], "ops.site.usage"));
        Assert.False(Any(["*_typed"], "errors.no_selection"));
    }

    [Fact]
    public void Korean_has_every_text_english_has()
    {
        var ko = Texts("ko");
        Assert.Empty(Texts("en").Keys.Where(k => !ko.ContainsKey(k)).Order(StringComparer.Ordinal));
    }

    // A 1.7.2 server sends these as finished sentences, and the panel finds them by its own copy (ShaperPanel.WithoutKept,
    // TuningPanel): another wording here would leave them in the answer.
    [Theory]
    [InlineData("ops.objects.full_kept_one", "{0:N0} container with items stayed where it is: removing it destroys its items.", "아이템이 든 수납함 {0:N0}개를 제자리에 두었습니다. 제거하면 안의 아이템이 사라집니다.")]
    [InlineData("ops.objects.unchecked_kept_one", "{0:N0} object stayed where it is: Shaper can't check it for items right now.", "오브젝트 {0:N0}개를 제자리에 두었습니다. 셰이퍼가 지금 아이템이 들었는지 확인할 수 없습니다.")]
    [InlineData("ops.objects.remove_anyway_one", "To remove it anyway: {0}", "그래도 제거하려면: {0}")]
    [InlineData("tuning.ops.saved", "Tool settings saved. Players receive them within a second.", "도구 설정을 저장했으며 플레이어에게 1초 안에 전달됩니다.")]
    // the owner's own words
    [InlineData("toasts.mode_key_needs_wand", "Hold the Shaper Wand or the Shaper Brush to use Shaper mode. Type //wand to get a wand.", null)]
    public void A_sentence_an_older_server_sends_and_the_owners_own_stay_as_they_are(string key, string english, string? korean)
    {
        Assert.Equal(english, Texts("en")[key]);
        if (korean is not null) Assert.Equal(korean, Texts("ko")[key]);
    }
}
