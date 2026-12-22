using System.Text;
using Kiln;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

public sealed class BrushHelpTests
{
    private readonly OperationRegistry registry = new();
    private readonly ShaperServices services;
    private readonly FakeWorld world = new();
    private readonly EntityId player = new(5);

    public BrushHelpTests()
    {
        services = new(world, new FakeGuard(), new FakeLocator(), () => new ShaperServerSettings(), registry);
        registry.Discover(services);
        ShaperStubs.RegisterMissing(registry);
        // Representative usage keeps help paging independent of which feature lanes have landed.
        registry.Register(new HelpTestOperation("brush", " <add|dig> [falloff=none|linear|smooth]", ShaperTabs.Brush));
    }

    private Task<OperationOutcome> Help(string? topic = null, int page = 1, ShaperTabs tabs = ShaperTabs.All)
    {
        var args = new ShaperArgs().Set("page", page);
        if (topic is not null) args.Set("#0", topic);
        var grant = new ShaperGrant(true, true, "admin", tabs, 4_000_000, 0, 0, false, true, true, true, true, false, 64, "Ready");
        var ctx = new OperationContext(new(player, "tester"), new(1, "help", null, args, RequestFlags.None, 0),
            new(player), world, grant, null, null, null, default, services);
        return new HelpOperation(services).RunAsync(ctx);
    }

    [Fact]
    public async Task Every_action_is_in_a_group_and_every_page_fits_in_chat()
    {
        // Full build: every real action (s1's fill and wand, M11's clipboard and schem, M8's tuning...) has a group.
        var overview = await Help();
        Assert.InRange(Encoding.UTF8.GetByteCount(overview.Text), 1, 600);
        Assert.Equal(1, overview.Data!.GetInt("pages"));
        var shown = new StringBuilder();
        foreach (string group in new[] { "select", "fill", "brushes", "clipboard", "blueprints", "props", "zones", "history", "chests", "tuning", "settings" })
        {
            var first = await Help(group);
            Assert.True(first.Ok, group + ": " + first.Text);
            for (int page = 1; page <= first.Data!.GetInt("pages"); page++)
            {
                var result = await Help(group, page);
                Assert.True(result.Ok, result.Text);
                Assert.InRange(Encoding.UTF8.GetByteCount(result.Text), 1, 900);
                shown.Append(result.Text).Append('\n');
            }
        }
        string all = shown.ToString();
        foreach (var op in registry.All.Where(o => !o.Id.Contains('.') && o.Id != "help" && !registry.IsStub(o.Id)))
            Assert.True(all.Contains("/sh " + op.Usage.Split(' ')[0], StringComparison.Ordinal), op.Id + " is in no help group");
        string fill = (await Help("fill")).Text;
        Assert.InRange(fill.IndexOf("/sh fill ", StringComparison.Ordinal), 0, fill.IndexOf("/sh sphere ", StringComparison.Ordinal));
        Assert.Contains("/sh wand", (await Help("select")).Text);
    }

    [Fact]
    public async Task Overview_is_short_grouped_and_puts_marking_first()
    {
        var result = await Help();
        Assert.True(result.Ok, result.Text);
        Assert.InRange(Encoding.UTF8.GetByteCount(result.Text), 1, 900);
        string[] groups = ["Mark area", "Fill and shape", "Brushes", "Copy and paste", "Blueprints", "Props", "Zones", "History"];
        int previous = -1;
        foreach (string group in groups)
        {
            int position = result.Text.IndexOf(group, StringComparison.Ordinal);
            Assert.True(position > previous, result.Text);
            previous = position;
        }
        Assert.Contains("/sh help select", result.Text);
        Assert.Contains("//", result.Text);
    }

    [Fact]
    public async Task Selection_and_action_help_are_reachable_without_unrelated_usage()
    {
        var select = await Help("select");
        Assert.True(select.Ok, select.Text);
        Assert.Contains("/sh pos1", select.Text);
        Assert.DoesNotContain("/sh sphere", select.Text);
        var brush = await Help("brush");
        Assert.Contains("/sh brush <add|dig", brush.Text);
        Assert.Contains("falloff", brush.Text);
        Assert.InRange(Encoding.UTF8.GetByteCount(brush.Text), 1, 900);
    }

    [Fact]
    public async Task Growing_group_help_pages_every_action_without_clipping()
    {
        for (int i = 0; i < 40; i++) registry.Register(new HelpTestOperation("help-test-" + i, " <material> " + new string('x', 40)));
        var all = new StringBuilder();
        int page = 1, pages = 1;
        do
        {
            var result = await Help("fill", page);
            Assert.True(result.Ok, result.Text);
            Assert.InRange(Encoding.UTF8.GetByteCount(result.Text), 1, 900);
            Assert.Equal(page, result.Data!.GetInt("page"));
            pages = result.Data.GetInt("pages");
            if (page < pages) Assert.Contains($"/sh help fill {page + 1}", result.Text);
            all.Append(result.Text);
        } while (++page <= pages);
        Assert.True(pages > 1);
        for (int i = 0; i < 40; i++) Assert.Contains("/sh help-test-" + i + " <material>", all.ToString());
        Assert.Empty(world.Reads);
        world.AssertUntouched();
    }

    [Fact]
    public async Task New_clipboard_and_schematic_actions_stay_in_their_own_groups_and_do_not_grow_the_overview()
    {
        string before = (await Help()).Text;
        foreach (string id in new[] { "copy", "cut", "paste", "rotate", "flip" })
            registry.Register(new HelpTestOperation(id, " <settings>", ShaperTabs.Clipboard));
        registry.Register(new HelpTestOperation("schem", " <save|load|list|delete> [name]", ShaperTabs.Schematics));
        Assert.Equal(before, (await Help()).Text);
        var clipboard = await Help("clipboard");
        Assert.Contains("/sh copy", clipboard.Text);
        Assert.Contains("/sh flip", clipboard.Text);
        Assert.DoesNotContain("/sh schem", clipboard.Text);
        var schematics = await Help("schematics");
        Assert.Contains("/sh schem <save|load|list|delete>", schematics.Text);
        Assert.DoesNotContain("/sh paste", schematics.Text);
    }

    [Fact]
    public async Task One_long_unicode_usage_is_paged_on_utf8_boundaries()
    {
        string usage = string.Concat(Enumerable.Repeat("\U00020000é", 800));
        registry.Register(new HelpTestOperation("unicode", usage));
        var first = await Help("unicode");
        Assert.True(first.Ok);
        int pages = first.Data!.GetInt("pages");
        Assert.True(pages > 1);
        for (int page = 1; page <= pages; page++)
        {
            var result = await Help("unicode", page);
            Assert.InRange(Encoding.UTF8.GetByteCount(result.Text), 1, 900);
            Assert.DoesNotContain('�', result.Text);
            Assert.Equal(result.Text, new UTF8Encoding(false, true).GetString(Encoding.UTF8.GetBytes(result.Text)));
        }
    }

    [Fact]
    public async Task Unknown_topics_bad_pages_and_hidden_tabs_have_plain_refusals()
    {
        Assert.Equal(RefusalCode.BadArguments, (await Help("not-a-topic")).Code);
        Assert.Equal(RefusalCode.BadArguments, (await Help("select", 999)).Code);
        Assert.Equal(RefusalCode.BadArguments, (await Help("select", 0)).Code);
        Assert.Equal(RefusalCode.TabNotAllowed, (await Help("brush", tabs: ShaperTabs.Select)).Code);
        Assert.DoesNotContain("Brushes", (await Help(tabs: ShaperTabs.Select)).Text);
    }

    [ShaperDiscoveryIgnore]
    private sealed class HelpTestOperation(string id, string suffix, ShaperTabs tab = ShaperTabs.Shape) : ShaperOperation
    {
        public override string Id => id;
        public override string DisplayName => id;
        public override string Usage => id + suffix;
        public override ShaperTabs Tab => tab;
        public override OperationTraits Traits => OperationTraits.Read;
        public override Task<OperationOutcome> RunAsync(OperationContext ctx) => Done("Unused");
    }
}
