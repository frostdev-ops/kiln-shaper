using System.Globalization;
using System.Text;
using KilnShaper.Client;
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
            foreach (string lang in new[] { "en-us", "ko-kr" })
                foreach (float text in new[] { 1f, 1.4f })
                {
                    using var locale = ShaperLocale.Scope(JsonLocale.FromFolder(Path.Combine(TuningTests.FindRoot(), "locales"), lang));
                    File.WriteAllText(Path.Combine(output, $"{phase}-{w}x{h}-{lang[..2]}-{text * 100:0}.svg"), Render(w, h, scale, text));
                }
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

    private static string Render(int width, int height, float u, float ts)
    {
        var card = PanelChromeLayout.Options(width, height, u, 900, ShaperPanel.HeightFor("blueprints"), false).Card;
        bool compact = PanelChromeLayout.Compact(card.Height - 40 * u, u);
        float x = card.X + 20 * u, y = card.Y + 20 * u, available = card.Width - 40 * u;
        float header = (compact ? 36 : 52) * u, navigation = (compact ? 34 : 68) * u;
        float bodyTop = y + header + navigation;
        var rooms = PanelLayout.BodyAndFooter(card.Height - 40 * u - header - navigation,
            CardFooterLayout.Build(CardFooterTests.Input(900 - 40, u, 1, compact, null), new CardFooterTests.Font(u, 1)).Height, 8 * u, u);
        // the body as the player sees it: Kiln's padding inside its frame, and scrolled down to the lists where they need it
        var body = new ShaperRect(x, bodyTop, available, rooms.Body);
        var room = BlueprintCardLayout.Inside(body, u);
        float above = (compact ? 100 : 335) * u, beside = room.Width - 16 * u;
        float lists = BlueprintCardLayout.HeightFor(room.Height - above, beside, u, ts, 0), top = room.Y - Math.Clamp(above + lists - room.Height, 0, above);
        var layout = new BlueprintCardLayout(new(room.X, top + above, beside, lists), u, ts);
        var svg = new StringBuilder($"<svg xmlns='http://www.w3.org/2000/svg' width='{width}' height='{height}'>");
        string N(float n) => n.ToString("0.##", CultureInfo.InvariantCulture);
        void Box(ShaperRect b, string fill = "#292d3e", string edge = "#837555") => svg.Append($"<rect x='{N(b.X)}' y='{N(b.Y)}' width='{N(b.Width)}' height='{N(b.Height)}' rx='3' fill='{fill}' stroke='{edge}'/>");
        void Text(float x, float y, string t, float size = 15, string ink = "#fffbec") => svg.Append($"<text x='{N(x)}' y='{N(y + size)}' font-family='Liberation Sans, Noto Sans CJK KR' font-size='{N(size)}' fill='{ink}'>{System.Security.SecurityElement.Escape(t)}</text>");
        void Picture(ShaperRect b, byte[] png) => svg.Append($"<image x='{N(b.X)}' y='{N(b.Y)}' width='{N(b.Width)}' height='{N(b.Height)}' href='data:image/png;base64,{Convert.ToBase64String(png)}'/>");
        void Clip(string id, ShaperRect b) => svg.Append($"<defs><clipPath id='{id}'><rect x='{N(b.X)}' y='{N(b.Y)}' width='{N(b.Width)}' height='{N(b.Height)}'/></clipPath></defs><g clip-path='url(#{id})'>");
        Box(new(0, 0, width, height), "#172b34", "#172b34");
        Text(24, 13, $"MERGED · production window + blueprint geometry · {width}×{height} · UI scale {u}", 13, "#c3b898");
        Box(card, "#222636", "#b99a63");
        Text(x, y, "BLUEPRINTS", 22 * u);
        Text(card.Right - 130 * u, y + 6 * u, "G · World", 14 * u);
        Box(new(x, y + header, available, 28 * u));
        Text(x + 8 * u, y + header + 4 * u, "World tools…  ▾", 13 * u);
        Box(body);
        Clip("body", body);
        void Row(float at, float w, string words, string fill = "#31374a", float indent = 0)
        {
            Box(new(room.X + indent * u, top + at * u, w * u, 32 * u), fill); Text(room.X + (indent + 8) * u, top + (at + 5) * u, words, 14 * u);
        }
        if (compact)
        {
            Row(0, 420, "Browse  ▾    (also Find & add, Save Blueprint)");
            Row(48, 230, "All (6)  ▾"); Row(48, 110, "Refresh", indent: 240);
        }
        else
        {
            Row(0, 195, "Save Blueprint");
            Text(room.X, top + 55 * u, "All (6)       Mine (4)       This server (1)       Crucible (1)", 15 * u);
            Row(102, 200, "Find a blueprint, tag or builder", "#1b2030"); Row(157, 300, "Crucible code: KS-XXXX-XXXX", "#1b2030");
            Row(212, 160, "All tags  ▾"); Row(262, 110, "Refresh");
            Text(room.X, top + 305 * u, "Page 1 of 1", 13 * u);
        }
        byte[] png = Tavern();
        Box(layout.Browser); Box(layout.Detail);
        Clip("browser", layout.Browser);
        // the words go through the card's own classes, with Liberation Sans' widths standing in for the game's font
        BlueprintFitter fit = (t, _, size, smallest, w, h, most) => BlueprintText.Fit(t, size, smallest, w, h, most, u, (x, z) => RingTextFont.Measure(x, z * u));
        void Words(BlueprintText? t, float x, float y, string ink = "#fffbec", float step = 0)
        {
            for (int i = 0; t is not null && i < t.Lines.Count; i++)
                Text(x, y + i * (step > 0 ? step : t.Size * BlueprintText.LineEm * u), t.Lines[i], t.Size * u, ink);
        }
        string[] names = ["tavern", "Garden shed", "The old watermill by the river", "Village well", "my_very_long_castle_name_v12", "Garden wall"];
        string size = ShaperLocale.Get("panel.blueprints.size", 12, 8, 20);
        var pane = BlueprintCardLayout.Inside(layout.Browser, u);
        var grid = new BlueprintGridLayout(pane, u, names.Length);
        for (int i = 0; i < names.Length; i++)
        {
            var b = grid.Tile(i); Box(b, i == 0 ? "#33394b" : "#292d3e", i == 0 ? "#edc774" : "#837555");
            string source = ShaperLocale.Get(i == 0 ? "panel.blueprints.source.server_copy" : "panel.blueprints.source.pc").ToUpperInvariant();
            var t = BlueprintTileLayout.Of(b, u, ts, names[i], source, i % 2 == 0 ? "" : "Builder", size, fit);
            Picture(BlueprintCardLayout.FitPicture(t.Picture, 128, 128, u), png);
            Words(t.Name, t.X, t.NameTop); Words(t.Source, t.X, t.SourceTop, "#c3b898"); Words(t.Size, t.X, t.SizeTop, "#b3bec8");
        }
        svg.Append("</g>");
        Clip("detail", layout.Detail);
        BlueprintAction[] actions = [BlueprintAction.Place, BlueprintAction.SaveToPc, BlueprintAction.AddToServerLibrary];
        pane = BlueprintCardLayout.Inside(layout.Detail, u);
        var words = new BlueprintDetailText(pane, u, ts, actions.Length, names[2],
            ShaperLocale.Get("panel.blueprints.by", ShaperLocale.Get("panel.blueprints.source.server_copy"), "Builder") + " · " + ShaperLocale.Get("panel.blueprints.local_remote_changed"),
            string.Join(" · ", size, BlueprintBrowser.TerrainText(true), ShaperLocale.Get("panel.blueprints.props", 12), BlueprintBrowser.TagText("village"), BlueprintBrowser.TagText("decoration")), fit);
        var detail = words.Layout;
        Words(words.Name, detail.Name.X, detail.Name.Y, step: detail.NameStep);
        for (int i = 0; i < actions.Length; i++)
        {
            var b = detail.Action(i); string plain = BlueprintBrowser.Label(actions[i]);
            var label = words.Action(i, plain, i == 1 ? ShaperLocale.Get("panel.blueprints.unavailable", plain) : plain);
            Box(b, "#31374a", i == 0 ? "#edc774" : "#837555");
            Words(label, b.X + 10 * detail.Unit, b.Y + (b.Height - label.Lines.Count * label.Size * BlueprintText.LineEm * u) / 2, i == 1 ? "#a8b2c2" : "#fffbec");
        }
        Words(words.From, detail.Metadata.X, detail.Metadata.Y, "#c3b898", detail.MetadataStep);
        Words(words.Holds, detail.Metadata.X, words.HoldsTop, step: detail.MetadataStep);
        Picture(BlueprintCardLayout.FitPicture(detail.Picture, 128, 128, u), png);
        svg.Append("</g>");
        Text(layout.Status.X, layout.Status.Y, "Blueprint ready. Save a server copy to your PC to keep one.", 13 * u, "#b3bec8");
        svg.Append("</g>");
        float footer = bodyTop + rooms.Body + 8 * u;
        Text(x, footer + 4 * u, compact ? "Apply · Enter       Back · Esc       Undo" : "Make change · Enter       Esc · Close card       Undo", 14 * u);
        Text(24, height - 24, "Offline layout render, not a game screenshot. Native fonts and widget padding are approximated.", 11, "#a5b6c5");
        svg.Append("</svg>"); return svg.ToString();
    }
}
