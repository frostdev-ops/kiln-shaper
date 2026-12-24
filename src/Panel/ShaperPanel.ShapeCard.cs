using System.Globalization;
using Kiln;
using KilnShaper.Protocol;

namespace KilnShaper.Panel;

/// <summary>The Shapes and Ground cards.</summary>
public sealed partial class ShaperPanel
{
    // ---- Shapes ----

    /// <summary>The Arch's depth in cells, front to back; 0: as deep as it is thick, until the player sets it.</summary>
    private int archDepth;
    /// <summary>The Arch empties the space under it.</summary>
    private bool archOpen = true;

    private void DrawShapes(UiDraw ui, UiKit k)
    {
        DrawVariantTiles(ui, k);
        var v = VariantOf(job)!;
        CantUse(ui, k, v);
        if (DrawOptions(ui, k, v)) return;
        DrawMaterials(ui, k, v);
        Section(ui, k, ShaperLocale.Get("panel.row.size"));
        if (Switch(ui, ChipLabel(ShaperLocale.Get("panel.shapes.fit_area"), "shapes.fit"), ref useSelectionSize)) Choose(job!, v, close: false);
        var rows = ShapeRows.Of(v, useSelectionSize, AimsShapes);
        if (useSelectionSize)
        {
            DrawMarkedArea(ui, k);
            DrawAreaHeight(ui, k, v);
        }
        else
        {
            radius = RadiusFor(v);
            if (rows.Across) AcrossOption(ui, k, "shape.size", ref radius, 1, 128);
            if (rows.Height) CellsOption(ui, k, "shape.height", ShaperLocale.Get("panel.row.height"), ref height, 1, 256);
        }
        if (rows.Thickness) CellsOption(ui, k, "shape.thickness", ShaperLocale.Get("panel.row.thickness"), ref thickness, 1, 32);
        if (rows.Depth) DrawArchDepth(ui, k);
        if (rows.Opening) DrawArchOpening(ui, k);
        if (v.Op == "wedge") DrawWedgeOptions(ui, k);
        DrawMoreOptions(ui, k, v);
    }

    /// <summary>The numbers a shape is made of, so its card has no row that does nothing.</summary>
    /// <param name="Across">Its size: every shape but the Thick line, which runs between two clicks.</param>
    /// <param name="Depth">The Arch's depth, where the marked area doesn't say it.</param>
    /// <param name="Opening">The Arch's switch for the wall it stands in.</param>
    internal readonly record struct ShapeRows(bool Across, bool Height, bool Thickness, bool Depth, bool Opening)
    {
        /// <param name="v">The shape.</param>
        /// <param name="fits">It takes the marked area's size.</param>
        /// <param name="aims">The server knows an arch's depth and opening (<see cref="ServerCan.AimedShapes"/>).</param>
        public static ShapeRows Of(JobVariant v, bool fits, bool aims) => new(
            !fits && v.Op != "line", !fits && ShapeChoices.HasHeight(v.Op, v.Value), v.Op is "hollowsphere" or "arch" or "line",
            v.Op == "arch" && aims && !fits, v.Op == "arch" && aims);
    }

    /// <summary>How deep an aimed Arch is; in the marked area it is as deep as the area.</summary>
    private int ArchDepth => archDepth > 0 ? archDepth : thickness;

    private void DrawArchDepth(UiDraw ui, UiKit k)
    {
        int depth = ArchDepth;
        if (CellsRow(ui, k, "arch.depth", ShaperLocale.Get("panel.row.depth"), ref depth, 1, 64)) { archDepth = depth; OptionsChanged(); }
    }

    private void DrawArchOpening(UiDraw ui, UiKit k)
    {
        // what it does to the wall stands beside the switch as a picture
        var c = ui.Cursor;
        float line = k.U(31), side = tightBody ? line : k.U(MaterialRowLayout.SmallSlot), high = Math.Max(side, line);
        if (GlyphImage(archOpen ? "arch.open" : "arch.closed", 255, 251, 236) is { } wall) PanelLayout.Picture(ui, k, wall, c.ScreenX, c.ScreenY + (high - side) / 2, side);
        PanelLayout.MoveTo(k, c.ScreenX + side + k.U(10), c.ScreenY + (high - line) / 2);
        OptionSwitch(ui, "arch.open", ShaperLocale.Get("panel.shapes.arch_open"), ref archOpen);
        if (tightBody) sparedBody += k.U(MaterialRowLayout.SmallSlot) - high;
        EndRow(ui, k, c.ScreenX, c.ScreenY, c.ScreenX + c.AvailWidth, c.ScreenY + high);
    }

    /// <summary>The Arch's request keys: how deep it is where it is aimed (in the marked area it takes the area's), and its opening.
    /// A server that doesn't know them makes the Arch it always made.</summary>
    private void AddArchParameters(Dictionary<string, string> p, JobKind kind)
    {
        if (kind != JobKind.Area) p[ShaperToolIds.Depth] = ArchDepth.ToString(CultureInfo.InvariantCulture);
        p[ShaperToolIds.Open] = archOpen ? "1" : "0";
    }

    /// <summary>The Arch's rows as setting them does (tests).</summary>
    internal void SetArch(int depth, bool open) { lock (gate) { archDepth = depth; archOpen = open; OptionsChanged(); } }

    // ---- Ground ----

    private static readonly string[] edgeIds = ["none", "linear", "smooth"];

    private void DrawGround(UiDraw ui, UiKit k)
    {
        var v = VariantOf(job)!;
        bool whole = v.Group == "area";
        int group = ButtonRow(ui, k, "ground.group",
        [
            new(ChipLabel(ShaperLocale.Get("panel.ground.brush"), "ground.brush"), !whole),
            new(ChipLabel(ShaperLocale.Get("panel.ground.whole_area"), "ground.area"), whole, !AnyAllowed(GroundAreas)),
        ]);
        if (group >= 0) SwitchGroup(group == 0 ? "" : "area");
        DrawVariantTiles(ui, k);
        v = VariantOf(job)!;
        CantUse(ui, k, v);
        if (DrawOptions(ui, k, v)) return;
        if (v.Group == "area") DrawGroundArea(ui, k, v);
        else DrawBrush(ui, k, v);
        DrawMoreOptions(ui, k, v);
    }

    private bool AnyAllowed(IReadOnlyList<JobVariant> tools)
    {
        for (int i = 0; i < tools.Count; i++) if (ShaperJobs.Allowed(tools[i], session.Grant)) return true;
        return false;
    }

    private void DrawBrush(UiDraw ui, UiKit k, JobVariant v)
    {
        Section(ui, k, ShaperLocale.Get("panel.row.brush"));
        AcrossOption(ui, k, "brush.size", ref radius, 0, Math.Max(64, radius));
        PercentOption(ui, k, "brush.strength", ref strength, 0);
        int edge = ButtonRow(ui, k, "edge",
        [
            new(ChipLabel(ShaperLocale.Get("panel.ground.edge.none"), "edge.none"), brushFalloff == "none"),
            new(ChipLabel(ShaperLocale.Get("panel.ground.edge.linear"), "edge.linear"), brushFalloff == "linear"),
            new(ChipLabel(ShaperLocale.Get("panel.ground.edge.smooth"), "edge.smooth"), brushFalloff == "smooth"),
        ], ShaperLocale.Get("panel.row.edge"));
        if (edge >= 0) { brushFalloff = edgeIds[edge]; OptionsChanged(); }
        DrawMaterials(ui, k, v);
    }

    /// <summary>The number of the brush the card's button sets up: the one in the hand; 0: none (the button gets a new one),
    /// or a server that keeps only one brush.</summary>
    private int BrushOnButton => (session.ServerCan & ServerCan.NumberedBrushes) != 0 ? session.BrushInHand : 0;

    // Kept apart: a card short of room looks at both each frame.
    private (int Number, int Words, string Label, string Hint) brushButton = (-1, -1, "", ""), brushButtonShort = (-1, -1, "", "");

    /// <summary>The card's button for the item, and what it does, with <paramref name="inHand"/> in the player's hand.
    /// <paramref name="brief"/>: where the whole label has no room (<see cref="BrushButtonIsBrief"/>); the hint then names the brush.</summary>
    internal (string Label, string Hint) BrushItemButton(int inHand, bool brief = false)
    {
        ref var kept = ref brief ? ref brushButtonShort : ref brushButton;
        if (kept.Number != inHand || kept.Words != footerWords)
            kept = inHand <= 0 ? (inHand, footerWords, brief ? ShaperLocale.Get("panel.ground.brush_item_short") : ShaperLocale.Get("panel.ground.brush_item"),
                    ShaperLocale.Get("panel.ground.brush_item_hint"))
                : brief ? (inHand, footerWords, ShaperLocale.Get("panel.ground.brush_set_up_short"), ShaperLocale.Get("panel.ground.brush_set_up_short_hint", Tools.ShaperBrushItem.Name(inHand)))
                : (inHand, footerWords, ShaperLocale.Get("panel.ground.brush_set_up", Tools.ShaperBrushItem.Name(inHand)), ShaperLocale.Get("panel.ground.brush_set_up_hint"));
        return (kept.Label, kept.Hint);
    }

    /// <summary>Whether the button's whole <paramref name="label"/> leaves too little of the row for More options and what stands
    /// after it (<paramref name="beside"/>: how many options are on; 0: none), all in UI units.</summary>
    internal static bool BrushButtonIsBrief(float label, float more, float beside, float width) =>
        label + more + 2 * CardBody.ButtonPad + CardBody.Gap + (beside > 0 ? 2 * CardBody.Gap + beside : 0) > width;

    /// <summary>The Shaper Brush item, set up as the brush on the card: the one in the hand, else a new one (the server says so
    /// when one in the bag is already set up like this). Only when the player asks for it; the server's answer says what
    /// happened. <paramref name="shown"/>: the number the button showed.</summary>
    internal void GiveBrushItem(int? shown = null)
    {
        lock (gate)
        {
            if (VariantOf(job) is not { Kind: JobKind.Brush } v) return;
            var setUp = Ops.BrushPreset.PanelSetUp(MakeDraft(v).Parameters);
            if ((session.ServerCan & ServerCan.NumberedBrushes) != 0)
            {
                int inHand = shown ?? BrushOnButton;
                setUp.Set(Ops.BrushPreset.NumberKey, inHand > 0 ? inHand.ToString(System.Globalization.CultureInfo.InvariantCulture) : Ops.BrushPreset.New);
            }
            incoming.Enqueue(() => brushSetUpId = session.Send("brush", setUp));
        }
    }

    private void DrawGroundArea(UiDraw ui, UiKit k, JobVariant v)
    {
        Section(ui, k, ShaperLocale.Get("panel.row.area"));
        DrawMarkedArea(ui, k, ChangesWhatIsThere(v.Op));
        DrawAreaHeight(ui, k, v);
        switch (v.Op)
        {
            case "raise": CellsOption(ui, k, "ground.raise", ShaperLocale.Get("panel.row.height"), ref amount, 1, 256); break;
            case "lower": CellsOption(ui, k, "ground.lower", ShaperLocale.Get("panel.row.depth"), ref amount, 1, 256); break;
            case "flatten":
                Sentence(ui, k, ShaperLocale.Get("panel.ground.level_note"));
                break;
            case "smooth":
                bool only = fragmentsOnly;
                if (Switch(ui, FragmentRepairOption, ref only)) SetFragmentRepair(only);
                if (only) Sentence(ui, k, FragmentRepairHelp);
                break;
        }
        if (FragmentRepair(v)) return;
        if (v.Op is "smooth" or "flatten") { strength = StrengthFor(v); PercentOption(ui, k, "ground.strength", ref strength, 1); }
        DrawMaterials(ui, k, v);
    }

    /// <summary>A strength in percent.</summary>
    private void PercentOption(UiDraw ui, UiKit k, string id, ref int percent, int min)
    {
        if (NumberRow(ui, k, id, ShaperLocale.Get("panel.row.strength"), ref percent, min, 100, 1, "%.0f", beside: "%")) OptionsChanged();
    }

    private void SwitchGroup(string group)
    {
        var first = job!.Variants.FirstOrDefault(x => x.Group == group && ShaperJobs.Allowed(x, session.Grant));
        if (first is null || VariantOf(job)?.Group == group) return;
        Choose(job, first, close: false);
    }
}
