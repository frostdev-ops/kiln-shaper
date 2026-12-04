using Kiln;
using KilnShaper.Selections;
using CoreCell = KilnShaper.Core.Cell;
using CoreFace = KilnShaper.Core.Face;
using SCellBox = KilnShaper.Core.CellBox;
using SCellPos = KilnShaper.Core.CellPos;

namespace KilnShaper.Adapters;

/// <summary>Between core's game-free cell types (M2, <c>KilnShaper.Core</c>) and Kiln.Build's. Positions and boxes are
/// the same grid indices. A core <see cref="CoreCell"/> is Kiln's 16-bit <see cref="Voxel"/> value plus whether a building
/// cell is occupied (paint 0 is still a block): pass that from <c>Build.BlockAt</c> when you have it. Faces map by
/// direction: Shaper's and Kiln's north is +z, core's <see cref="CoreFace.North"/> is -z (so Shaper north is core South).</summary>
public static class CellMapping
{
    /// <summary>Kiln position to core.</summary>
    public static SCellPos ToCore(this CellPos p) => new(p.X, p.Y, p.Z);

    /// <summary>Core position to Kiln.</summary>
    public static CellPos ToKiln(this SCellPos p) => new(p.X, p.Y, p.Z);

    /// <summary>Kiln box to core (an empty or negative Kiln box becomes an empty core box at its corner).</summary>
    public static SCellBox ToCore(this CellBox b) =>
        new(b.X, b.Y, b.Z, Math.Max(0, b.SizeX), Math.Max(0, b.SizeY), Math.Max(0, b.SizeZ));

    /// <summary>Core box to Kiln.</summary>
    public static CellBox ToKiln(this SCellBox b) => new(b.X, b.Y, b.Z, b.SizeX, b.SizeY, b.SizeZ);

    /// <summary>A Kiln voxel as a core cell, with the block occupancy Kiln.Build reported (<c>Build.BlockAt</c>).</summary>
    public static CoreCell ToCore(this Voxel v, bool blockOccupied) => new(v.Raw, blockOccupied);

    /// <summary>A Kiln voxel as a core cell when the block occupancy is not known: a building material with any fill counts
    /// as occupied. Prefer <see cref="ToCore(Voxel, bool)"/> with <c>Build.BlockAt</c>'s answer for building cells.</summary>
    public static CoreCell ToCore(this Voxel v) => new(v.Raw, v.IsBuilding && v.Fill != 0);

    /// <summary>A core cell as the voxel value to write.</summary>
    public static Voxel ToKiln(this CoreCell c) => new(c.Raw);

    /// <summary>A Shaper face as core's face pointing the same way.</summary>
    public static CoreFace ToCore(this ShaperFace f) => f switch
    {
        ShaperFace.West => CoreFace.West,
        ShaperFace.East => CoreFace.East,
        ShaperFace.Down => CoreFace.Down,
        ShaperFace.Up => CoreFace.Up,
        ShaperFace.North => CoreFace.South, // +z
        ShaperFace.South => CoreFace.North, // -z
        _ => throw new ArgumentOutOfRangeException(nameof(f)),
    };

    /// <summary>A core face as the Shaper face pointing the same way.</summary>
    public static ShaperFace ToShaper(this CoreFace f) => f switch
    {
        CoreFace.West => ShaperFace.West,
        CoreFace.East => ShaperFace.East,
        CoreFace.Down => ShaperFace.Down,
        CoreFace.Up => ShaperFace.Up,
        CoreFace.North => ShaperFace.South, // -z
        CoreFace.South => ShaperFace.North, // +z
        _ => throw new ArgumentOutOfRangeException(nameof(f)),
    };
}
