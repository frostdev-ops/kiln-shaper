using KilnShaper.Core.Texts;

namespace KilnShaper.Share;

/// <summary>Whether a blueprint's cells still fit in the memory Shaper may use. No size limit of its own: a small file can
/// hold billions of equal cells, and opening more than there is room for takes the memory from every other mod.</summary>
internal static class BlueprintMemory
{
    /// <summary>What one cell takes while a blueprint is opened: Kiln's cells, Shaper's own, its shape and some room.</summary>
    private const int BytesPerCell = 8;
    /// <summary>Always tried, whatever .NET reports (about 8 million cells).</summary>
    private const long Small = 64L << 20;

    /// <summary>The free memory a test allows its own calls, in place of what .NET reports.</summary>
    internal static readonly AsyncLocal<long?> Allowed = new();

    /// <summary>Why <paramref name="cells"/> can't be opened here now, or null when they can.</summary>
    public static TextRef? WhyNot(long cells)
    {
        if (cells > Array.MaxLength) return TextRef.Of("ops.schem.too_big", Array.MaxLength);
        long needed = cells * BytesPerCell;
        return Fits(needed) ? null : TextRef.Of("errors.blueprint.no_memory", cells, needed >> 20);
    }

    /// <summary>Throws <see cref="WhyNot"/>. Call it before anything is unpacked.</summary>
    public static void Check(long cells)
    {
        if (WhyNot(cells) is { } why) throw TextErrors.InvalidData(why, ShaperLocale.ResolveIn(ShaperLocale.English, why));
    }

    /// <summary>far-shapes: whether <paramref name="bytes"/> more fit now. Work that has to hold a whole area at once asks before
    /// anything is loaded or read, for what it takes at the very least: what is turned down couldn't have been done.</summary>
    public static bool HasRoom(long bytes) => Fits(bytes);

    /// <summary>Whether <paramref name="bytes"/> could fit at all, with everything else out of memory: only then does it help to free
    /// some.</summary>
    public static bool CouldFit(long bytes) => bytes <= GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;

    /// <summary><see cref="CouldFit"/> for a blueprint of this many cells.</summary>
    public static bool CouldOpen(long cells) => cells <= Array.MaxLength && CouldFit(cells * BytesPerCell);

    /// <summary>The same for work that takes more bit by bit and can stop at any point: nothing is tried regardless.</summary>
    public static bool HasRoomForMore(long bytes) => Measured(bytes);

    /// <summary>Does <paramref name="work"/>, which only makes something new, once more when memory runs out. After a big edit .NET can
    /// hold most of the 512 MB with little in use, and then has no room for one big piece (lab, 12-22: 149 MB in use, 448 held): it gives
    /// back what is empty first. Not when <paramref name="cancel"/> ended it meanwhile.</summary>
    public static T Twice<T>(Func<T> work, CancellationToken cancel)
    {
        try { return Try(work); }
        catch (OutOfMemoryException) { }
        cancel.ThrowIfCancellationRequested();
        GiveBack(); // out here nothing of the first try is held any more
        return Try(work);
    }

    /// <summary><see cref="Twice"/> for work that waits.</summary>
    public static async Task<T> TwiceAsync<T>(Func<Task<T>> work, CancellationToken cancel)
    {
        try { return await Try(work); }
        catch (OutOfMemoryException) { }
        cancel.ThrowIfCancellationRequested();
        GiveBack();
        return await Try(work);
    }

    /// <summary>Told of every try, for a test that lets one run out of memory.</summary>
    internal static readonly AsyncLocal<Action?> Trying = new();

    private static T Try<T>(Func<T> work)
    {
        Trying.Value?.Invoke();
        return work();
    }

    // Everything stands still for 10 to 50 ms (measured with 40 to 300 MB in use), about as long as in .NET's own last try before it says
    // that the memory ran out.
    private static void GiveBack()
    {
        Ops.DenseBuffers.Drop();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }

    private static void Collect()
    {
        Ops.DenseBuffers.Drop();
        GC.Collect();
    }

    private static bool Fits(long needed) => needed <= Small || Measured(needed);

    private static bool Measured(long needed) => Allowed.Value is { } allowed ? needed <= allowed
        : Fits(needed, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes, () => GC.GetTotalMemory(false), Collect);

    /// <summary>Whether <paramref name="needed"/> bytes fit in the <paramref name="most"/> this process may use beside what it
    /// uses now. Kiln gives its mods a fixed share (512 MB), so how full the whole machine is says nothing here. What nobody
    /// needs any more still counts as used until it is collected, so that is done before a no.</summary>
    internal static bool Fits(long needed, long most, Func<long> used, Action collect)
    {
        if (needed > most) return false;
        if (needed <= most - used()) return true;
        collect();
        return needed <= most - used();
    }
}
