using KilnShaper.Protocol;

namespace KilnShaper.Panel;

/// <summary>Panel/server contract. Numeric values are invariant-culture strings; material ids are raw Build bytes.
/// Coordinates x/y/z and preview dimensions/radius are world METRES from the server. Counts and shape sizes are CELLS.
/// Every world-changing tool first receives RequestFlags.Preview, then the same frozen parameters and seed without it.</summary>
public static class ShaperToolIds
{
    public const string Material = "material", From = "from", Radius = "radius", Size = "size", Height = "height",
        Thickness = "thickness", Strength = "strength", Kind = "kind", Count = "count", Cells = "cells", Direction = "direction",
        Merge = "merge", Air = "air", Props = "props", Mask = "mask", Pattern = "pattern";
    public static IReadOnlyList<string> ShapeTools { get; } =
        ["set", "replace", "walls", "outline", "floor", "ceiling", "hollow", "overlay", "excavate", "clearcube", "path", "smooth", "flatten", "raise", "lower", "tapestry",
         "sphere", "hollowsphere", "ellipsoid", "cyl", "cone", "pyramid", "wedge", "arch", "line", "masonry"];
    /// <summary>The Wedge's low side and slope (<see cref="Ops.WedgeOptions"/>).</summary>
    public const string Facing = Ops.WedgeOptions.Facing, Angle = Ops.WedgeOptions.Angle;
    /// <summary>An arch's depth and opening (<see cref="Ops.ArchOptions"/>; it takes <see cref="Facing"/> too), and a thick line's two
    /// ends (<see cref="Ops.LineOperation"/>).</summary>
    public const string Depth = Ops.ArchOptions.Depth, Open = Ops.ArchOptions.Open, Start = "start", End = "end";
    /// <summary>The lowest and the highest cell the player marked ("10,12"), when Raise, Lower and Level get a taller area than that:
    /// they then follow the ground from there (<see cref="Core.Ops.NearGround"/>).</summary>
    public const string Marked = "marked";
    public static IReadOnlyList<string> CommonParameters { get; } =
        [Material, From, Radius, Size, Height, Thickness, Strength, Kind, Count, Cells, Direction, Merge, Air, Props];
    // from is absent until explicitly picked. Generated shapes omit radius/size/height when using the selection size.
    // radius r means 2r+1 cells across. Tall shapes stand on the selection floor; flatten height is a 1-based row.
    // strength: 0.01..1; kind for brush: add|dig|smooth|paint|flatten|replace; masonry: M2 MasonryKind enum name.
    // mask: comma-separated surface,solid,air,ground,blocks; pattern: comma-separated rawMaterial:positiveWeight.
    // clipboard: count repeats, cells displacement, direction east|west|up|down|north|south, merge/air/props 0|1.
    // selection: sel shape=cuboid|sphere|ellipsoid|cylinder|polygon; expand/contract/shift cells + face.
    // clipboard metadata (no world writes): rotate degrees=90; flip axis=east-west|north-south|up-down.
    // history: undo|redo count or to=<journal id>. Library: schem action=load name=<library basename>.
}

/// <summary>Generic marker-only preview result contract, alongside K3 surfaces. A successful result with a valid marker
/// is enough to make a preview Ready. Fields are in ShaperResult.Data. Chest-only x/y/z/chest/name is accepted too.
/// Token, when supplied, is echoed on apply. The resolved chest is echoed as expected to prevent aim retargeting.</summary>
public static class ShaperPreviewKeys
{
    public const string Marker = "preview"; // point | box | sphere | prop
    public const string X = "x", Y = "y", Z = "z", SizeX = "sizeX", SizeY = "sizeY", SizeZ = "sizeZ", Radius = "radius";
    public const string Yaw = "yaw", Pitch = "pitch", Roll = "roll", Name = "name", Chest = "chest", Expected = "expected";
    public const string Token = "preview.token";
}
