using Kiln;
using KilnShaper.Protocol;
using Xunit;
namespace KilnShaper.Tests;
public sealed class PanelAssemblerTests
{
    private static ShaperPreviewPage Page(int number, int offset = 0) =>
        new(8, number, 2, .5, default, PreviewKind.Added, PanelPreviewTests.Page(offset: offset));
    [Fact] public void Overlapping_offsets_are_not_a_finished_preview()
    {
        var a = new PreviewAssembler(); Assert.Null(a.Add(Page(0), out _));
        Assert.Null(a.Add(Page(1), out var error)); Assert.NotNull(error);
    }
    [Fact] public void Grid_metadata_must_match_the_first_page()
    {
        var a = new PreviewAssembler(); a.Add(Page(0), out _);
        Assert.Null(a.Add(Page(1, 1) with { CellSize = 1 }, out var error)); Assert.NotNull(error);
    }
    [Fact] public void Budget_is_capped_before_a_finished_preview_is_published()
    {
        var a = new PreviewAssembler();
        Assert.Null(a.Add(Page(0) with { Pages = 1, Data = PanelPreviewTests.Page(50_001, total: 50_001, sizeX: 10_000) }, out var error));
        Assert.NotNull(error);
    }
    [Fact] public void Clear_starts_a_new_request_number_space()
    {
        var a = new PreviewAssembler(); a.Add(Page(0) with { Id = 99 }, out _); a.Clear();
        a.Add(Page(0), out _); Assert.NotNull(a.Add(Page(1, 1), out _));
    }
}
