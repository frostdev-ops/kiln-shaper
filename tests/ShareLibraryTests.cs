using KilnShaper.Share;
using Xunit;
namespace KilnShaper.Tests;
public sealed class ShareLibraryTests
{
    [Fact] public void A_linked_library_root_never_exposes_or_changes_the_target()
    {
        string root = Path.Combine(Environment.GetEnvironmentVariable("SHAPER_TEST_TEMP") ?? AppContext.BaseDirectory, "library-link-" + Guid.NewGuid().ToString("N"));
        string target = root + "-target";
        try
        {
            var library = new ShareServerLibrary(target); Assert.True(library.Save("tower", ShareTests.FileBytes(), "builder").Ok);
            Directory.CreateSymbolicLink(root, target); library = new(root);
            Assert.Empty(library.List(0, 12).Items); Assert.False(library.TryLoad("tower", out _));
            Assert.False(library.Save("tower", ShareTests.FileBytes(), "builder").Ok); Assert.False(library.Delete("tower").Ok);
            Assert.True(new ShareServerLibrary(target).TryLoad("tower", out _));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root); if (Directory.Exists(target)) Directory.Delete(target, true); }
    }

    [Fact] public void Server_library_is_persistent_paged_case_insensitive_and_refuses_paths_or_bad_files()
    {
        string root = Path.Combine(Path.GetDirectoryName(typeof(ShareTests).Assembly.Location)!, "share-library-" + Guid.NewGuid().ToString("N"));
        try
        {
            var library = new ShareServerLibrary(root); var bytes = ShareTests.FileBytes();
            Assert.True(library.Save("Tower", bytes, "Builder").Ok);
            Assert.True(library.TryLoad("tower", out var read)); Assert.Equal(bytes, read);
            foreach (string name in new[] { "../escape", "a/b", "C:\\x", ".", "..", "CON", "tower.kschem", "bad\nname" }) Assert.False(library.Save(name, bytes, "Builder").Ok);
            Assert.False(library.Save("Bad", [1, 2, 3], "Builder").Ok);
            for (int i = 0; i < 30; i++) Assert.True(library.Save("hut-" + i.ToString("D2"), bytes, "Builder").Ok);
            var page = new ShareServerLibrary(root).List(12, 12); Assert.Equal(31, page.Total); Assert.Equal(12, page.Items.Count);
            Assert.All(page.Items, row => Assert.Equal("Builder", row.Author));
            File.WriteAllBytes(Path.Combine(root, "tower.kschem"), [1, 2, 3]);
            Assert.False(library.TryLoad("Tower", out _));
            Assert.True(library.Delete("Tower").Ok); Assert.False(library.TryLoad("Tower", out _));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact] public void Listing_is_cached_until_the_library_changes_and_shows_only_names_that_load()
    {
        string root = Path.Combine(Environment.GetEnvironmentVariable("SHAPER_TEST_TEMP") ?? AppContext.BaseDirectory, "library-cache-" + Guid.NewGuid().ToString("N"));
        try
        {
            var library = new ShareServerLibrary(root); var bytes = ShareTests.FileBytes();
            for (int i = 0; i < 30; i++) Assert.True(library.Save("hut_" + i.ToString("D2"), bytes, "Builder").Ok);
            int reads = library.HeaderReads;
            for (int offset = 0; offset < 30; offset += 12) Assert.Equal(30, library.List(offset, 12).Total);
            Assert.Equal(30, library.HeaderReads - reads);
            Assert.True(library.Save("tower", bytes, "Builder").Ok); Assert.Equal(31, library.List(0, 12).Total);
            Assert.True(library.Delete("tower").Ok); Assert.Equal(30, library.List(0, 12).Total);
            // A file an admin dropped in by hand with capitals cannot be loaded by its lowercase name, so it is not listed.
            File.WriteAllBytes(Path.Combine(root, "Hall.kschem"), bytes); library.Refresh();
            var all = library.List(0, 64); Assert.Equal(30, all.Total); Assert.DoesNotContain(all.Items, r => r.Name == "Hall");
            // Damaged notes about a building keep the building listed, with its header author.
            File.WriteAllText(Path.Combine(root, "hut_00.kschem.json"), "[1,2]"); library.Refresh();
            Assert.Equal(30, library.List(0, 12).Total);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
