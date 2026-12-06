using Kiln;

namespace KilnShaper.Tuning;

/// <summary>A curated hammer entry. Base sizes are cells; Kiln revalidates against the game's table on each start.</summary>
public sealed record ScaledShapeDefinition(string Key, string Of, int Scale, int SizeX, int SizeY, int SizeZ);
public static class ScaledShapes
{
    public static IReadOnlyList<ScaledShapeDefinition> Definitions { get; } = Make();
    private static IReadOnlyList<ScaledShapeDefinition> Make()
    {
        var list = new List<ScaledShapeDefinition>();
        Add("block-05m", "blueprint_voxel_block_05m", 1, 1, 1);
        Add("block-1m", "blueprint_voxel_block_1m", 2, 2, 2);
        Add("wall-2m", "blueprint_voxel_block_wall_straight_2m", 4, 4, 1);
        Add("wall-4m", "blueprint_voxel_block_wall_straight_4m", 8, 8, 1);
        Add("ceiling-2m", "blueprint_voxel_block_ceiling_2m", 4, 1, 4);
        Add("ceiling-4m", "blueprint_voxel_block_ceiling_4m", 8, 1, 8);
        Add("foundation-2m", "blueprint_voxel_block_foundation_2m", 4, 4, 4);
        Add("foundation-4m", "blueprint_voxel_block_foundation_4m", 8, 8, 8);
        return list.AsReadOnly();
        void Add(string key, string of, int x, int y, int z)
        {
            for (int k = 2; k <= 4; k++)
                if (WhyNot(x, y, z, k) is null) list.Add(new(key + "-x" + k, "game:" + of, k, x, y, z));
        }
    }

    public static string? WhyNot(int x, int y, int z, int scale)
    {
        if (scale is < 2 or > 4) return ShaperLocale.Get("tuning.shapes.why_not.scale");
        if (x <= 0 || y <= 0 || z <= 0) return ShaperLocale.Get("tuning.shapes.why_not.no_size");
        long sx = (long)x * scale, sy = (long)y * scale, sz = (long)z * scale;
        if (sx > 32 || sy > 32 || sz > 32) return ShaperLocale.Get("tuning.shapes.why_not.too_long");
        if (sx * sy * sz > ScaledShapeBlock.MaxPreviewCells) return ShaperLocale.Get("tuning.shapes.why_not.too_big");
        return null;
    }
}
