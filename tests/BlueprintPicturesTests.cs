using System.Globalization;
using System.Text;
using KilnShaper.Core.Schematics;
using KilnShaper.Panel;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>Opt-in layout evidence, not game screenshots. Rectangles come from production BlueprintCardLayout; SVG text
/// approximates the game's font metrics. Before PNGs were exported before replacing the c8183bd geometry.</summary>
public sealed class BlueprintPicturesTests
{
    [Fact]
    public void Export_blueprint_layout_evidence_when_requested()
    {
        if (Environment.GetEnvironmentVariable("SHAPER_BP_PICTURES") is not { Length: > 0 } output) return;
        Directory.CreateDirectory(output);
        const string phase = "after";
        foreach (var (w, h, scale) in new[] { (1011, 705, 1f), (1280, 720, 1.5f), (1920, 1080, 1f), (3440, 1440, 1.5f) })
            File.WriteAllText(Path.Combine(output, $"{phase}-{w}x{h}.svg"), Render(w, h, scale));
    }

    internal static byte[] Tavern()
    {
        var size = new SchematicSize(12, 8, 20); var cells = new ushort[size.Count];
        for (int z = 0; z < size.Z; z++) for (int y = 0; y < size.Y; y++) for (int x = 0; x < size.X; x++)
        {
            bool wall = x is 0 or 11 || z is 0 or 19;
            bool door = z == 0 && x is >= 5 and <= 7 && y < 5;
            if (y == 0 || wall && !door || y == 7)
                cells[(z * size.Y + y) * size.X + x] = (ushort)(y == 7 ? 0xff02 : 0xff01);
        }
        return SchematicThumbnails.Render(size, cells, new Dictionary<byte, ThumbnailColor> { [1] = new(174, 167, 148), [2] = new(129, 87, 59) }).Png;
    }

    private static string Render(int width, int height, float u)
    {
        var card = PanelChromeLayout.Options(width, height, u, 900, ShaperPanel.HeightFor("blueprints"), false).Card;
        bool compact = PanelChromeLayout.Compact(card.Height - 40 * u, u);
        float x = card.X + 20 * u, y = card.Y + 20 * u, available = card.Width - 40 * u;
        float header = (compact ? 36 : 52) * u, navigation = (compact ? 34 : 68) * u;
        float bodyTop = y + header + navigation;
        var rooms = PanelLayout.BodyAndFooter(card.Height - 40 * u - header - navigation,
            CardFooterLayout.Build(CardFooterTests.Input(900 - 40, u, 1, compact, null), new CardFooterTests.Font(u, 1)).Height, 8 * u, u);
        float browserTop = bodyTop + (compact ? 72 : 222) * u;
        var layout = new BlueprintCardLayout(new(x, browserTop, available, Math.Max(1, bodyTop + rooms.Body - browserTop)), u);
        var svg = new StringBuilder($"<svg xmlns='http://www.w3.org/2000/svg' width='{width}' height='{height}'>");
        string N(float n) => n.ToString("0.##", CultureInfo.InvariantCulture);
        void Box(ShaperRect b, string fill = "#292d3e", string edge = "#837555") => svg.Append($"<rect x='{N(b.X)}' y='{N(b.Y)}' width='{N(b.Width)}' height='{N(b.Height)}' rx='3' fill='{fill}' stroke='{edge}'/>");
        void Text(float x, float y, string t, float size = 15, string ink = "#fffbec") => svg.Append($"<text x='{N(x)}' y='{N(y + size)}' font-family='DejaVu Sans' font-size='{N(size)}' fill='{ink}'>{System.Security.SecurityElement.Escape(t)}</text>");
        void Picture(ShaperRect b, byte[] png) => svg.Append($"<image x='{N(b.X)}' y='{N(b.Y)}' width='{N(b.Width)}' height='{N(b.Height)}' href='data:image/png;base64,{Convert.ToBase64String(png)}'/>");
        void Clip(string id, ShaperRect b) => svg.Append($"<defs><clipPath id='{id}'><rect x='{N(b.X)}' y='{N(b.Y)}' width='{N(b.Width)}' height='{N(b.Height)}'/></clipPath></defs><g clip-path='url(#{id})'>");
        Box(new(0, 0, width, height), "#172b34", "#172b34");
        Text(24, 13, $"MERGED · production window + blueprint geometry · {width}×{height} · UI scale {u}", 13, "#c3b898");
        Box(card, "#222636", "#b99a63");
        Text(x, y, "BLUEPRINTS", 22 * u);
        Text(card.Right - 130 * u, y + 6 * u, "G · World", 14 * u);
        Box(new(x, y + header, available, 28 * u));
        Text(x + 8 * u, y + header + 4 * u, "World tools…  ▾", 13 * u);
        if (compact)
        {
            Box(new(x, bodyTop, available, 28 * u)); Text(x + 8 * u, bodyTop + 4 * u, "Browse  ▾    (also Find & add, Save Blueprint)", 13 * u);
            Box(new(x, bodyTop + 36 * u, 230 * u, 28 * u)); Text(x + 8 * u, bodyTop + 40 * u, "All (6)  ▾", 14 * u);
            Box(new(x + 240 * u, bodyTop + 36 * u, 110 * u, 28 * u)); Text(x + 250 * u, bodyTop + 40 * u, "Refresh", 14 * u);
        }
        else
        {
            Box(new(x, bodyTop, 180 * u, 28 * u)); Text(x + 8 * u, bodyTop + 4 * u, "Save Blueprint", 14 * u);
            Text(x, bodyTop + 38 * u, "All (6)       Mine (4)       This server (1)       Crucible (1)", 15 * u);
            Box(new(x, bodyTop + 72 * u, available, 28 * u), "#1b2030"); Text(x + 8 * u, bodyTop + 76 * u, "Find a blueprint, tag or builder", 14 * u, "#b3bec8");
            Box(new(x, bodyTop + 108 * u, 330 * u, 28 * u), "#1b2030"); Text(x + 8 * u, bodyTop + 112 * u, "Crucible code: KS-XXXX-XXXX", 13 * u);
            Box(new(x, bodyTop + 144 * u, 110 * u, 28 * u)); Text(x + 8 * u, bodyTop + 148 * u, "Refresh", 14 * u);
            Text(x, bodyTop + 180 * u, "Page 1 of 1", 13 * u);
        }
        byte[] png = Tavern();
        Box(layout.Browser); Box(layout.Detail);
        Clip("browser", layout.Browser);
        string[] names = ["tavern", "Garden shed", "Stone cottage", "Village well", "Arch bridge", "Garden wall"];
        var grid = new BlueprintGridLayout(layout.Browser, u, names.Length);
        for (int i = 0; i < names.Length; i++)
        {
            var b = grid.Tile(i); Box(b, i == 0 ? "#33394b" : "#292d3e", i == 0 ? "#edc774" : "#837555");
            float unit = Math.Min(u, b.Height / 72);
            var artArea = new ShaperRect(b.X + 8 * unit, b.Y + 6 * unit, b.Width - 16 * unit, Math.Max(0, b.Height - 64 * unit));
            Picture(BlueprintCardLayout.FitPicture(artArea, 128, 128, u), png);
            Text(b.X + 8 * unit, b.Bottom - 54 * unit, names[i], (int)(15 * unit));
            Text(b.X + 8 * unit, b.Bottom - 34 * unit, i == 0 ? "YOUR SERVER COPY" : "ON THIS PC", (int)(10 * unit), "#c3b898");
            Text(b.X + 8 * unit, b.Bottom - 18 * unit, "12 × 8 × 20 cells", (int)(12 * unit), "#b3bec8");
        }
        svg.Append("</g>");
        Clip("detail", layout.Detail);
        var detail = new BlueprintDetailLayout(layout.Detail, u, 3);
        Text(detail.Name.X, detail.Name.Y, "tavern", 20 * detail.Unit);
        int action = 0;
        foreach (string label in new[] { "Place it", "Save to this PC", "Add to server library" })
        {
            var b = detail.Action(action++);
            Box(b, "#31374a", label == "Place it" ? "#edc774" : "#837555"); Text(b.X + 10 * detail.Unit, b.Y + 7 * detail.Unit, label, 15 * detail.Unit);
        }
        Text(detail.Metadata.X, detail.Metadata.Y, "Your server copy · by Builder", 12 * detail.Unit, "#c3b898");
        Text(detail.Metadata.X, detail.Metadata.Y + 16 * detail.Unit, "12 × 8 × 20 cells · no props", 12 * detail.Unit);
        Picture(BlueprintCardLayout.FitPicture(detail.Picture, 128, 128, u), png);
        svg.Append("</g>");
        Text(layout.Status.X, layout.Status.Y, "Blueprint ready. Save a server copy to your PC to keep one.", 13 * u, "#b3bec8");
        float footer = bodyTop + rooms.Body + 8 * u;
        Text(x, footer + 4 * u, compact ? "Apply · Enter       Back · Esc       Undo" : "Make change · Enter       Esc · Close card       Undo", 14 * u);
        Text(24, height - 24, "Offline layout render, not a game screenshot. Native fonts and widget padding are approximated.", 11, "#a5b6c5");
        svg.Append("</svg>"); return svg.ToString();
    }
}
