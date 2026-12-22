using KilnShaper.Client;
using KilnShaper.Panel;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>audit-ring: what the ring, the tool strip and the card read every frame allocates nothing once it is warm.</summary>
public sealed class PanelAllocationTests
{
    /// <summary>The mod's texts as Kiln answers them: a text without placeholders is the same string every time (Kiln keeps each
    /// language's lookup order; the tests' own reader makes it again for every text), a filled one is made anew.</summary>
    private sealed class KilnTexts : ITextSource
    {
        private readonly JsonLocale files = JsonLocale.Beside(typeof(ShaperLocale).Assembly);
        private readonly Dictionary<string, string> plain = new(StringComparer.Ordinal);
        public string Text(string key, object?[] args)
        {
            if (args.Length > 0) return files.Text(key, args);
            if (!plain.TryGetValue(key, out var text)) plain[key] = text = files.Text(key, args);
            return text;
        }
        public string TextIn(string language, string key, object?[] args) => files.TextIn(language, key, args);
    }

    /// <summary>The least a window of <paramref name="frames"/> frames allocated (a parallel JIT or a cache refill can hit one window).</summary>
    private static long Least(Action frame, int frames = 200)
    {
        for (int i = 0; i < 50; i++) frame();
        long least = long.MaxValue;
        for (int w = 0; w < 5; w++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < frames; i++) frame();
            least = Math.Min(least, GC.GetAllocatedBytesForCurrentThread() - before);
        }
        return least;
    }

    [Fact] public void The_rings_section_names_and_rights_allocate_nothing()
    {
        using var texts = ShaperLocale.Scope(new KilnTexts());
        var grant = new PanelSessionTests.Session().Grant;
        int seen = 0;
        Assert.Equal(0, Least(() =>
        {
            for (int s = 0; s < ShaperJobs.Ring.Count; s++)
            {
                var j = ShaperJobs.Ring[s];
                if (ShaperJobs.Allowed(j, grant)) seen++;
                seen += j.RingTitle.Length + j.Description.Length;
            }
        }));
        Assert.True(seen > 0);
    }

    [Theory, InlineData("shapes", "shapes.sphere"), InlineData("shapes", "shapes.cyl"), InlineData("fill", "fill.clearcube"), InlineData("ground", "ground.dig"),
        InlineData("fill", "fill.walls"), InlineData("copy", "copy.paste")]
    public void The_tool_strips_words_allocate_nothing(string job, string variant)
    {
        using var texts = ShaperLocale.Scope(new KilnTexts());
        using var panel = new ShaperPanel(new PanelSessionTests.Session()) { Clock = () => 1000, EscapeToast = _ => { } };
        Assert.True(panel.Choose(job, variant));
        int seen = 0;
        // the client's tick, then the frame
        Assert.Equal(0, Least(() => { panel.Hold(); var (title, settings) = panel.StripText(); seen += title.Length + settings.Length; }));
        Assert.True(seen > 0);
    }

    [Fact] public void The_rings_pointer_allocates_nothing()
    {
        using var texts = ShaperLocale.Scope(new KilnTexts());
        using var panel = new ShaperPanel(new PanelSessionTests.Session()) { Clock = () => 1000, EscapeToast = _ => { } };
        panel.TabDown(); panel.TabUp();
        float x = 900;
        Assert.Equal(0, Least(() => { x = x > 1100 ? 900 : x + 1; panel.RingPointerInput(1920, 1080, new(x, 420), false); }));
    }
}
