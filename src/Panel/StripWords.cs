using System.Globalization;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Selections;
using KilnShaper.Tools;

namespace KilnShaper.Panel;

/// <summary>One value on the strip's first line ("9 cells across").</summary>
/// <param name="Spare">How early it leaves a line that is too long: the highest first, 0 never.</param>
internal readonly record struct StripFact(string Text, int Spare = 0);

/// <summary>What the tool strip says: the name of what is in the hand, its values, its material's pictures and one line on what
/// is going on. No keys: those are the hint row's. Made when something in it changes, never per frame.</summary>
internal sealed record StripWords(string Name, IReadOnlyList<StripFact> Facts, string State, IReadOnlyList<StripPicture> Pictures)
{
    /// <summary>The values in one line.</summary>
    public string Line { get; } = Join(Facts);
    /// <summary>A preview waits for the player: the line on it is bright.</summary>
    public bool Waits { get; init; }

    private static string Join(IEnumerable<StripFact> facts) => string.Join(Between, facts.Select(f => f.Text));
    private const string Between = " · ";

    /// <summary>The values, as many as fit <paramref name="room"/> whole. The material's name goes first (its picture stays), the
    /// size last.</summary>
    internal string Fitting(float room, Func<string, float> measure)
    {
        if (measure(Line) <= room) return Line;
        var left = Facts.ToList();
        while (left.Count > 1)
        {
            int first = 0;
            for (int i = 1; i < left.Count; i++) if (left[i].Spare >= left[first].Spare) first = i;
            left.RemoveAt(first);
            string line = Join(left);
            if (measure(line) <= room) return line;
        }
        return Join(left);
    }
}

/// <summary>A material's picture: the game's item, or its colour when it has none.</summary>
internal readonly record struct StripPicture(ItemId Icon, Color Swatch);

public sealed partial class ShaperPanel
{
    // How early a value leaves the strip's line (StripFact.Spare).
    private const int SpareMaterial = 6, SpareMetres = 5, SpareStrength = 4, SpareSlope = 3, SpareAngle = 3, SpareLift = 2, SpareHeight = 1;

    /// <summary>How long the strip says what became of the last change.</summary>
    internal const long StripDoneMs = 2500;

    private readonly record struct StripFor(HandState? Hand, MaterialPicker Names, Protocol.ShaperSelectionState Selection, AreaForm Marks, bool Temporary,
        double CellSize, string? Slope, string? Done, string Language);
    private (StripFor Of, StripWords Words)? strip;
    private string? lastMade; // the operation the server just did

    /// <summary>The tool strip's words now; the same object while nothing in them changed.</summary>
    internal StripWords StripNow()
    {
        lock (gate)
        {
            var now = new StripFor(hand, Materials, session.Selection, session.Area.Chosen, session.Temporary, cellSize, WedgeAreaReadout(), DoneNow(), HandWords.Language);
            if (strip is { } kept && kept.Of == now) return kept.Words;
            var words = MakeStrip(now);
            strip = (now, words);
            return words;
        }
    }

    /// <summary>The strip's first line: the name, and the values after it.</summary>
    internal (string Title, string Settings) StripText()
    {
        var words = StripNow();
        return (words.Name, words.Line);
    }

    // "Made." or "Nothing was changed." for a moment after the server's answer, unless another preview has begun.
    private string? DoneNow()
    {
        if (Job.Active || State.Phase != PreviewPhase.Empty || Signals.Latest(UiSignal.Applied, UiSignal.Refused) is not { } latest) return null;
        long at = Signals.At(latest);
        if (Clock() - at >= StripDoneMs || Signals.At(UiSignal.ToolPicked) > at) return null;
        return latest == UiSignal.Refused ? ShaperLocale.Get("panel.strip.state.refused")
            : HandWords.Builds(lastMade) ? ShaperLocale.Get("panel.strip.state.made") : ShaperLocale.Get("panel.strip.state.done");
    }

    private StripWords MakeStrip(in StripFor now)
    {
        var facts = new List<StripFact>();
        var pictures = new List<StripPicture>();
        var wire = now.Selection.Selection;
        if (now.Hand is not { } held || held.Kind == HandKind.Nothing)
        {
            string name = ShaperLocale.Get(wire is null ? "badge.mark_area" : "panel.strip.area"); // text-keys: badge.mark_area, panel.strip.area
            if (wire is not null) AreaFacts(facts, wire, now.CellSize);
            else if (now.Marks != AreaForm.Box) facts.Add(new(AreaGuide.Label(now.Marks)));
            if (now.Temporary) facts.Add(new(ShaperLocale.Get("panel.strip.temporary")));
            return new(name, facts, StripState(now), pictures) { Waits = now.Hand?.Phase == HandPhase.Ready };
        }
        var tool = held.Tool;
        switch (tool.Kind)
        {
            case HandKind.AreaTool:
                if (wire is not null) AreaFacts(facts, wire, now.CellSize);
                if (tool.Height is { } by) facts.Add(new(Cells(by, tool.Id == "lower" ? "down" : "up"), SpareHeight));
                break;
            case HandKind.ClearCube:
                if (tool.Size is { } edge) facts.Add(new(Box((int)edge, (int)edge, (int)edge)));
                break;
            case HandKind.Paste or HandKind.Blueprint:
                if (tool.Extent is { } copy) facts.Add(new(SelectionDisplay.Label(copy)));
                else if (tool.Kind == HandKind.Blueprint && LoadedSize() is { } size) facts.Add(new(Box(size.X, size.Y, size.Z))); // a server that doesn't say
                break;
            case HandKind.Shape or HandKind.Brush when tool.Size is { } radius && tool.Id != "line": // (the Thick line's size is its thickness)
                facts.Add(new(Cells(KilnShaper.Preview.BrushFootprint.Across(radius), "across")));
                if (tool.Height is { } high) facts.Add(new(ShaperLocale.Get("panel.strip.high", high), SpareHeight));
                break;
            // A tool that says its values itself (a Curve, an Outline, a prop being moved).
            default:
                if (held.Values is { } values && values != tool.Click) facts.Add(new(values));
                break;
        }
        if (tool.Lift != 0) facts.Add(new(Cells(Math.Abs(tool.Lift), tool.Lift > 0 ? "up" : "down"), SpareLift));
        if (tool.Yaw != 0) facts.Add(new(ShaperLocale.Get("panel.strip.turned", tool.Yaw), SpareAngle));
        if ((now.Slope ?? SlopeOf(tool)) is { } slope) facts.Add(new(slope, SpareSlope));
        if (tool.Strength is { } strength) facts.Add(new(ShaperLocale.Get("panel.strip.strength", strength * 100), SpareStrength));
        if (MaterialOf(tool, now.Names, pictures) is { } material) facts.Add(new(material, SpareMaterial));
        if (now.Temporary) facts.Add(new(ShaperLocale.Get("panel.strip.temporary")));
        return new(tool.Name, facts, StripState(now), pictures) { Waits = held.Phase == HandPhase.Ready };
    }

    private static void AreaFacts(List<StripFact> facts, Protocol.SelectionWire area, double cellSize)
    {
        var b = area.Bounds;
        if (AreaGuide.ShapeOf(area) is var form && form != AreaForm.Box) facts.Add(new(AreaGuide.Label(form), SpareStrength));
        facts.Add(new(SelectionDisplay.Label(b)));
        if (cellSize > 0) facts.Add(new(ShaperLocale.Get("panel.strip.metres", b.SizeX * cellSize, b.SizeY * cellSize, b.SizeZ * cellSize), SpareMetres));
    }

    private static string Box(int x, int y, int z) => SelectionDisplay.Label(new(0, 0, 0, x - 1, y - 1, z - 1));

    // "3 cells up", "1 cell across".
    private static string Cells(int n, string way) => ShaperLocale.Get("panel.strip." + way + (n == 1 ? "_one" : "_other"), n); // text-keys: panel.strip.across_*, panel.strip.up_*, panel.strip.down_*

    // The Wedge says its slope behind its size: what is left of its line after the values the strip words itself.
    private static string? SlopeOf(in HandTool tool)
    {
        if (tool.Id != "wedge" || tool.Size is not { } size || tool.Height is not { } height) return null;
        string sized = ShaperLocale.Get("panel.strip.size", tool.Name, size.ToString(CultureInfo.InvariantCulture)) + ShaperLocale.Get("panel.strip.height", height) + " · ";
        return tool.Summary.Length > sized.Length && tool.Summary.StartsWith(sized, StringComparison.Ordinal) ? tool.Summary[sized.Length..] : null;
    }

    private static readonly Color WaterSwatch = new(74, 144, 196, 255);

    // The material's name, and its picture (a mix: up to four).
    private static string? MaterialOf(in HandTool tool, MaterialPicker names, List<StripPicture> pictures)
    {
        void Picture(byte id)
        {
            var choice = names.Of(id);
            if (pictures.Count < 4) pictures.Add(new(choice?.Icon ?? default, TerrainSampleHud.SwatchFor(id, choice?.Swatch)));
        }
        string Name(byte id) => names.Of(id)?.Name ?? ShaperLocale.Get("panel.material.unnamed");
        var material = tool.Material;
        switch (material.Kind)
        {
            case HandMaterialKind.Water: pictures.Add(new(default, WaterSwatch)); return WaterName;
            case HandMaterialKind.Air: return AirName;
            // Smooth and Level always keep the ground's material; Raise does when none is picked, and says so.
            case HandMaterialKind.Own: return tool.Id == "brush.add" ? ShaperLocale.Get("panel.strip.own_material") : null;
            case HandMaterialKind.One: Picture(material.Id); return Name(material.Id);
            case HandMaterialKind.Mix:
                var parts = new List<string>();
                foreach (string part in (material.Mix ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    int at = part.IndexOf(':');
                    if (!byte.TryParse(at < 0 ? part : part[..at], NumberStyles.Integer, CultureInfo.InvariantCulture, out byte id)) continue;
                    Picture(id);
                    parts.Add(at < 0 ? Name(id) : $"{Name(id)} ×{part[(at + 1)..]}");
                }
                return parts.Count == 0 ? null : string.Join(" + ", parts);
            default: return null;
        }
    }

    // The size of the Blueprint in the hand, when a file on this PC with its name says it (two files of one name must agree).
    private Core.Schematics.SchematicSize? LoadedSize()
    {
        if (placeName is not { } name || library is null) return null;
        Core.Schematics.SchematicSize? found = null;
        foreach (var entry in library.Entries)
        {
            if (entry.Name != name) continue;
            if (found is { } other && other != entry.Size) return null;
            found = entry.Size;
        }
        return found;
    }

    // One line on what is going on.
    private static string StripState(in StripFor now)
    {
        var held = now.Hand;
        switch (held?.Phase)
        {
            case HandPhase.Running:
                return held.Preview.Percent > 0 ? ShaperLocale.Get("panel.strip.state.making_percent", held.Preview.Percent) : ShaperLocale.Get("panel.strip.state.making");
            case HandPhase.Building: return ShaperLocale.Get("panel.strip.state.building");
            case HandPhase.Ready: return ShaperLocale.Get("panel.strip.state.ready");
            case HandPhase.Refused when held.Preview.Id is not null: return ShaperLocale.Get("panel.strip.state.blocked");
        }
        if (now.Done is { } done) return done;
        bool marked = now.Selection.Selection is not null;
        if (held is null || held.Kind == HandKind.Nothing)
        {
            if (marked) return ShaperLocale.Get("panel.strip.state.marked");
            bool one = now.Selection.Pos1 is not null, two = now.Selection.Pos2 is not null;
            if (!one && !two) return ShaperLocale.Get("panel.strip.state.no_area");
            return now.Marks != AreaForm.Sphere ? ShaperLocale.Get("panel.strip.state.one_corner")
                : one ? ShaperLocale.Get("panel.strip.state.centre_set") : ShaperLocale.Get("panel.strip.state.edge_set");
        }
        var tool = held.Tool;
        switch (tool.Kind)
        {
            case HandKind.AreaTool: return marked ? ShaperLocale.Get("panel.strip.state.on_area") : ShaperLocale.Get("panel.strip.state.needs_area");
            case HandKind.Outline: return ShaperLocale.Get("panel.strip.state.outline");
            case HandKind.Curve: return ShaperLocale.Get("panel.strip.state.curve");
            case HandKind.Brush when tool.WantsChange: return ShaperLocale.Get("panel.enter.pick_from");
            case HandKind.Brush when tool.Id != "brush":
                return held.Aim is HandAim.None or HandAim.InAir ? ShaperLocale.Get("panel.strip.state.no_ground")
                    : tool.Id == "brush.flatten" ? ShaperLocale.Get("panel.strip.state.level") : ShaperLocale.Get("panel.strip.state.brush");
            // A tool of another feature: only its own words say what it does.
            case HandKind.Brush or HandKind.Shape when tool.Id is "brush" or HandWords.Place && tool.Click is { Length: > 0 } click: return click;
            case HandKind.Prop when tool.Id.Length == 0: return ShaperLocale.Get("panel.strip.state.hammer");
        }
        if (tool.State is { } state) return state;
        return held.AirMetres is { } metres ? ShaperLocale.Get("panel.strip.state.in_air", metres) : ShaperLocale.Get("panel.strip.state.follows");
    }
}
