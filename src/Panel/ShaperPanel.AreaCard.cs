using System.Globalization;
using Kiln;
using KilnShaper.Protocol;
using KilnShaper.Selections;

namespace KilnShaper.Panel;

/// <summary>The Area card: the shape, its steps until the area is marked, its size, and growing, shrinking and moving it. The clicks
/// themselves happen in the world, so the card makes nothing (its footer goes back there).</summary>
public sealed partial class ShaperPanel
{
    private void DrawArea(UiDraw ui, UiKit k)
    {
        if (CompactCard)
        {
            if (areaPages.Words != footerWords) areaPages = (footerWords, [ShaperLocale.Get("panel.area.pages.mark"), ShaperLocale.Get("panel.area.pages.resize")]);
            TabCardControls.Pages(ui, k, "area.pages", areaPages.Names, ref areaPage);
        }
        var s = session.Selection;
        var area = session.Area;
        bool curve = area.Chosen == AreaForm.Curve || s.Selection?.Shape == SelectionShape.Curve;
        if (!CompactCard || areaPage == 0)
        {
            DrawVariantTiles(ui, k);
            if (curve) DrawCurveArea(ui, k);
            else
            {
                if (!AreaMarked(area, s)) DrawAreaGuide(ui, k, area, s);
                if (s.Selection is not null) DrawMarkedArea(ui, k);
                bool grid = BlockGridShown;
                if (Switch(ui, ChipLabel(ShaperLocale.Get("panel.area.block_grid"), "area.grid"), ref grid)) SetBlockGrid(grid);
                DrawAreaButtons(ui, k, area);
            }
        }
        if (CompactCard && areaPage == 0) return;
        if (curve && !CompactCard && (s.Selection?.Curve?.Points.Count ?? 0) < 2) return; // nothing to move yet, and its steps need the room
        if (!CompactCard) Section(ui, k, curve ? ShaperLocale.Get("panel.area.move") : ShaperLocale.Get("panel.area.resize_heading"));
        CellsRow(ui, k, "area.cells", ShaperLocale.Get("panel.row.distance"), ref resizeBy, 1, 256);
        // a curve has no sides to grow: its size is set above
        DrawSides(ui, k, allSides: !curve);
        DrawAreaResizeActions(ui, k, curve);
    }

    private (int Words, string[] Names) areaPages = (-1, []);

    /// <summary>How far Grow, Shrink and Move go: the card's own number, not Raise's or Move's.</summary>
    private int resizeBy = 1;

    private bool? showBlockGrid;

    /// <summary>Whether the marked area draws its block grid (<see cref="Client.ShaperClientSettings.ShowBlockGrid"/>).</summary>
    internal bool BlockGridShown =>
        showBlockGrid ??= Config.Find("kiln-shaper-client") is ModConfig<Client.ShaperClientSettings> c ? c.Value.ShowBlockGrid : session.ShowBlockGrid;

    /// <summary>Turns the block grid on or off at once and saves the switch on Kiln's tick thread.</summary>
    internal void SetBlockGrid(bool show)
    {
        showBlockGrid = show;
        session.ShowBlockGrid = show;
        SaveOnTick((out string error) => Preview.BlockGrid.SaveSetting(Config.Find("kiln-shaper-client"), show, out error),
            ShaperLocale.Get("panel.settings.not_saved"));
    }

    /// <inheritdoc/>
    public bool CoversArea => State.Open && (Palette.Open || job?.Id != "area" && sideShown is null); // read by the frame, without the lock

    /// <summary>Both corners are set and nothing is being drawn: the steps have nothing left to say.</summary>
    internal static bool AreaMarked(AreaView area, ShaperSelectionState s) => s.Selection is not null && !area.Drawing;

    // The Area card's step guide, kept while nothing it shows changed (the card draws every frame; the guide's words only
    // change on a click, an answer, a new binding or language).
    private IReadOnlyList<GuideStep> areaGuide = [];
    private (AreaForm Shape, ShaperSelectionState? Selection, AreaView? View, double Cell, object? Keys, long Minute) areaGuideFor;

    /// <summary>The chosen shape's steps: a gold disc with its number for the next step, a green disc with a check for a done
    /// one, a muted disc for a later one; notes under them in muted words.</summary>
    private void DrawAreaGuide(UiDraw ui, UiKit k, AreaView area, ShaperSelectionState s)
    {
        var key = (area.Chosen, s, area, cellSize, (object?)Client.ShaperShortcuts.Display, Clock() / 60_000);
        if (key != areaGuideFor) { areaGuideFor = key; areaGuide = AreaGuide.Steps(area.Chosen, s, area, cellSize); }
        if (areaGuide.Count == 0) return;
        var c = ui.Cursor;
        float x = c.ScreenX, y = c.ScreenY, disc = k.U(18), gap = k.U(8), line = k.U(4), px = k.U(Sz(k, CardBody.Text)), small = k.U(Sz(k, CardBody.SmallText));
        float wrap = Math.Max(1, c.AvailWidth - disc - gap - k.U(2));
        foreach (var step in areaGuide)
        {
            float h = ui.MeasureText(step.Text, px, wrap).Height, row = Math.Max(disc, h);
            float cx = x + disc / 2, cy = y + Math.Min(row, disc) / 2;
            if (step.Number > 0)
            {
                switch (step.State)
                {
                    case GuideState.Done:
                        FeelDraw.Disc(ui, cx, cy, disc / 2, FeelLook.Good);
                        FeelDraw.Check(ui, cx, cy, disc * .64f, Math.Max(1, k.U(2)), FeelLook.DarkInk);
                        break;
                    default:
                        string number = step.Number.ToString(CultureInfo.InvariantCulture);
                        bool now = step.State == GuideState.Now;
                        FeelDraw.Disc(ui, cx, cy, disc / 2, now ? FeelLook.Gold : FeelLook.Fade(FeelLook.Muted, .55f));
                        var size = ui.MeasureText(number, small, 0);
                        ui.DrawText(UiLayer.Window, cx - size.Width / 2, cy - size.Height / 2, number, FeelLook.DarkInk, small, 0);
                        break;
                }
            }
            var ink = step.State switch
            {
                GuideState.Now when step.Number > 0 => k.TokenColor(UiToken.Ink),
                GuideState.Done => k.TokenColor(UiToken.Sub),
                _ => FeelLook.Muted,
            };
            ui.DrawText(UiLayer.Window, x + disc + gap, y + Math.Max(0, (disc - Math.Min(h, disc)) / 2), step.Text, ink, px, wrap);
            y += row + line;
        }
        PanelLayout.Block(ui, k, x, c.ScreenY, x + c.AvailWidth, y);
    }

    /// <summary>The card's buttons for the chosen shape: the two corners (a sphere's centre and edge) where I aim, or an
    /// outline's point, finish and remove.</summary>
    private void DrawAreaButtons(UiDraw ui, UiKit k, AreaView area)
    {
        switch (area.Chosen)
        {
            case AreaForm.Outline:
                switch (ButtonRow(ui, k, "outline",
                [
                    new(ChipLabel(ShaperLocale.Get("panel.area.point_here"), "outline.add")),
                    new(ChipLabel(ShaperLocale.Get("panel.area.finish"), "outline.finish"), Disabled: !area.Drawing),
                    new(ChipLabel(ShaperLocale.Get("panel.area.undo_point"), "outline.undo"), Disabled: !area.Drawing || area.Points.Length == 0),
                ]))
                {
                    case 0: AtAim("pos1"); break;
                    case 1: RequestFromUi("pos2"); break;
                    case 2: RequestFromUi(PolygonOperation.ClientOp, new ShaperArgs().Set("#0", "undo")); break;
                }
                break;
            default:
                bool ball = area.Chosen == AreaForm.Sphere;
                int corner = ButtonRow(ui, k, ball ? "ball" : "corners",
                [
                    new(ChipLabel(ball ? ShaperLocale.Get("panel.area.centre_here") : ShaperLocale.Get("panel.area.corner1"), "corner.1")),
                    new(ChipLabel(ball ? ShaperLocale.Get("panel.area.edge_here") : ShaperLocale.Get("panel.area.corner2"), "corner.2")),
                ]);
                if (corner >= 0) AtAim(corner == 0 ? "pos1" : "pos2");
                break;
        }
    }

    /// <summary>A "… where I aim" button: the corner, centre, edge or outline point goes on the cell under the crosshair, as a
    /// click in the world puts it, never where the player stands. With nothing aimed at it says why, as a click does (the aim's
    /// own reason, else "aim first"; Plan View's cursor waits while the card is open), and sends nothing.</summary>
    internal void AtAim(string op)
    {
        if (session.Aim is { } aim)
        {
            // What was drawn point by point only goes at the second click, as in the world.
            var area = session.Area;
            if (area.Drawing ? !AreaShapes.TooFar(aim, area.Points, session.Grid.CellSize) || replaceDrawn.Allows(area.Revision, area.Points.Length)
                : replaceDrawn.Allows(session.Selection)) RequestFromUi(op, new ShaperArgs().Set("pos", aim));
            return;
        }
        CardSays(PlanView.PlanViewClientFeature.For(session) is { Enabled: true } ? ShaperLocale.Get("toasts.plan_aim_card")
            : session.Target?.UnavailableReason is { Length: > 0 } why ? why : ShaperLocale.Get("toasts.aim_first"));
    }
    private readonly Client.ReplaceDrawnArea replaceDrawn;

    private void CardSays(string why)
    {
        cardRefusal = Message = why; // goes when the button works
        Signals.Raise(Client.UiSignal.Refused, Clock(), why);
    }

    private void DrawAreaResizeActions(UiDraw ui, UiKit k, bool moveOnly)
    {
        bool none = session.Selection.Selection is null;
        if (moveOnly)
        {
            if (SmallLine(ui, k, "resize.move", ShaperLocale.Get("panel.area.move"), disabled: none)) ResizeByCard("shift");
            return;
        }
        int act = ButtonRow(ui, k, "resize",
        [
            new(ChipLabel(ShaperLocale.Get("panel.area.grow"), "resize.grow"), Disabled: none),
            new(ChipLabel(ShaperLocale.Get("panel.area.shrink"), "resize.shrink"), Disabled: none),
            new(ChipLabel(ShaperLocale.Get("panel.area.move"), "resize.move"), Disabled: none || everySide, Hint: everySide ? ShaperLocale.Get("panel.area.all_sides_note") : null),
        ]);
        if (act >= 0) ResizeByCard(act switch { 0 => "expand", 1 => "contract", _ => "shift" });
    }

    /// <summary>Grow, Shrink or Move the area by the card's number to its side.</summary>
    internal void ResizeByCard(string op)
    {
        Drop();
        ResizeArea(op, resizeBy, Direction(op != "shift"));
    }
}
