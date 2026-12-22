using System.Buffers.Binary;
using System.IO.Compression;
using KilnShaper.Panel;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>Every shape's tile shows its shape: a Thick line drawn towards the viewer was a dot.</summary>
public sealed class ToolPictureTests
{
    [Fact]
    public void Every_shape_s_picture_is_wide_enough_to_see()
    {
        foreach (var shape in ShapeChoices.All)
        {
            var (size, left, right) = Across(ShaperPanel.ShapeThumbnail(shape));
            Assert.True(right - left >= size / 2, $"{shape.Id} {shape.Masonry}: {right - left} of {size} pixels wide");
        }
    }

    /// <summary>The picture's size and its first and last column with something in it (RGBA8, no filtering: PngEncoder).</summary>
    private static (int Size, int Left, int Right) Across(byte[] png)
    {
        int size = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)), left = size, right = 0;
        int at = 8 + 25, length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(at)); // after the signature and IHDR: IDAT
        using var zlib = new ZLibStream(new MemoryStream(png, at + 8, length), CompressionMode.Decompress);
        var row = new byte[1 + size * 4];
        for (int y = 0; y < size; y++)
        {
            zlib.ReadExactly(row);
            for (int x = 0; x < size; x++)
                if (row[1 + x * 4 + 3] != 0) { left = Math.Min(left, x); right = Math.Max(right, x); }
        }
        return (size, left, right);
    }
}
