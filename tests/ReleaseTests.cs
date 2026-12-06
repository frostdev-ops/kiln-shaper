using Xunit;

namespace KilnShaper.Tests;

/// <summary>s6-adopt item 6: Kiln Shaper 1.0.0, released with Kiln 32.17 and built from its public SDK feed; hotfix-101: 1.0.1; 1.1.0: perf, curves, objects, hands-on props; s8-1218: 1.2.0 on Kiln 32.18 (Ctrl evade hold, bulk writes, filled containers kept, template families, no size limit); 1.2.1: top-down drain; 1.3.0: whole-stroke undo, tool picks; 1.3.1: floating-bit cleanup; 1.3.2: Tab hold; 1.3.3: building paint 0.</summary>
public sealed class ReleaseTests
{
    private static string Root => TuningTests.FindRoot();

    [Fact]
    public void Shaper_is_version_1_3_3_and_needs_Kiln_32_18()
    {
        string project = File.ReadAllText(Path.Combine(Root, "KilnShaper.csproj"));
        Assert.Contains("<Version>1.3.3</Version>", project);
        // With the 32.18 adapters (any SDK newer than 32.17) the manifest needs Kiln 32.18; until the 32.18 feed is
        // published the build is on the 32.17 SDK, runs on 32.17 and says so (the tests load it in Kiln.TestKit 32.17).
        Assert.Contains("<ShaperMinKiln Condition=\"'$(ShaperKiln3218)' == 'true'\">0.2.0-dev.32.18</ShaperMinKiln>", project);
        string minimum = project.Contains("<Project Sdk=\"Kiln.Sdk/0.2.0-dev.32.17\">") ? "0.2.0-dev.32.17" : "0.2.0-dev.32.18";
        Assert.Equal(new Version(1, 3, 3, 0), typeof(Server.ShaperServer).Assembly.GetName().Version);
        foreach (var built in Directory.EnumerateFiles(Path.Combine(Root, "bin"), "kiln.mod.json", SearchOption.AllDirectories))
        {
            string manifest = File.ReadAllText(built);
            Assert.Contains("\"version\": \"1.3.3\"", manifest);
            Assert.Contains($"\"kiln\": \">={minimum}\"", manifest);
        }
        // The newest released entry (an "## Unreleased" section for what is merged but not shipped may sit above it).
        Assert.StartsWith("## 1.3.3", File.ReadAllLines(Path.Combine(Root, "CHANGELOG.md"))
            .First(l => l.StartsWith("## ", StringComparison.Ordinal) && !l.StartsWith("## Unreleased", StringComparison.Ordinal)));
    }

    [Fact]
    public void It_builds_from_Kiln_32_18_s_public_SDK_feed_with_the_32_18_adapters_on()
    {
        // s8-1218: 1.2.0 builds from Kiln 0.2.0-dev.32.18's published feed, so the 32.18 adapters are on (ShaperKiln3218).
        string config = File.ReadAllText(Path.Combine(Root, "nuget.config"));
        Assert.Contains("https://frostdev.io/kiln/downloads/0.2.0-dev.32.18/sdk/feed/index.json", config);
        string project = File.ReadAllText(Path.Combine(Root, "KilnShaper.csproj"));
        Assert.Contains("<Project Sdk=\"Kiln.Sdk/0.2.0-dev.32.18\">", project);
        // review: the four thin adapters (Tab suggestions, the hand read, chest-policy undo, prop sizes) compile only with
        // KILN_3217; without it 1.0.0 builds and passes on the 32.17 SDK with every one of them quietly off.
        Assert.Matches(@"<DefineConstants>[^<]*\bKILN_3217\b[^<]*</DefineConstants>", project);
        Assert.Contains("<DefineConstants Condition=\"'$(ShaperKiln3218)' == 'true'\">$(DefineConstants);KILN_3218</DefineConstants>", project);
        Assert.Contains("<ShaperKiln3218 Condition=\"'$(ShaperKiln3218)' == '' and '$(KilnSdkVersion)' == '0.2.0-dev.32.17'\">false</ShaperKiln3218>", project);
        Assert.Contains("Include=\"Kiln.TestKit\" Version=\"0.2.0-dev.32.18\"",
            File.ReadAllText(Path.Combine(Root, "tests", "KilnShaper.Tests.csproj")));
    }

    [Fact]
    public void No_shipped_or_public_file_names_a_folder_on_the_builder_s_machine()
    {
        // the needles are split so this file does not match itself
        string[] needles = ["/mnt" + "/", "/home" + "/"];
        string[] skip = ["bin", "obj", ".git", "dist", "TestResults"];
        var files = Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(Root, f).Split(Path.DirectorySeparatorChar).Any(skip.Contains))
            .Where(f => Path.GetExtension(f) is ".cs" or ".csproj" or ".config" or ".json" or ".md" or ".props" or ".targets" or ".txt");
        var hits = files.Where(f => needles.Any(File.ReadAllText(f).Contains)).Select(f => Path.GetRelativePath(Root, f)).ToArray();
        Assert.Empty(hits);
    }
}
