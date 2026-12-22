using Kiln;
using KilnShaper.Protocol;

namespace KilnShaper.Panel;

/// <summary>What each tool keeps for itself: its size, height, amount and strength, and what a copy replaces where it lands. The
/// panel's fields hold the current tool's; taking another tool puts them away and brings that one's back.</summary>
public sealed partial class ShaperPanel
{
    private readonly record struct ToolNumbers(int Radius, int Strength, int Height, int Amount, int Thickness, Landing Lands);

    private readonly Dictionary<string, ToolNumbers> numbersOf = [];
    private JobVariant? numbersFor;

    /// <summary>A tool's numbers before the player set any. A paste replaces only what it touches; Move and Repeat take their whole
    /// box along, as they always did.</summary>
    private static ToolNumbers FirstNumbers(JobVariant v) => new(4, 100, 8, 1, 1, v.Op == "paste" ? Landing.Touches : Landing.Box);

    /// <summary><paramref name="next"/> is the tool now: its own numbers.</summary>
    private void TakeNumbers(JobVariant? next)
    {
        if (next is null || ReferenceEquals(next, numbersFor)) return;
        if (numbersFor is { } was) numbersOf[was.Id] = new(radius, strength, height, amount, thickness, Lands);
        numbersFor = next;
        ForgetChests();
        var n = numbersOf.TryGetValue(next.Id, out var kept) ? kept : FirstNumbers(next);
        (radius, strength, height, amount, thickness, Lands) = (n.Radius, n.Strength, n.Height, n.Amount, n.Thickness, n.Lands);
    }

    /// <summary>The current tool's height in cells, as its card's slider sets it (tests).</summary>
    internal int ToolHeight { set { lock (gate) { height = Math.Clamp(value, 1, 256); OptionsChanged(); } } }

    // ---- the material a tool can use ----

    /// <summary>Raise uses the ground's own material until the player picks one for it.</summary>
    private bool groundsOwn = true;

    /// <summary>The tools that can raise the ground with its own material: the Raise brush and Raise area.</summary>
    internal static bool CanUseGroundsOwn(JobVariant v) => v.Op == "raise" || v.Op == "brush" && v.Value == "add";

    /// <summary>The change is made of the ground that is there: Level and Smooth always, Raise until a material is picked.</summary>
    private bool UsesGroundsOwn(JobVariant v) => KeepsGroundMaterial(v) || groundsOwn && CanUseGroundsOwn(v);

    /// <summary>Whether the ground's own material is what Raise uses, as the card's switch sets it.</summary>
    internal bool GroundsOwn
    {
        get { lock (gate) return groundsOwn; }
        set { lock (gate) { if (groundsOwn == value) return; groundsOwn = value; OptionsChanged(); } }
    }

    /// <summary>The player picked a material (or a mix) with this tool in hand: Raise uses that from now on.</summary>
    private void MaterialWanted() { if (VariantOf(job) is { } v && CanUseGroundsOwn(v)) groundsOwn = false; }

    /// <summary>Water and Air end when a tool is taken that can't use them: the last material is back in its row.</summary>
    private void EndWaterAndAir(JobVariant next)
    {
        if (!next.NeedsMaterial || !(water && next.Op is not ("set" or "replace")) && !(air && next.Op == "path")) return;
        water = air = false;
        if (Materials.Of(material) is { } c) PatternColour = c.Swatch;
    }
}
