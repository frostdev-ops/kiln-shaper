using System.Globalization;
using Kiln;

namespace KilnShaper.Protocol;

/// <summary>Where the ground meets a marked area: the answer to <see cref="Op"/> (the client can't read cells). Each side of the
/// area's box is cut into at most <see cref="MostPoints"/> runs of cells, and the column in the middle of a run stands for it.
/// A side's height is the number of cells from the area's bottom up to the topmost ground or block of that column inside the
/// area's height: 0 the cell right under the area (the area stands on it), the box's height its top cell (or ground that goes
/// on above it), <see cref="None"/> neither.</summary>
/// <param name="Box">The cells of the area that was asked about.</param>
/// <param name="Sides">Four lists of heights: the face at the lowest z, at the highest x, at the highest z, at the lowest x (the
/// first and third run along x, the others along z, from the low end). Null: no line (the area is too tall).</param>
/// <param name="Inside">Whether the area holds any ground or block; null: not known (too big to read).</param>
/// <param name="Under">For an empty area, how far under it ground was found (1: it stands on it); null: none near.</param>
public sealed record AreaGroundData(CellBox Box, int[][]? Sides, bool? Inside, int? Under)
{
    /// <summary>The operation that answers it.</summary>
    public const string Op = "area.ground";

    /// <summary>The most heights on one side, the tallest area that gets a line, and the height of a column with nothing in it.</summary>
    public const int MostPoints = 64, MostHeight = 512, None = -1;

    private const string BoxKey = "ground.box", SideKey = "ground.side", InsideKey = "ground.inside", UnderKey = "ground.under";

    /// <summary>How many cells of a side one height stands for.</summary>
    public static int Step(int length) => (int)Math.Max(1, ((long)length + MostPoints - 1) / MostPoints);

    /// <summary>How many heights a side of this many cells has.</summary>
    public static int Points(int length) => (int)(((long)length + Step(length) - 1) / Step(length));

    /// <summary>The cells a side runs along.</summary>
    public static int Length(CellBox box, int side) => side is 0 or 2 ? box.SizeX : box.SizeZ;

    /// <summary>The column that stands for a side's run number <paramref name="i"/>: the run's middle, on the side's own row
    /// of cells.</summary>
    public static (int X, int Z) Column(CellBox box, int side, int i)
    {
        int length = Length(box, side), step = Step(length), from = i * step;
        int along = from + (Math.Min(step, length - from) - 1) / 2;
        return side switch
        {
            0 => (box.X + along, box.Z),
            1 => (box.X + box.SizeX - 1, box.Z + along),
            2 => (box.X + along, box.Z + box.SizeZ - 1),
            _ => (box.X, box.Z + along),
        };
    }

    /// <summary>A column's height: <paramref name="solid"/> says which of its cells are ground or blocks, from the cell right under
    /// the area (first) up to the area's top cell (last).</summary>
    public static int Height(ReadOnlySpan<bool> solid)
    {
        for (int i = solid.Length - 1; i >= 0; i--)
            if (solid[i]) return i;
        return None;
    }

    /// <summary>The answer's values.</summary>
    public ShaperArgs Write()
    {
        var data = new ShaperArgs().Set(BoxKey, string.Create(CultureInfo.InvariantCulture,
            $"{Box.X},{Box.Y},{Box.Z},{Box.SizeX},{Box.SizeY},{Box.SizeZ}"));
        if (Sides is not null)
            for (int i = 0; i < 4; i++) data.Set(SideKey + i, string.Join(',', Sides[i]));
        if (Inside is { } inside) data.Set(InsideKey, inside ? 1 : 0);
        if (Under is { } under) data.Set(UnderKey, under);
        return data;
    }

    /// <summary>Reads an answer's values; false when they aren't ones.</summary>
    public static bool TryRead(ShaperArgs data, out AreaGroundData ground)
    {
        ground = null!;
        if (Numbers(data.Get(BoxKey), 6, int.MinValue, int.MaxValue) is not [var x, var y, var z, var sx, var sy, var sz] ||
            sx < 1 || sy < 1 || sz < 1) return false;
        var box = new CellBox(x, y, z, sx, sy, sz);
        int[][]? sides = null;
        if (data.Has(SideKey + 0))
        {
            sides = new int[4][];
            for (int i = 0; i < 4; i++)
            {
                if (Numbers(data.Get(SideKey + i), Points(Length(box, i)), None, sy) is not { } heights) return false;
                sides[i] = heights;
            }
        }
        bool? inside = data.Has(InsideKey) ? data.GetBool(InsideKey) : null;
        int? under = data.Has(UnderKey) ? data.GetInt(UnderKey) : null;
        ground = new(box, sides, inside, under);
        return true;
    }

    // Exactly this many whole numbers within the bounds, comma-separated; null for anything else.
    private static int[]? Numbers(string? text, int count, int least, int most)
    {
        if (text is null) return null;
        var parts = text.Split(',');
        if (parts.Length != count) return null;
        var numbers = new int[count];
        for (int i = 0; i < count; i++)
            if (!int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out numbers[i]) || numbers[i] < least || numbers[i] > most)
                return null;
        return numbers;
    }
}
