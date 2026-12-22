using Kiln;
using KilnShaper.Client;
using KilnShaper.Panel;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Selections;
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

    /// <summary>A whole tick of the client's words: what is in the hand, the row and the strip.</summary>
    [Theory, InlineData("", ""), InlineData("shapes", "shapes.sphere"), InlineData("fill", "fill.walls"), InlineData("ground", "ground.dig"),
        InlineData("shapes", "shapes.arch"), InlineData("shapes", "shapes.line"), InlineData("area", "area.curve"), InlineData("area", "area.polygon"),
        InlineData("props", "prop"), InlineData("props", "object")]
    public void The_hint_row_and_the_strip_allocate_nothing_while_nothing_changes(string job, string variant)
    {
        using var texts = ShaperLocale.Scope(new KilnTexts());
        var session = new PanelSessionTests.Session();
        using var panel = new ShaperPanel(session) { Clock = () => 1000, EscapeToast = _ => { } };
        var outline = new AreaView(AreaForm.Outline, new CellPos[3], true);
        IShaperTool? tool = variant switch
        {
            "area.curve" => new CurveTool(session),
            "area.polygon" => new OutlineTool(session, () => outline),
            "prop" or "object" => PropTool(variant == "object"),
            _ => null,
        };
        PropsPlacementTool PropTool(bool held)
        {
            var server = new PropsClientTests.Session();
            var model = new PropsClientModel(server, action => action()) { Tool = new(PropsCatalogueTests.Chair) };
            if (held)
            {
                model.SendWalls(new(4.8, 2.2, 3), 5);
                server.Answer(1, "props-walls", new ShaperArgs().Set(PropLook.Key,
                    new PropLook(10, "Wooden chair", PropsCatalogueTests.Chair, new(5, 2, 3), System.Numerics.Quaternion.Identity, 1, 123).Encode()));
                Assert.Null(model.PickUp(copy: true));
            }
            return new(model, server, _ => true);
        }
        if (job.Length > 0 && tool is null) Assert.True(panel.Choose(job, variant));
        int seen = 0;
        Assert.Equal(0, Least(() =>
        {
            var hand = panel.Hold(tool);
            seen += ShaperHud.ModeRow(hand, session.Selection, true, EscapeStep.Disarm).Hints.Count + panel.StripNow().Name.Length;
        }));
        Assert.True(seen > 0);
    }

    [Theory, InlineData("fill", "fill.set"), InlineData("shapes", "shapes.wedge"), InlineData("copy", "copy.move"), InlineData("ground", "ground.add"),
     InlineData("area", null), InlineData("history", null)]
    public void The_card_s_title_foot_and_options_allocate_nothing_while_nothing_changes(string job, string? variant)
    {
        using var r = new ToolCardTests.Rig();
        using var texts = ShaperLocale.Scope(new KilnTexts());
        r.Panel.ModeChanged(true);
        r.Panel.SetIncludeProtected(true);
        Assert.True(variant is null ? r.Panel.OpenJob(job) : r.Panel.Choose(job, variant));
        if (!r.Panel.IsOpen) r.Panel.OpenToolSettings();
        r.Panel.Tick();
        var font = new CardFooterTests.Font();
        int seen = 0;
        Assert.Equal(0, Least(() =>
        {
            var (caption, title) = r.Panel.CardTitle();
            seen += caption.Length + title.Length + (r.Panel.HeaderToWorld(false)?.Length ?? 0) + r.Panel.FooterLayout(672, 1, 1, font).Parts.Length;
            if (r.Panel.CurrentVariant is { } v) seen += r.Panel.OptionsOn(v).Count;
            if (r.Panel.PickedSide is not null) seen++;
        }));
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
