using System.Text;
using Kiln;
using KilnShaper.Server;

namespace KilnShaper.Tools;

/// <summary>What Tab offers in the typed <c>//</c> commands (s6-adopt, Kiln 32.17's <c>Arg.Suggest</c>). Kiln asks at each
/// keystroke with the word typed so far and the player typing; it keeps the order and does not filter, so every list here
/// filters by the prefix itself (any case), best first, at most <see cref="Max"/> names. The names are read when asked:
/// materials from <see cref="ShaperMaterials.Current"/> (a data pack's material shows as soon as it is read), Blueprints
/// from <see cref="ShaperCommandTree.SchematicNames"/> for that player, <c>water</c> only for a player who may pour it.
/// Tick thread (Kiln completes commands there).</summary>
/// <param name="services">The server's services (passed to the Blueprint names).</param>
/// <param name="canWater">Whether a player may pour water (<c>shaper.water.fill</c>, or an admin).</param>
public sealed class CommandSuggestions(ShaperServices services, Func<EntityId, bool> canWater)
{
    /// <summary>The most names one list offers (chat shows the first 20).</summary>
    public const int Max = 200;

    /// <summary>The longest name Kiln's chat carries, in UTF-8 bytes.</summary>
    private const int MaxBytes = 128;

    /// <summary>The names that start with <paramref name="prefix"/> (any case), in their order, each once (any case), at most
    /// <paramref name="max"/>; a name that can't be offered as one word (spaces, quotes, backslashes, control characters, too
    /// long) is left out.</summary>
    public static IReadOnlyList<string> Filter(IEnumerable<string> names, string prefix, int max = Max)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in names)
        {
            if (result.Count >= max) break;
            if (OneWord(name) && name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && seen.Add(name)) result.Add(name);
        }
        return result;
    }

    private static bool OneWord(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > MaxBytes) return false;
        foreach (char c in name)
            if (char.IsWhiteSpace(c) || char.IsControl(c) || char.IsSurrogate(c) || c is '"' or '\'' or '\\') return false;
        return Encoding.UTF8.GetByteCount(name) <= MaxBytes;
    }

    /// <summary>Material names for an action's material word. In a mix (<c>stone:3,d</c>) the last name completes and the
    /// rest is kept; a weight (after <c>:</c>) gets none. <c>water</c> comes first after <c>set</c> and <c>fill</c> on the
    /// first word, and after <c>replace</c> on the second word only, for a player who may pour it.</summary>
    public IReadOnlyList<string> Materials(string op, string prefix, EntityId player, bool firstWord = true)
    {
        int comma = prefix.LastIndexOf(',');
        string head = prefix[..(comma + 1)], tail = prefix[(comma + 1)..];
        if (tail.Contains(':')) return [];
        var names = ShaperMaterials.Current.Completions;
        if (head.Length > 0) return Filter(names.Where(n => n.StartsWith(tail, StringComparison.OrdinalIgnoreCase)).Select(n => head + n), prefix);
        bool water = (firstWord && WaterOps.WaterIds.MaterialOps.Contains(op, StringComparer.OrdinalIgnoreCase) ||
            !firstWord && op.Equals("replace", StringComparison.OrdinalIgnoreCase)) &&
            Ops.KernelArgs.WaterWord.StartsWith(tail, StringComparison.OrdinalIgnoreCase) && MayWater(player);
        return water ? Filter([Ops.KernelArgs.WaterWord, .. names], tail) : Filter(names, tail);
    }

    private bool MayWater(EntityId player)
    {
        try { return canWater(player); }
        catch (Exception e) when (e is not OutOfMemoryException) { return false; }
    }

    /// <summary>The player's own Blueprints and the server's, by name; none when the names can't be read.</summary>
    public IReadOnlyList<string> Blueprints(string prefix, EntityId player)
    {
        if (ShaperCommandTree.SchematicNames is not { } provider) return [];
        try
        {
            return Filter(provider(services, player).Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim())
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase), prefix);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return []; }
    }

    /// <summary>s7-curve: <c>//sel</c>'s shape words.</summary>
    public static IReadOnlyList<string> SelShapes(string prefix) => Filter(Operations.SelOperation.Words, prefix);

    /// <summary>The word after <c>//sel &lt;shape&gt;</c>: a curve's cross-section (s7-curve, after <c>//sel curve</c>), or
    /// <c>keep</c> (pick the shape, keep the held area as it is).</summary>
    public static IReadOnlyList<string> SelOptions(string prefix) => Filter(["round", "flat", "keep"], prefix);

    /// <summary>s7-curve: <c>//curve</c>'s actions and settings.</summary>
    public static IReadOnlyList<string> CurveWords(string prefix) =>
        Filter([.. Selections.CurveOperation.Actions, "toggle", "radius=", "width=", "height=", "size="], prefix);

    /// <summary><c>//polygon</c>'s actions (drawing an outline point by point).</summary>
    public static IReadOnlyList<string> PolygonWords(string prefix) => Filter(Selections.PolygonOperation.Actions, prefix);

    /// <summary>The brush's tools (<c>add</c>, <c>smooth</c>, ...).</summary>
    public static IReadOnlyList<string> BrushTools(string prefix) => Filter(Ops.BrushPreset.Kinds, prefix);

    /// <summary>The brush's edge words (<c>edge=soft</c>, ...).</summary>
    public static IReadOnlyList<string> Edges(string prefix) => Filter(ShaperCommandTree.BrushEdges, prefix);

    /// <summary>The brush's word after its strength: a material (or the last name of a mix), then the edge words.</summary>
    public IReadOnlyList<string> BrushMaterials(string prefix, EntityId player) =>
        Filter([.. Materials(ShaperCommandTree.BrushOp, prefix, player, firstWord: false), .. Edges(prefix)], "");
}
