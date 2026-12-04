using System.Buffers.Binary;
using System.Numerics;
using Kiln;
using KilnShaper.Preview;
using Xunit;
namespace KilnShaper.Tests;
public sealed class PanelPreviewTests
{
    internal static byte[] Page(int retained = 2, int offset = 0, int count = 1, int total = 2, int sizeX = 1)
    {
        var b = new byte[48 + count * 6];
        int[] h = [0x3153464b, 10, 20, 30, sizeX, 1, 1, total, retained, offset, count, 0];
        for (var i = 0; i < h.Length; i++) BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(i * 4), h[i]);
        for (var i = 0; i < count; i++) { b[48 + i * 6 + 4] = 3 | (1 << 3); b[48 + i * 6 + 5] = 1; }
        return b;
    }
    internal static SurfaceEnvelope Envelope(int page, byte[] data, uint id = 8, int pages = 2) =>
        new(id, page, pages, .5, new(100, 200, 300), PreviewColour.Added, data);
    [Fact] public void Pages_assemble_out_of_order_and_only_publish_when_complete()
    {
        var p = new SurfacePreview(); p.Begin(8);
        Assert.True(p.Accept(Envelope(1, Page(offset: 1)))); Assert.False(p.Complete); Assert.Empty(p.Faces);
        Assert.True(p.Accept(Envelope(0, Page()))); Assert.True(p.Complete); Assert.Equal(2, p.Faces.Count);
        Assert.Equal(new Vector3(5, 10.5f, 15), p.Faces[0].Corner);
        Assert.Equal(new WorldPosition(100, 200, 300), p.Origin);
    }
    [Fact] public void Old_duplicate_overlapping_and_inconsistent_pages_are_rejected()
    {
        var p = new SurfacePreview(); p.Begin(8);
        Assert.False(p.Accept(Envelope(0, Page(), id: 7))); Assert.True(p.Accept(Envelope(0, Page())));
        Assert.False(p.Accept(Envelope(0, Page()))); Assert.False(p.Accept(Envelope(1, Page())));
        Assert.False(p.Accept(Envelope(1, Page(offset: 1)) with { CellSize = 1 }));
        Assert.True(p.Accept(Envelope(1, Page(offset: 1))));
        p.Clear(); Assert.False(p.Accept(Envelope(0, Page()))); Assert.Empty(p.Faces);
    }
    [Fact] public void Malformed_pages_and_oversized_counts_never_publish()
    {
        var p = new SurfacePreview(); p.Begin(8);
        Assert.False(p.Accept(Envelope(0, [1, 2, 3])));
        Assert.False(p.Accept(Envelope(0, Page()) with { CellSize = double.NaN }));
        Assert.False(p.Accept(Envelope(0, Page()) with { Origin = new(double.PositiveInfinity, 0, 0) }));
        Assert.False(p.Accept(Envelope(0, Page(50_001, total: 50_001, sizeX: 10_000))));
        Assert.False(p.Accept(Envelope(0, Page()) with { Pages = int.MaxValue })); Assert.Empty(p.Faces);
    }
    [Fact] public void Empty_surface_is_a_complete_preview()
    {
        var p = new SurfacePreview(); p.Begin(8);
        Assert.True(p.Accept(Envelope(0, Page(0, count: 0, total: 0), pages: 1)));
        Assert.True(p.Complete); Assert.Empty(p.Faces);
    }
    [Theory] [InlineData(0, 0)] [InlineData(1, 1)] [InlineData(2, 2)] [InlineData(100, 2)]
    public void Fallback_is_bounded_every_frame(int budget, int expected)
    {
        var p = new SurfacePreview(); p.Begin(8); p.Accept(Envelope(0, Page(2, count: 2), pages: 1));
        var a = new List<WorldFace>(); Assert.Equal(expected, p.Fallback(budget, a.Add)); Assert.Equal(expected, a.Count);
        var b = new List<WorldFace>(); p.Fallback(budget, b.Add); Assert.Equal(a, b);
    }
    [Fact] public void Intent_colours_are_green_red_blue_and_yellow()
    {
        var add = SurfacePreview.Colour(PreviewColour.Added); Assert.True(add.G > add.R && add.G > add.B);
        var remove = SurfacePreview.Colour(PreviewColour.Removed); Assert.True(remove.R > remove.G && remove.R > remove.B);
        var paint = SurfacePreview.Colour(PreviewColour.Repainted); Assert.True(paint.B > paint.G && paint.B > paint.R);
        var overlap = SurfacePreview.Colour(PreviewColour.Overlap); Assert.True(overlap.R > overlap.B && overlap.G > overlap.B);
    }
}
