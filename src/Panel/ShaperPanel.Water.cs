using Kiln;
using KilnShaper.Protocol;

namespace KilnShaper.Panel;

/// <summary>s4-water: Water in the material picker and the Drain variant. Water is not a Build material (no byte), so the
/// main slot holds it as a flag: Fill and Replace send <c>material=water</c> (the server hands it to water operations),
/// other material tools wait for a real material, and water is never mixed or masked in the picker. <c>water.status</c> greys the tile and Drain with
/// the server's own words when it can't edit water, and with <see cref="NoWaterPermission"/> for a player without
/// <c>shaper.water.fill</c> (the tile) or <c>shaper.water.drain</c> (Drain). It is asked again when the grant changes,
/// which the server sends whenever permissions change.</summary>
public sealed partial class ShaperPanel
{
    /// <summary>Water's colour: the picker's tile, the slot, the glance card and Fill's preview box.</summary>
    internal static readonly Color WaterColour = new(84, 160, 232, 170);

    /// <summary>Why a material tool other than Fill can't use Water.</summary>
    internal static string WaterOnlyFill => ShaperLocale.Get("panel.water.only_fill");

    /// <summary>The More options line in place of the masks for Fill with Water and for Drain.</summary>
    internal static string WaterNoMask => ShaperLocale.Get("panel.water.no_mask");

    /// <summary>What the Water tile and Drain say to a player without the water nodes.</summary>
    internal static string NoWaterPermission => ShaperLocale.Get("panel.water.no_permission");

    /// <summary>Why the Water tile is greyed, or null (also while the server hasn't answered: it checks every edit).</summary>
    internal string? WaterTileDenied { get { lock (gate) return WaterDenied(waterFill); } }

    /// <summary>Why Drain is greyed, or null.</summary>
    internal string? DrainDenied { get { lock (gate) return WaterDenied(waterDrain); } }

    private bool water, waterKnown, waterOn, waterFill = true, waterDrain = true;
    private uint waterId;
    private string waterWhy = "";

    /// <summary>Whether the main material slot holds Water.</summary>
    internal bool WaterChosen { get { lock (gate) return water; } }

    /// <summary>Whether this server can edit water: null until <c>water.status</c> answers.</summary>
    internal bool? WaterAvailable { get { lock (gate) return waterKnown ? waterOn : null; } }

    /// <summary>The Water tile: puts Water in the main slot. Water can't be mixed, so the mix goes; a tool armed with a
    /// material is put away (it can't use water). On a server that can't edit water it only says why.</summary>
    internal void PickWater()
    {
        lock (gate)
        {
            if (disposed) return;
            if (WaterDenied(waterFill) is { } why) { Message = why; return; }
            water = true; air = false;
            mix.Clear(); MaterialWanted();
            Signals.Raise(Client.UiSignal.MaterialPicked, Clock(), "water");
            PatternColour = WaterColour;
            flyoutOpen = false;
            OptionsChanged();
        }
    }

    /// <summary>Asks the server whether it can edit water and which water nodes the player has. The panel asks when it
    /// starts and on every grant change (the server sends one whenever permissions change).</summary>
    internal void RefreshWaterStatus()
    {
        lock (gate)
        {
            if (disposed || !session.Connected) return;
            if (started && Environment.CurrentManagedThreadId != clientThread) { incoming.Enqueue(RefreshWaterStatus); return; }
            AskWaterStatus();
        }
    }

    private void AskWaterStatus() => waterId = session.Send(WaterOps.WaterIds.Status);

    private bool ReadWaterResult(ShaperResult r)
    {
        if (r.Id != waterId || waterId == 0) return false;
        waterId = 0;
        if (!r.Ok) { Message = ShaperLocale.Get("panel.water.not_checked", r.Text); return true; }
        waterKnown = true;
        waterOn = r.Data.GetBool("available");
        waterFill = r.Data.GetBool("fill", true);
        waterDrain = r.Data.GetBool("drain", true);
        waterWhy = r.Data.GetString("text", r.Text);
        if (VariantOf(job) is { } v && WaterBlocked(v) is not null) { Drop(); Changed(); }
        return true;
    }

    /// <summary>A refused question (busy, rate) leaves water unknown: the server still checks every water edit.</summary>
    private bool ReadWaterRefusal(ShaperRefusal r)
    {
        if (r.Id != waterId || waterId == 0) return false;
        waterId = 0;
        Message = ShaperLocale.Get("panel.water.not_checked_refused", r.Text);
        return true;
    }

    /// <summary>A new world: the answer is asked again.</summary>
    private void ForgetWaterStatus() { waterId = 0; waterKnown = waterOn = false; waterFill = waterDrain = true; waterWhy = ""; }

    /// <summary>Why water can't be used with this right: the server can't edit water, or the player lacks the node.
    /// Null while unknown.</summary>
    private string? WaterDenied(bool right) =>
        !waterKnown ? null
        : !waterOn ? (waterWhy.Length > 0 ? waterWhy : ShaperLocale.Get("panel.water.server_cant"))
        : right ? null : NoWaterPermission;

    /// <summary>Whether the picker offers Water for the open tool: of the tools that take a material, only Fill and Replace
    /// can use it.</summary>
    private bool TakesWater() => VariantOf(job) is not { NeedsMaterial: true } v || v.Op is "set" or "replace";

    /// <summary>The variant takes Water from the slot: a material tool while Water is picked.</summary>
    private bool WaterFor(JobVariant v) => water && v.NeedsMaterial;

    /// <summary>The variant works on water (Fill with Water, Drain): no masks, no mix.</summary>
    private bool WaterTool(JobVariant v) => WaterFor(v) || v.Op == "drain";

    /// <summary>Why Enter can't do this variant with water yet, or null.</summary>
    private string? WaterBlocked(JobVariant v)
    {
        if (!WaterTool(v)) return null;
        if (WaterFor(v) && v.Op is not ("set" or "replace")) return WaterOnlyFill;
        return WaterDenied(v.Op == "drain" ? waterDrain : waterFill);
    }

    /// <summary>The picker's Water tab and tile (an id; <see cref="WaterName"/> is its name).</summary>
    private const string WaterTab = "Water";

    /// <summary>Water's name in the picker, its slot and tip (and a word a search matches).</summary>
    internal static string WaterName => ShaperLocale.Get("panel.picker.water");

    /// <summary>What the picker says under a hovered Water tile.</summary>
    private string WaterNote() => WaterDenied(waterFill)
        ?? (!waterKnown ? ShaperLocale.Get("panel.water.unchecked") : "") + ShaperLocale.Get("panel.water.note");

    /// <summary>Water's picture: the drop glyph in water's colour (dimmed when the player can't use water here).</summary>
    private UiImage? WaterPicture() => WaterDenied(waterFill) is not null ? GlyphImage("water", 120, 128, 140) : GlyphImage("water", 120, 190, 245);
}
