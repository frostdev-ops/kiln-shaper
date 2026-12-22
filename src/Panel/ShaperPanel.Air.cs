using Kiln;

namespace KilnShaper.Panel;

public sealed partial class ShaperPanel
{
    internal static string AirName => ShaperLocale.Get("panel.picker.air");
    private bool air;
    internal bool AirChosen { get { lock (gate) return air; } }

    /// <summary>Air is an explicit target, not material byte zero (which means no material chosen). Keep the protocol's
    /// existing "air" spelling, so Replace rubble → air and Fill with air use the normal server preview/apply path.</summary>
    internal void PickAir()
    {
        lock (gate)
        {
            if (disposed) return;
            air = true; water = false; mix.Clear(); MaterialWanted(); flyoutOpen = false;
            Signals.Raise(Client.UiSignal.MaterialPicked, Clock(), "air");
            PatternColour = new Color(232, 140, 120, 180);
            OptionsChanged();
        }
    }

    private UiImage? AirPicture() => GlyphImage("air", 255, 251, 236);

    // Shared by the real picker, its tests and the picture exporter: Water then Air, never either in the Change slot.
    internal static IReadOnlyList<string> SpecialMaterialTiles(bool from, string category, bool recentWater, bool recentAir, string search)
    {
        if (from) return [];
        string term = search.Trim();
        bool all = category is "All" or WaterTab;
        var result = new List<string>();
        if ((all || category == "Recent" && recentWater) && (term.Length == 0 || WaterTab.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            WaterName.Contains(term, StringComparison.OrdinalIgnoreCase))) result.Add(WaterTab);
        if ((all || category == "Recent" && recentAir) && (term.Length == 0 || AirName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            ShaperLocale.Get("panel.picker.air_search").Contains(term, StringComparison.OrdinalIgnoreCase))) result.Add(AirName);
        return result;
    }

    /// <summary>A material category's name on the picker's tabs (Recent, All, Ground, Blocks and Water are ids), else as it is.</summary>
    internal static string CategoryName(string category) => category switch
    {
        "Recent" => ShaperLocale.Get("panel.picker.tabs.recent"),
        "All" => ShaperLocale.Get("panel.picker.tabs.all"),
        "Ground" => ShaperLocale.Get("panel.picker.tabs.ground"),
        "Blocks" => ShaperLocale.Get("panel.picker.tabs.blocks"),
        WaterTab => WaterName,
        _ => category,
    };
}
