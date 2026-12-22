using System.Globalization;
using System.Security;
using System.Text;
using KilnShaper.Panel;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>Offline layout evidence, not screenshots of Enshrouded. Card placement, grid/number sizes and row wrapping
/// use the production geometry. Legacy sequences/formulas are retained from c8183bd. Fonts and native widget padding
/// are approximations; the game is not available in this lane. No render output belongs in the repository.</summary>
public sealed class TabCardPicturesTests
{
    [Fact]
    public void Export_before_and_after_card_layouts_when_requested()
    {
        if (Environment.GetEnvironmentVariable("SHAPER_TAB_PICTURES") is not { Length: > 0 } output) return;
        Directory.CreateDirectory(output);
        foreach (string id in new[] { "water", "curve", "fill", "shapes", "ground", "copy", "area", "props", "chests", "zones", "tuning", "settings" })
        foreach (var (w, h, scale) in new[] { (1280, 720, 1.5f), (1920, 1080, 1f), (3440, 1440, .75f) })
        foreach (bool before in new[] { true, false })
            File.WriteAllText(Path.Combine(output, $"{id}-{(before ? "before" : "after")}-{w}x{h}.svg"), Render(id, w, h, scale, before));
    }

    private static string Render(string id, int w, int h, float scale, bool before)
    {
        string jobId = id == "water" ? "fill" : id == "curve" ? "area" : id;
        var job = ShaperJobs.Ring.Concat(ShaperJobs.Pills).Single(j => j.Id == jobId);
        var card = before ? new ShaperUiLayout(w, h, scale).Options(job.Width, ShaperPanel.HeightFor(jobId), false).Card
            : PanelChromeLayout.Options(w, h, scale, job.Width, ShaperPanel.HeightFor(jobId), false).Card;
        bool compact = !before && PanelChromeLayout.Compact(card.Height - 40 * scale, scale);
        var svg = new StringBuilder($"<svg xmlns='http://www.w3.org/2000/svg' width='{w}' height='{h}'>");
        svg.Append("<rect width='100%' height='100%' fill='#172b34'/><g font-family='DejaVu Sans' fill='#fffbec'>");
        string N(float n) => n.ToString("0.##", CultureInfo.InvariantCulture);
        void Text(float x, float y, string text, float size, string ink = "#fffbec") => svg.Append($"<text x='{N(x)}' y='{N(y)}' font-size='{N(size)}' fill='{ink}'>{SecurityElement.Escape(text)}</text>");
        void Box(float x, float y, float width, float height, string fill = "#2f3245", string stroke = "#b0945c") =>
            svg.Append($"<rect x='{N(x)}' y='{N(y)}' width='{N(Math.Max(1, width))}' height='{N(Math.Max(1, height))}' rx='3' fill='{fill}' stroke='{stroke}'/>");
        Text(32, 36, $"{id} · {(before ? "BEFORE c8183bd" : "AFTER ui-tabs")} · {w}×{h} · requested UI scale {scale.ToString(CultureInfo.InvariantCulture)}", 20);
        Text(32, 62, "Source-driven layout render, not a game screenshot. Native fonts, widget padding and scroll behaviour need a client.", 15, "#c2c6ce");
        Box(card.X, card.Y, card.Width, card.Height, "#242737");
        float x = card.X + 20 * scale, y = card.Y + 26 * scale;
        float available = card.Width - 40 * scale;
        Text(x, y, job.Title, 18 * scale, "#e2bd73");
        float bottom = card.Bottom - (id == "settings" ? 20 : compact ? 68 : 126) * scale;
        y += (compact ? 24 : 44) * scale;
        if (!before)
        {
            Box(x, y, available, 28 * scale);
            Text(x + 8 * scale, y + 20 * scale, compact ? "World tools…  ▾" : "Loot chests · Zones · Tool tuning · Settings", 12 * scale);
            y += (compact ? 36 : 68) * scale;
        }
        svg.Append($"<defs><clipPath id='body'><rect x='{N(x)}' y='{N(y)}' width='{N(available)}' height='{N(Math.Max(1, bottom-y))}'/></clipPath></defs><g clip-path='url(#body)'>");
        void Note(string text)
        {
            int columns = Math.Max(8, (int)(available / (7 * scale)));
            var words = text.Split(' '); string line = "";
            foreach (string word in words)
            {
                if (line.Length > 0 && line.Length + word.Length + 1 > columns)
                { Text(x, y + 14 * scale, line, 13 * scale, "#c2c6ce"); y += 18 * scale; line = ""; }
                line += (line.Length > 0 ? " " : "") + word;
            }
            if (line.Length > 0) { Text(x, y + 14 * scale, line, 13 * scale, "#c2c6ce"); y += 22 * scale; }
        }
        void Heading(string text) { Text(x, y + 17 * scale, text, 15 * scale, "#e2bd73"); y += 27 * scale; }
        void Buttons(string[] labels, bool selected = false)
        {
            float[] widths = labels.Select(t => (t.Length * 7f + 44) * scale).ToArray();
            var breaks = PanelLayout.Wrap(widths, available, 8 * scale, out var fitted);
            float px = x;
            for (int i = 0; i < labels.Length; i++)
            {
                if (breaks[i]) { px = x; y += 34 * scale; }
                Box(px, y, fitted[i], 28 * scale, selected && i == 0 ? "#575047" : "#343749");
                Text(px + 8 * scale, y + 19 * scale, labels[i], 12 * scale);
                px += fitted[i] + 8 * scale;
            }
            y += 36 * scale;
        }
        void Pages(string[] pages)
        {
            if (!before && TabCardControls.CompactPages(available, scale, pages.Length, bottom - y)) Buttons([pages[0] + "  ▾"]);
            else Buttons(pages, true);
        }
        void Number(string label)
        {
            if (!before) Note(label);
            if (before && id == "settings")
            {
                Box(x, y + 10 * scale, 260 * scale, 8 * scale, "#6b716e");
                Text(x, y + 43 * scale, label, 13 * scale); y += 54 * scale; return;
            }
            float slider = before ? 250 * scale : TabCardControls.NumberWidths(available, scale).Slider * scale;
            float stepper = before ? 40 * scale : TabCardControls.NumberWidths(available, scale).Stepper * scale;
            Box(x, y, stepper, 28 * scale); Text(x + 12 * scale, y + 20 * scale, "−", 15 * scale);
            Box(x + stepper + 8 * scale, y + 10 * scale, slider, 8 * scale, "#6b716e");
            Box(x + stepper + 8 * scale + slider + 8 * scale, y, stepper, 28 * scale);
            Text(x + stepper + slider + 28 * scale, y + 20 * scale, "+", 15 * scale);
            if (before) Text(x + stepper + 8 * scale, y + 45 * scale, label, 13 * scale);
            y += (before ? 54 : 36) * scale;
        }
        void Tiles(int count, params string[] names)
        {
            var grid = before && id == "chests" ? new TabCardGrid(4, 48 * scale, (available - 4 * 48 * scale) / 3, 88 * scale)
                : TabCardControls.Grid(available, scale, id == "chests" ? 64 : 70);
            for (int i = 0; i < count; i++)
            {
                var tile = grid.Tile(x, y, i);
                Box(tile.X, tile.Y, tile.Width, tile.Height, i == 0 ? "#575047" : "#343749");
                Text(tile.X + 7 * scale, tile.Y + 36 * scale, "◇", 25 * scale, "#b8c5bd");
                Text(tile.X, tile.Bottom + 17 * scale, names.Length == 0 ? "Prop " + (i + 1) : names[i % names.Length], 11 * scale);
            }
            y += grid.Height(count) + 8 * scale;
        }
        switch (id)
        {
            case "props":
                if (!before) { Pages(TabCardControls.PropsPages); Buttons(["Preview prop"]); if (!compact) Note("Selected: Oak chair · Enter places it; Esc drops the preview."); }
                else { Heading("Object you aim at"); Note("Aim at an object to pick it up, copy it or place more of it."); }
                if (!compact) { Heading("Choose a prop"); Note(before ? "Props are kept in the world. They give nothing back when taken apart." : ShaperLocale.In("en", "props.panel.kept_note")); }
                if (compact) Buttons(["Search props…", "All ▾"]);
                else { Buttons(["Search props…"]); Pages(["All", "Furniture", "Walls", "Lights"]); }
                Tiles(24); Buttons(["Previous props", "More props", "Refresh props"]);
                if (before) { Number("Distance"); Number("Up or down"); Number("Turn left or right"); Number("Tilt forward or back"); Number("Tilt sideways"); Buttons(["Preview prop"]); }
                break;
            case "chests":
                if (!before) { Pages(TabCardControls.ChestPages); Buttons(["Preview new chest", "Use aimed chest"]); Note("Choose what the chest should hold on the Loot page first."); }
                else Note("Make a chest that fills with loot, or change an existing chest. Players need no mod to open it.");
                Heading("Chest look"); Buttons(["Search chest look…"]); Tiles(12, "Wood", "Iron", "Gold");
                if (before) { Heading("Loot"); Tiles(12); Number("Gear level"); Number("Stacks per fill"); Heading("Refill"); Number("Minutes"); Heading("Rarest loot"); Heading("Lock"); Buttons(["Place chest at aim", "Apply to aimed chest"]); }
                break;
            case "zones":
                if (!before) { Pages(TabCardControls.ZonePages); Buttons(["Preview new zone"]); }
                Note("Zone and altar changes have no undo.");
                if (compact)
                {
                    // New zone shares the short no-undo notice's row in the real card.
                    float newY = y - 22 * scale;
                    Box(x + 310 * scale, newY, 110 * scale, 28 * scale);
                    Text(x + 318 * scale, newY + 19 * scale, "New zone", 12 * scale);
                    y += 14 * scale;
                    Buttons(["Rules ▾"]);
                    foreach (var pair in new[] { ("○ No building or dismantling", "○ No ground changes"), ("○ No gliding", "○ No respawning here"), ("○ Visitors can't take things", "") })
                    {
                        Text(x, y + 18 * scale, pair.Item1, 13 * scale);
                        Text(x + 300 * scale, y + 18 * scale, pair.Item2, 13 * scale);
                        y += 28 * scale;
                    }
                }
                else
                {
                    Buttons(["Refresh zones", "New zone"]);
                    if (before) { Heading("Zones in this world"); for (int i = 0; i < 8; i++) { Buttons(["Zone " + (i + 1), "Jump to"]); Note("No building · No gliding"); } }
                    else Note("Enter saves the preview; Esc drops it.");
                    Heading("Create a zone"); Buttons(["Use the marked area", "Follow aimed Flame Altar"]);
                    foreach (string rule in new[] { "No building or dismantling", "No ground changes", "No gliding", "No respawning here", "Visitors can interact, but can't take" }) Note("○  " + rule);
                    if (before) Buttons(["Preview new zone"]);
                }
                break;
            case "tuning":
                if (!before) { Pages(TabCardControls.TuningPages); Buttons(["Preview value"]); Note("server · Pickaxe size and damage"); }
                if (before) { Note("Change tool sizes for everyone, or give a group its own values."); foreach (string tier in new[] { "Server", "Admin", "Trusted", "Builder", "Limited" }) Buttons([tier]); }
                else if (compact) Buttons(["Server ▾", "Pickaxe ▾", "Refresh"]);
                else { Pages(["Server", "Admin", "Trusted", "Builder", "Limited"]); Pages(["Pickaxe", "Rake", "Overgrowth", "Decay", "Mining", "Shroud"]); }
                if (!compact) Buttons(["Refresh"]);
                if (before) foreach (string field in new[] { "Pickaxe size and damage", "Rake strength", "Overgrowth strength", "Decay strength", "Mine any material", "Build in the shroud" }) Buttons([field]);
                else if (!compact) { Heading("Pickaxe size and damage"); Note("Enter saves the preview; Esc drops it. Tool tuning has no undo."); }
                Number("Size multiplier");
                if (compact) Note("Enter saves the preview; Esc drops it. Tool tuning has no undo.");
                Note("What counts on this server now: 1");
                if (before) Buttons(["Preview value"]);
                break;
            case "settings":
                if (!before) Pages(TabCardControls.SettingsPages);
                float fullWidth = available;
                if (before) available = (available - 20 * scale) / 2;
                Heading("Preview"); Number("Preview detail");
                Note(before ? "○ Keep showing the selection after leaving Shaper mode" : "○ Keep selection visible"); Note("○ Show what the brush will change");
                if (!compact) Note("While you hold the Shaper Brush, a see-through shape shows what it would change: blue for ground it adds or repaints, red for ground it takes away.");
                if (before) { float saveX = x; x += available + 20 * scale; y = card.Y + 52 * scale; Heading("Undo"); Note("The server keeps your newest 64 undo steps. They are lost at a restart."); Heading("Kept areas"); Buttons(["Refresh kept areas"]); Note("Your kept areas add extra Flame Altars to the world's list."); x = saveX; }
                else { Heading("Tips"); Note("○ Show control reminders"); }
                available = fullWidth;
                break;
            case "curve":
                Tiles(4, "Box", "Ball", "Column", "Curve");
                Note("Left click point by point, or hold and sweep to draw. Right click moves the nearest point.");
                Heading("Shape"); Buttons(["Round tube", "Flat road or wall"]); Number("Radius (cells)");
                Heading("Points"); if (!before) Note("No points yet. G returns to the world. A loop needs at least 3 points.");
                Buttons(["Close the loop", "Remove last point", "Start over"]);
                break;
            case "water":
                Tiles(4, "Fill", "Swap", "Walls", "More"); Note("Area 16 × 8 × 16 cells · Fill with Water");
                if (!before) Note("Water fills open space in the marked area. Use Fill, not a brush. It can flow beyond the area, and drained water can flow back.");
                Heading("Material"); Tiles(1, "Water"); Buttons(["More options"]);
                break;
            default:
                if (compact && id != "area") Buttons([id == "ground" ? "Smooth ▾" : id == "shapes" ? "Ball ▾" : "Fill ▾"]);
                else if (!compact) Tiles(4, id == "ground" ? "Raise" : id == "area" ? "Box" : "Fill", "More");
                if (id == "area")
                {
                    if (compact) { Buttons(["Resize or move ▾"]); Buttons(["Grow", "Shrink", "Move the area"]); }
                    else { Note("16 × 8 × 16 cells · 2,048 cells"); Buttons(["Clear the area", "Corner 1", "Corner 2"]); }
                    Number("Cells");
                    if (compact) Buttons(["All sides ▾"]);
                    if (!compact) Buttons(["Grow", "Shrink", "Move the area"]);
                    else Note("Choose one side to move the area. All sides only grows or shrinks it.");
                }
                else if (id == "shapes") { Number("Size: cells from the middle"); Number("Height in cells"); Heading("Material"); Tiles(1, "Stone"); Buttons(["Place it in the world"]); }
                else if (id == "ground") { if (compact) Buttons(["Start shaping"]); Number("Brush size in cells"); Number(before ? "Strength" : "Strength (%)"); Buttons(["Firm edge", "Fading edge", "Soft edge"]); Note(before ? "Each dab is one undo step." : "Each stroke is one undo step."); if (!compact) Buttons(["Start shaping"]); }
                else if (id == "copy") { Note("Area 16 × 8 × 16 cells"); Buttons(["Turn 90°", "Mirror east–west", "Mirror north–south"]); Number("Copies"); Buttons(["Place a copy in the world"]); }
                else { Note("Area 16 × 8 × 16 cells"); Heading("Material"); Tiles(1, "Stone"); Number("Wall thickness in cells"); Buttons(["More options"]); }
                break;
        }
        svg.Append("</g>");
        if (id != "settings")
        {
            float fy = Math.Max(card.Y + 45 * scale, bottom + 8 * scale);
            Box(x, fy, available, Math.Max(24, card.Bottom - fy - 12 * scale), "#242737");
            Text(x + 8 * scale, fy + 19 * scale, "Preview / server feedback", 12 * scale, "#c2c6ce");
            Text(x + 8 * scale, fy + 41 * scale, compact ? "Apply · Enter     Back · Esc     Undo" : "Make change · Enter     Esc     Undo", 12 * scale);
        }
        Text(32, h - 30, "Bounded bodies scroll; pages and primary actions come first. Production window scale; native fonts/padding approximated.", 14, "#c2c6ce");
        svg.Append("</g></svg>"); return svg.ToString();
    }
}
