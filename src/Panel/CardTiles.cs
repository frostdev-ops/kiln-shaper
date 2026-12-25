using Kiln;
using KilnShaper.Client;

namespace KilnShaper.Panel;

/// <summary>Pictures with their names under them, evenly over the card's width. Pure, in UI units, for the host
/// tests. A bigger Text size gets wider places, fewer in a row, before a name gets smaller.</summary>
internal readonly record struct CardTileGrid(int Columns, float Side, float Place, float NameHeight, float Row)
{
    /// <summary>A picture's side, the least gap beside it, and from a picture to its name.</summary>
    public const float SideUnits = 62, GapUnits = 8, NameGapUnits = 3, RowGapUnits = 7;

    /// <summary>How much smaller a picture is for each 100 % of extra Text size: its name needs the height, and at 140 %
    /// two rows then stand on a 720p card without scrolling.</summary>
    public const float SideGives = 10;

    /// <summary>A name's size at Text size 100 %, the smallest it is drawn at, and its most lines.</summary>
    public const float NameUnits = 13, NameLeast = 10.5f;
    public const int NameLines = 2, Most = 8;

    /// <param name="room">The width the pictures get.</param>
    /// <param name="text">Shaper's Text size.</param>
    /// <param name="most">The most pictures in a row.</param>
    public static CardTileGrid Of(float room, float text, int most = Most)
    {
        float least = SideUnits * Math.Max(1, text);
        int columns = Math.Clamp((int)((room + GapUnits) / (least + GapUnits)), 1, Math.Max(1, most));
        float place = Math.Max(1, (room - GapUnits * (columns - 1)) / columns), side = Math.Min(SideUnits - SideGives * Math.Max(0, text - 1), place);
        float names = MathF.Ceiling(NameUnits * text * BlueprintText.LineEm * NameLines);
        return new(columns, side, place, names, side + NameGapUnits + names + RowGapUnits);
    }

    /// <summary>The height <paramref name="count"/> pictures take.</summary>
    public float Height(int count) => Math.Max(1, (count + Columns - 1) / Columns) * Row - RowGapUnits;
}

/// <summary>Draws the pictures of <see cref="CardTileGrid"/>: Kiln's item slot, and the name on two lines under it, in smaller
/// letters before a word is broken. Between <see cref="Begin"/> and <see cref="End"/>, on the render thread.</summary>
internal sealed class CardTiles
{
    private readonly BlueprintTexts texts = new();
    private CardTileGrid grid;
    private UiKit? kit;
    private float left, top, right, text;
    private int count;

    /// <summary>How many pictures fill <paramref name="rows"/> rows of the grid begun last.</summary>
    public int In(int rows) => rows * grid.Columns;

    public void Begin(UiDraw ui, UiKit k, int most = CardTileGrid.Most)
    {
        var c = ui.Cursor;
        (kit, left, top, right, count, text) = (k, c.ScreenX, c.ScreenY, c.ScreenX + c.AvailWidth, 0, ShaperTextScale.Of(k));
        grid = CardTileGrid.Of(CardRows.Room(ui, k), text, most);
        texts.Begin(k);
    }

    /// <summary>The next picture; true when it was clicked. <paramref name="icon"/>: the item it shows (0: <paramref name="glyph"/>, or a
    /// hammer).</summary>
    public bool Tile(string id, uint icon, string name, bool selected, UiImage? glyph = null)
    {
        var k = kit!;
        float x = left + count % grid.Columns * k.U(grid.Place + CardTileGrid.GapUnits), y = top + count / grid.Columns * k.U(grid.Row), side = k.U(grid.Side);
        count++;
        var (clicked, item) = FeelDraw.Slot(k, id, x, y, x + side, y + side, icon == 0 ? null : Ui.ItemImage(new(icon)), selected);
        if (icon == 0) Drawn(k, glyph, x, y, side);
        var words = texts.Fit(name, GameTextStyle.UiControl, CardTileGrid.NameUnits * text, CardTileGrid.NameLeast, k.U(grid.Place), k.U(grid.NameHeight), CardTileGrid.NameLines);
        BlueprintTexts.Draw(k, words, x, y + side + k.U(CardTileGrid.NameGapUnits), GameTextStyle.UiControl, selected ? UiToken.Ink : UiToken.Sub);
        if (item.Hovered && words.Cut) k.Tip(x, y - k.U(22), name, right); // a name of a mod's own, longer than any the game has
        return clicked;
    }

    /// <summary>What a slot shows without an item: Shaper's own icon, or a hammer.</summary>
    internal static void Drawn(UiKit k, UiImage? glyph, float x, float y, float side)
    {
        if (glyph is null) k.IconOr("icons.genericIcons.build", x + side * .2f, y + side * .2f, side * .6f, Color.White);
        else PanelLayout.Picture(k.Draw, k, glyph, x + side * .14f, y + side * .14f, side * .72f);
    }

    /// <summary>The pictures' space, as an item: the card never ends on a bare cursor move.</summary>
    public void End(UiDraw ui)
    {
        if (count > 0) PanelLayout.ClaimAt(ui, kit!, left, top, right - left, kit!.U(grid.Height(count)));
    }

    /// <summary>"Previous" and "Next" where there is another page; answers -1, 1 or 0. <paramref name="words"/> stand after them.</summary>
    public static int Pager(UiDraw ui, UiKit k, string id, bool previous, bool next, string words)
    {
        int step = 0;
        if (previous || next)
        {
            if (CardRows.Button(ui, k, ShaperLocale.Get("panel.blueprints.previous") + "##" + id + ".previous", disabled: !previous)) step = -1;
            if (CardRows.Button(ui, k, ShaperLocale.Get("panel.blueprints.next") + "##" + id + ".next", disabled: !next, beside: true)) step = 1;
            if (words.Length > 0) CardRows.Words(ui, k, words);
        }
        else CardRows.Say(ui, k, words);
        return step;
    }
}
