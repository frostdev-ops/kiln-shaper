using Xunit;

namespace KilnShaper.Tests;

/// <summary>s6-adopt item 6: Kiln Shaper 1.0.0, released with Kiln 32.17 and built from its public SDK feed; hotfix-101: 1.0.1; 1.1.0: perf, curves, objects, hands-on props; s8-1218: 1.2.0 on Kiln 32.18 (Ctrl evade hold, bulk writes, filled containers kept, template families, no size limit); 1.2.1: top-down drain; 1.3.0: whole-stroke undo, tool picks; 1.3.1: floating-bit cleanup; 1.3.2: Tab hold; 1.3.3: building paint 0; 1.4.0: Kiln 32.23, shipped as one .kiln package; 1.4.1: the tool window stays where the player put it (Nexus 484); 1.5.0: survival costs, //path, //clearcube, wand gate, smooth ghost-voxel fix, and blueprint terrain=no; 1.5.1: T without the wand says to hold it. 1.5.2 includes GitHub updates and the pasted loot setting. 1.6.0: building on slopes, Paint and Blueprints; 1.6.1: ring text follows Kiln's Text size; 1.7.0: groups in the tool ring; 1.7.1: the side panel fits, and Shift+F2 shows or hides it; 1.7.2: lighter brushes; 1.8.0: the whole mod gone through, easier tools, zones stop ground changes; 1.8.1: brushes lie on slopes and walls; 1.9.0: eight Shaper Brushes, each with its own setup, and a circle on the ground itself; 1.9.1: a Delete button for blueprints on this PC, and the switch for protected objects on the Blueprints card; 1.10.0: a block grid in the marked area; 1.11.0: Blueprints line up with the last piece, and typed answers say where the area starts; 1.11.1: the Props card's buttons belong to the page they are on; 1.11.2: big objects are aimed at by their body; 1.12.0: a preview on the marked corner, fine turns for props, the line where an area meets the ground; 1.12.1: invisible walls at their real size.</summary>
public sealed class ReleaseTests
{
    private static string Root => TuningTests.FindRoot();

    [Fact]
    public void Shaper_is_version_1_14_0_and_needs_Kiln_33_7()
    {
        string project = File.ReadAllText(Path.Combine(Root, "KilnShaper.csproj"));
        Assert.Contains("<Version>1.14.0</Version>", project);
        // The model measurement API needs Kiln 33.7.
        Assert.Contains("<ShaperMinKiln>0.2.0-dev.33.7</ShaperMinKiln>", project);
        Assert.Equal(new Version(1, 14, 0, 0), typeof(Server.ShaperServer).Assembly.GetName().Version);
        var manifests = Directory.GetFiles(Path.Combine(Root, "bin"), "kiln.mod.json", SearchOption.AllDirectories);
        Assert.NotEmpty(manifests);
        foreach (var built in manifests)
        {
            string manifest = File.ReadAllText(built);
            using var document = System.Text.Json.JsonDocument.Parse(manifest);
            var root = document.RootElement;
            Assert.Equal("https://www.nexusmods.com/enshrouded/mods/484", root.GetProperty("url").GetString());
            var updates = root.GetProperty("updates");
            Assert.Equal("github", updates.GetProperty("provider").GetString());
            Assert.Equal("frostdev-ops/kiln-shaper", updates.GetProperty("repository").GetString());
            Assert.Equal("kiln-shaper-{version}.zip", updates.GetProperty("asset").GetString());
            var writes = root.GetProperty("writes").EnumerateArray().Select(x => x.GetString()).ToArray();
            Assert.Contains("CurrentTransform", writes);
            Assert.Contains("RandomLootContainer", writes);
            Assert.Equal("1.14.0", root.GetProperty("version").GetString());
            Assert.Equal(">=0.2.0-dev.33.7", root.GetProperty("dependencies").GetProperty("kiln").GetString());
        }
        // The newest released entry (an "## Unreleased" section for what is merged but not shipped may sit above it).
        Assert.StartsWith("## 1.14.0", File.ReadAllLines(Path.Combine(Root, "CHANGELOG.md"))
            .First(l => l.StartsWith("## ", StringComparison.Ordinal) && !l.StartsWith("## Unreleased", StringComparison.Ordinal)));
    }

    [Fact]
    public void It_builds_from_Kiln_33_7_s_public_SDK_feed_with_every_call_compiled_in()
    {
        string config = File.ReadAllText(Path.Combine(Root, "nuget.config"));
        Assert.Contains("https://frostdev.io/kiln/downloads/0.2.0-dev.33.7/sdk/feed/index.json", config);
        string project = File.ReadAllText(Path.Combine(Root, "KilnShaper.csproj"));
        Assert.Contains("<Project Sdk=\"Kiln.Sdk/0.2.0-dev.33.7\">", project);
        // One SDK, one code: a version switch that is off leaves a feature out without a word.
        Assert.DoesNotContain("DefineConstants", project);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(Root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => File.ReadAllText(f).Contains("#if KILN_", StringComparison.Ordinal)).Select(Path.GetFileName));
        Assert.Contains("Include=\"Kiln.TestKit\" Version=\"0.2.0-dev.33.7\"",
            File.ReadAllText(Path.Combine(Root, "tests", "KilnShaper.Tests.csproj")));
    }

    [Fact]
    public void No_shipped_or_public_file_names_a_folder_on_the_builder_s_machine()
    {
        // the needles are split so this file does not match itself
        string[] needles = ["/mnt" + "/", "/home" + "/"];
        // node_modules: never this repo's (a shared build checkout can keep another project's ignored packages there)
        string[] skip = ["bin", "obj", ".git", "dist", "TestResults", "node_modules"];
        var files = Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(Root, f).Split(Path.DirectorySeparatorChar).Any(skip.Contains))
            .Where(f => Path.GetExtension(f) is ".cs" or ".csproj" or ".config" or ".json" or ".md" or ".props" or ".targets" or ".txt");
        var hits = files.Where(f => needles.Any(File.ReadAllText(f).Contains)).Select(f => Path.GetRelativePath(Root, f)).ToArray();
        Assert.Empty(hits);
    }
}
