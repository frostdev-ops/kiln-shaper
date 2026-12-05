using KilnShaper.Operations;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>s8-1218 item 2: Kiln 32.18's undo puts a removed object back as it was, at its size and with its items
/// (prop-journal), so Shaper no longer warns that undo brings a resized object back at its usual size or a chest back empty.
/// The <c>confirm</c> gate for a chest with items stays (a lab check on 32.18 still has to show the game doesn't drop the
/// items as well, which would duplicate them on undo).</summary>
public sealed class Kiln3218UndoTests
{
    [Theory]
    [InlineData("set")]
    [InlineData("excavate")]
    [InlineData("prop-delete")]
    [InlineData("prop-move")]
    public void Removal_help_keeps_the_confirm_gate_and_says_undo_brings_the_items_back(string op)
    {
        string help = HelpOperation.ObjectHelp(op)!;
        Assert.Contains("A chest or station with items stays unless you add confirm", help);
        Assert.Contains("undo brings the items back", help);
        Assert.DoesNotContain("back empty", help);
    }

    [Theory]
    [InlineData("cut")]
    [InlineData("move")]
    public void Cut_and_move_help_keep_the_confirm_gate_and_say_undo_brings_the_items_back(string op)
    {
        string help = HelpOperation.ObjectHelp(op)!;
        Assert.Contains("A chest or station with items stays unless you add confirm", help);
        Assert.Contains("undo brings its items back", help);
        Assert.DoesNotContain("destroyed", help);
    }

    [Fact]
    public void No_shipped_text_says_undo_brings_an_object_back_empty_or_at_its_usual_size()
    {
        string root = TuningTests.FindRoot();
        string[] stale = ["back empty", "come back at its usual size", "come back at their usual size", "Undo only puts back sizes Kiln set"];
        var files = Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Append(Path.Combine(root, "README.md"));
        var hits = files.SelectMany(f => stale.Where(File.ReadAllText(f).Contains).Select(s => $"{Path.GetRelativePath(root, f)}: {s}")).ToArray();
        Assert.Empty(hits);
    }
}
