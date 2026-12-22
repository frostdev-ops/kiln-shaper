using Xunit;

namespace KilnShaper.Tests;

/// <summary>protect-scope (Wulfhram, 12-21): the Area → Curve card says how to build the road, and the "include protected"
/// switch and the refusals say where it is and that it is for one change.</summary>
public sealed class ProtectScopePanelTests
{
    [Fact]
    public void The_curve_card_and_the_switch_use_the_real_words_in_both_languages()
    {
        foreach (var lang in new[] { "en", "ko" })
        {
            foreach (var key in new[] { "panel.curve.build_heading", "panel.curve.build_note", "panel.curve.fill_it", "panel.curve.protected_note",
                         "panel.options.include_protected_once", "errors.protected.in_the_way_admin_typed" })
                Assert.NotEqual(key, ShaperLocale.In(lang, key));
            Assert.Contains(ShaperLocale.In(lang, "panel.options.more"), ShaperLocale.In(lang, "panel.curve.protected_note"));
            Assert.Contains(ShaperLocale.In(lang, "panel.options.include_protected"), ShaperLocale.In(lang, "panel.curve.protected_note"));
            Assert.Contains("-p", ShaperLocale.In(lang, "errors.protected.in_the_way_admin_typed", "X"));
            // The panel's refusal says the switch turns off after each change, as the note under it does.
            Assert.Contains(ShaperLocale.In(lang, "panel.options.include_protected_once").TrimEnd('.'), ShaperLocale.In(lang, "errors.protected.in_the_way_admin", "X"),
                StringComparison.OrdinalIgnoreCase);
            // With a brush the switch stays on, and the refusal doesn't say otherwise.
            string brush = ShaperLocale.In(lang, "errors.protected.in_the_way_admin_brush", "X");
            Assert.Contains(ShaperLocale.In(lang, "panel.options.include_protected"), brush);
            Assert.DoesNotContain(ShaperLocale.In(lang, "panel.options.include_protected_once").TrimEnd('.'), brush, StringComparison.OrdinalIgnoreCase);
        }
    }
}
