using KilnShaper.Core.Texts;

namespace KilnShaper.Share;

/// <summary>Whether a blueprint's cells still fit in this machine's memory. No size limit of Shaper's own: a small file can
/// hold billions of equal cells, and opening more than there is room for would end the whole server, or the game.</summary>
internal static class BlueprintMemory
{
    /// <summary>What one cell takes while a blueprint is opened: Kiln's cells, Shaper's own, its shape and some room.</summary>
    private const int BytesPerCell = 8;
    /// <summary>Always tried, whatever the machine reports (about 8 million cells).</summary>
    private const long Small = 64L << 20;

    /// <summary>The free memory a test allows its own calls, in place of the machine's.</summary>
    internal static readonly AsyncLocal<long?> Allowed = new();

    /// <summary>Why <paramref name="cells"/> can't be opened here now, or null when they can.</summary>
    public static TextRef? WhyNot(long cells)
    {
        if (cells > Array.MaxLength) return TextRef.Of("ops.schem.too_big", Array.MaxLength);
        long needed = cells * BytesPerCell;
        return needed <= Small || needed <= Free() ? null : TextRef.Of("errors.blueprint.no_memory", cells, needed >> 20);
    }

    /// <summary>Throws <see cref="WhyNot"/>. Call it before anything is unpacked.</summary>
    public static void Check(long cells)
    {
        if (WhyNot(cells) is { } why) throw TextErrors.InvalidData(why, ShaperLocale.ResolveIn(ShaperLocale.English, why));
    }

    private static long Free()
    {
        if (Allowed.Value is { } allowed) return allowed;
        var info = GC.GetGCMemoryInfo();
        return info.TotalAvailableMemoryBytes - info.MemoryLoadBytes;
    }
}
