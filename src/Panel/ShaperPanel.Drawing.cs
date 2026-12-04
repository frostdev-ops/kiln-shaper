using System.Globalization;
using Kiln;
using KilnShaper.Protocol;

namespace KilnShaper.Panel;

/// <summary>Direction A's options card and material flyout: two small Kiln windows docked bottom right (DESIGN.md §2), with
/// no backdrop so the world stays sharp. The card holds only the current tool: header, variant tiles, the context strip
/// (area and what Enter will do), the one thing the tool needs, the More options fold and the footer. Wide cards:
/// Blueprints (900) and Settings (940). Admin areas host their own tabs (IShaperPanelTab) unchanged.</summary>
public sealed partial class ShaperPanel
{
    private readonly UiKit kit = new(), flyoutKit = new();
    private readonly PanelPictureCache<UiImage> art = new(96);
    private readonly Dictionary<string, byte[]?> artPng = [];
    private bool placed, flyoutPlaced;
    private string? placedFor;
    private int flyoutCategory;
    private const float CardRight = 72, CardBottom = 48, FlyoutRight = 572, CanvasWidth = 1920, CanvasHeight = 1080;
    private static readonly string[] FillOps = ["set", "replace", "walls", "floor", "ceiling", "outline", "hollow", "overlay", "tapestry", "excavate"];

    /// <summary>The card's width in UI units: 488, or the job's wide card.</summary>
    private int CardWidth => (int)(job?.Width ?? 488);

    /// <summary>The card's height: it grows up from the bottom edge, never above y ≈ 380 (under the minimap).</summary>
    private int CardHeight => job?.Id switch
    {
        null => 240,
        "history" or "area" => 560,
        "fill" or "copy" or "ground" or "settings" => 600,
        _ => 652,
    };

    private void PlaceCard()
    {
        string key = job?.Id ?? "";
        if (card is null || placed && placedFor == key) return;
        placed = true; placedFor = key;
        card.Resize(CardWidth, CardHeight);
        card.MoveTo(1 - CardRight / CanvasWidth, 1 - CardBottom / CanvasHeight, 1, 1);
    }

    private void DrawCard(UiDraw ui)
    {
        lock (gate)
        {
            if (disposed) return;
            if (ui.KeyPressed(UiKey.Escape, claim: true) | ui.KeyPressed(UiKey.GamepadB, claim: true)) { Back(); return; }
            if (ui.KeyPressed(UiKey.Tab, claim: true)) { TabDown(); return; }
            if (!UiWidgets.Input.TextActive && ui.KeyPressed(UiKey.Enter, claim: true)) Apply();
            if (ui.KeyPressed(UiKey.GamepadLB, claim: true)) Wheel(-1, KeyMods.Ctrl);
            if (ui.KeyPressed(UiKey.GamepadRB, claim: true)) Wheel(1, KeyMods.Ctrl);
            if (!ui.HasLayout || !UiWidgets.Available)
            { ui.TextWrapped("The Shaper panel needs Kiln's game-look controls. Please reinstall Kiln."); return; }
            var k = kit.Begin(ui);
            PlaceCard();
            var window = ui.WindowRect;
            RingInput(ui, k, new UiRect(window.X, window.Y, window.Width, window.Height));
            if (job is null) { DrawWelcome(ui, k); return; }
            DrawHeader(ui, k);
            var area = k.ContentArea;
            bool footer = job.Id != "settings";
            float foot = footer ? k.U(Job.Active ? 128 : 100) : k.U(8);
            try
            {
                if (ui.BeginChild("##shaper.card.body", area.Width, Math.Max(k.U(60), area.Height - foot))) DrawBody(ui, kit);
            }
            finally { ui.EndChild(); }
            if (footer) DrawFooter(ui);
        }
    }

    private void DrawWelcome(UiDraw ui, UiKit k)
    {
        var c = ui.Cursor;
        k.Text(c.ScreenX, c.ScreenY, "KILN SHAPER", GameTextStyle.UiCaption, 12);
        k.Text(c.ScreenX, c.ScreenY + k.U(16), "Pick a tool", GameTextStyle.UiSubsection, 22);
        k.At(c.ScreenX, c.ScreenY + k.U(52));
        ui.TextWrapped("Hold Tab and move towards a tool, then let go. A quick tap keeps the ring open for clicks. Keys 1 to 8 open a tool's card.");
        if (!session.Grant.CanUse) ui.InfoLine(session.Grant.Text);
        ui.InfoLine(Message);
    }

    private void DrawHeader(UiDraw ui, UiKit k)
    {
        var c = ui.Cursor;
        float x = c.ScreenX, y = c.ScreenY, side = k.U(48), right = c.ScreenX + c.AvailWidth;
        var (clicked, item) = k.Hit("##card.tools", x, y, x + side, y + side);
        k.Tile(x, y, x + side, y + side, Palette.Open, item);
        if (GlyphImage(job!.Icon, 255, 251, 236) is { } icon) PictureAt(ui, k, icon, x + k.U(8), y + k.U(8), side - k.U(16));
        if (item.Hovered) k.Tip(x, y + side + k.U(4), "All tools · Tab", right);
        if (clicked) { if (Palette.Open) Palette.Escape(); else Palette.Browse(); }
        float tx = x + side + k.U(14), keyWidth = k.U(170);
        string title = armedTool is not null && VariantOf(job) is null ? armedTool.Name : VariantOf(job)?.Label ?? job.Title;
        k.Text(tx, y + k.U(2), job.Caption.ToUpperInvariant(), GameTextStyle.UiCaption, 12);
        k.Text(tx, y + k.U(18), k.Fit(title, GameTextStyle.UiSubsection, 22, right - tx - keyWidth), GameTextStyle.UiSubsection, 22);
        k.Text(right, y + k.U(8), "Tab · Back to the world", GameTextStyle.UiSecondary, 14, null, TextAlign.Right);
        k.At(x, y + side + k.U(10));
    }

    private void DrawBody(UiDraw ui, UiKit k)
    {
        switch (job!.Id)
        {
            case "fill": DrawFill(ui, k); break;
            case "shapes": DrawShapes(ui, k); break;
            case "ground": DrawGround(ui, k); break;
            case "copy": DrawCopy(ui, k); break;
            case "area": DrawArea(ui, k); break;
            case "history": DrawHistory(ui); break;
            case "settings": DrawSettings(ui, k); break;
            case "blueprints": DrawBlueprints(ui, k); break;
            default: DrawHosted(ui, k); break;
        }
    }

    /// <summary>The jobs whose card the panel draws itself (DrawBody); every other job hosts a feature's tab.</summary>
    internal static bool DrawsItself(string jobId) => jobId is "fill" or "shapes" or "ground" or "copy" or "area" or "history" or "settings" or "blueprints";

    /// <summary>The tab a hosted job's card shows: a feature's own tab wins over the "not ready in this build" slot.</summary>
    internal static IShaperPanelTab? HostedTab(IEnumerable<IShaperPanelTab> tabs, ShaperTabs tab) =>
        tabs.Where(t => t.Tab == tab).OrderBy(t => t is EmptyPanelSlot ? 1 : 0).FirstOrDefault();

    // ---- the parts every card shares ----

    /// <summary>The job's variants as picture tiles: the current group's first few, then More for the rest.</summary>
    private void DrawVariantTiles(UiDraw ui, UiKit k)
    {
        var current = VariantOf(job);
        var group = job!.Group(current?.Group ?? "");
        bool moreTile = group.Count > job.Main + 1;
        var shown = moreTile && !moreVariants ? group.Take(job.Main).ToArray() : group;
        var c = ui.Cursor;
        float x0 = c.ScreenX, y0 = c.ScreenY, side = k.U(74), gap = k.U(8), label = k.U(22);
        int columns = Math.Max(1, (int)((c.AvailWidth + gap) / (side + gap)));
        int count = shown.Count + (moreTile ? 1 : 0);
        for (int i = 0; i < count; i++)
        {
            float x = x0 + i % columns * (side + gap), y = y0 + i / columns * (side + label + gap);
            bool more = i >= shown.Count;
            var v = more ? null : shown[i];
            bool allowed = v is null || ShaperJobs.Allowed(v, session.Grant);
            var (clicked, item) = k.Hit("##tile." + (v?.Id ?? job.Id + ".more"), x, y, x + side, y + side);
            k.Tile(x, y, x + side, y + side, v is not null && v == current, item);
            byte ink = allowed ? (byte)236 : (byte)128;
            var picture = more ? GlyphImage("more", 255, 251, ink) : VariantPicture(v!, allowed ? (byte)255 : (byte)128, allowed ? (byte)251 : (byte)132, ink).Image;
            if (picture is not null) PictureAt(ui, k, picture, x + k.U(9), y + k.U(5), side - k.U(18));
            string name = more ? (moreVariants ? "Fewer" : "More") : v!.Label;
            k.Text(x + side / 2, y + side + k.U(2), k.Fit(name, GameTextStyle.UiControl, 14, side + gap), GameTextStyle.UiControl, 14, null, TextAlign.Center);
            if (item.Hovered && !allowed) k.Tip(x, y - k.U(24), ShaperJobs.Why(job, session.Grant), c.ScreenX + c.AvailWidth);
            if (!clicked) continue;
            if (more) moreVariants = !moreVariants;
            else if (allowed) Choose(job, v!, close: false);
        }
        k.At(x0, y0 + (count + columns - 1) / columns * (side + label + gap));
    }

    /// <summary>The context strip: the marked area, then what Enter will do (or why not yet) and the preview's state.</summary>
    private void DrawContext(UiDraw ui, JobVariant v)
    {
        var s = session.Selection;
        if (KindOf(v) == JobKind.Area || job!.Id is "area" or "copy")
        {
            if (s.Selection is { } sel)
            {
                string metres = cellSize > 0 ? $" · {sel.Bounds.SizeX * cellSize:0.#} × {sel.Bounds.SizeY * cellSize:0.#} × {sel.Bounds.SizeZ * cellSize:0.#} m" : "";
                ui.InfoLine($"Area {sel.Bounds.SizeX} × {sel.Bounds.SizeY} × {sel.Bounds.SizeZ} cells{metres}");
                ui.SameLine();
                if (Chip(ui, "area.clear", "Clear")) { Drop(); debounce.Cancel(); RequestFromUi("sel", new ShaperArgs().Set("#0", "clear")); }
            }
            else ui.InfoLine("No area marked yet: left click one corner, right click the opposite corner.");
        }
        var line = EnterLineFor(v);
        if (!line.Ready) { ui.InfoLine(line.Reason); return; }
        string state = State.Phase == PreviewPhase.Ready ? "  ◆ Preview ready"
            : State.Phase == PreviewPhase.Loading || debounce.Pending ? "  · Building the preview…" : "";
        ui.InfoLine("Enter · " + line.Text + state);
    }

    /// <summary>The one material the tool needs (or Change → Into), recent picks beside it, and the mix.</summary>
    private void DrawMaterialSlot(UiDraw ui, UiKit k, JobVariant v)
    {
        bool swap = v.Op is "replace" or "tapestry" || v.Op == "brush" && v.Value == "replace";
        if (!v.NeedsMaterial && !swap) return;
        ui.SectionDivider(swap ? "Change → Into" : "Material");
        var c = ui.Cursor;
        float x = c.ScreenX, y = c.ScreenY, side = k.U(64), gap = k.U(12);
        if (swap)
        {
            MaterialSlot(k, "slot.from", x, y, side, fromMaterial is { } f ? (byte)f : (byte)0, "Change", true);
            k.Text(x + side + gap, y + side / 2 - k.U(12), "→", GameTextStyle.UiSubsection, 22);
            x += side + gap * 3;
        }
        MaterialSlot(k, "slot.into", x, y, side, material, swap ? "Into" : Materials.Choices.FirstOrDefault(m => m.Material == material)?.Name ?? "Pick one", false);
        float rx = x + side + gap * 2, small = k.U(40);
        foreach (var m in recent.Where(m => m != material).Take(4))
        {
            var choice = Materials.Choices.FirstOrDefault(x => x.Material == m);
            if (choice is null) continue;
            var (clicked, item) = k.Hit("##recent." + m, rx, y + k.U(12), rx + small, y + k.U(12) + small);
            k.ItemSlot(rx, y + k.U(12), rx + small, y + k.U(12) + small, Ui.ItemImage(choice.Icon), false, item);
            if (item.Hovered) k.Tip(rx, y - k.U(12), choice.Name, c.ScreenX + c.AvailWidth);
            if (clicked) SetMaterial(m);
            rx += small + k.U(6);
        }
        k.At(c.ScreenX, y + side + k.U(26));
        if (mix.Count == 0) return;
        ui.InfoLine("Mix: " + string.Join(" · ", mix.OrderBy(x => x.Key).Select(x => $"{Materials.Choices.FirstOrDefault(m => m.Material == x.Key)?.Name ?? "Material"} ×{x.Value}")));
        ui.SameLine();
        if (Chip(ui, "mix.clear", "Clear mix")) { mix.Clear(); OptionsChanged(); }
    }

    private void MaterialSlot(UiKit k, string id, float x, float y, float side, byte value, string caption, bool from)
    {
        var choice = Materials.Choices.FirstOrDefault(m => m.Material == value);
        var (clicked, item) = k.Hit("##" + id, x, y, x + side, y + side);
        k.ItemSlot(x, y, x + side, y + side, choice is null ? null : Ui.ItemImage(choice.Icon), flyoutOpen && fromSlot == from, item);
        k.Text(x + side / 2, y + side + k.U(2), k.Fit(caption, GameTextStyle.UiControl, 14, side + k.U(40)), GameTextStyle.UiControl, 14, null, TextAlign.Center);
        if (item.Hovered && choice is not null) k.Tip(x, y - k.U(24), choice.Name, x + k.U(420));
        if (clicked) OpenFlyout(from);
    }

    private void OpenFlyout(bool from)
    {
        fromSlot = from; flyoutOpen = true; flyoutPlaced = false;
        flyoutCategory = recent.Count > 0 ? 0 : 1;
    }

    /// <summary>The More options fold: masks, a one-off temporary change, protected objects (admins).</summary>
    private void DrawMoreOptions(UiDraw ui)
    {
        if (Chip(ui, "more", moreOpen ? "Fewer options" : "More options", moreOpen)) moreOpen = !moreOpen;
        if (!moreOpen) return;
        bool changed = ui.Toggle("Outside faces only", ref maskSurface) | ui.Toggle("Filled cells only", ref maskSolid) | ui.Toggle("Empty cells only", ref maskAir);
        string[] categories = ["All", "Ground", "Blocks"];
        for (int i = 0; i < categories.Length; i++)
        {
            if (i > 0) ui.SameLine();
            if (Chip(ui, "mask." + categories[i], categories[i] == "All" ? "Every material" : categories[i] + " only", maskCategory == categories[i]))
            { maskCategory = categories[i]; changed = true; }
        }
        if (temporary) ui.InfoLine("Your changes are temporary: they go at the next restart (Settings).");
        else changed |= ui.Toggle("Temporary: this change goes at the next restart", ref temporaryOnce);
        if (session.Grant.Admin) changed |= ui.Toggle("Include protected objects in this change", ref includeProtected);
        if (changed) OptionsChanged();
    }

    private void DrawFooter(UiDraw ui)
    {
        ui.InfoLine(Message);
        if (Job.Active)
        {
            ui.Meter("##shaper.progress", Job.Fraction, $"{Job.Text} · {Job.Fraction:P0}");
            if (ui.ActionButton("Cancel", UiButtonKind.Secondary, new() { Disabled = !Job.CanCancel })) CancelJob();
            return;
        }
        if (ui.ActionButton("Make change · Enter", UiButtonKind.Primary, new() { Disabled = State.Phase != PreviewPhase.Ready })) Apply();
        ui.SameLine();
        bool putAway = armedTool is not null && !HasPreview;
        if (ui.ActionButton(putAway ? "Put away · Esc" : "Drop · Esc", UiButtonKind.Secondary, new() { Disabled = !HasPreview && armedTool is null }))
        { if (putAway) Disarm(); else { Drop(); debounce.Cancel(); } }
        ui.SameLine();
        if (Chip(ui, "undo", "Undo")) Stage(new("undo", session.Temporary));
    }

    private static bool Chip(UiDraw ui, string id, string label, bool selected = false, bool disabled = false) =>
        ui.ActionButton(label + "##" + id, UiButtonKind.Secondary, new() { Compact = true, Selected = selected, Disabled = disabled });

    /// <summary>A number with a slider and − / + steps. A change re-previews (area tools) or re-arms (aimed tools, brushes).</summary>
    private bool Number(UiDraw ui, string label, ref int value, int min, int max, int step = 1)
    {
        float n = value;
        bool changed = ui.ValueSlider(label, ref n, min, max, step, "%.0f", new() { Width = 250 });
        int next = Math.Clamp((int)MathF.Round(n), min, max);
        ui.SameLine();
        if (Chip(ui, label + ".less", "−")) { next = PanelNumbers.Step(next, -step, min, max); changed = true; }
        ui.SameLine();
        if (Chip(ui, label + ".more", "+")) { next = PanelNumbers.Step(next, step, min, max); changed = true; }
        if (!changed || next == value) return false;
        value = next; OptionsChanged();
        return true;
    }

    /// <summary>"The side you look at", up, down (and every side, for growing and shrinking).</summary>
    private void DrawDirections(UiDraw ui, bool allSides)
    {
        (string Id, string Label)[] choices = allSides
            ? [("look", "Side you look at"), ("up", "Up"), ("down", "Down"), ("all", "All sides")]
            : [("look", "Side you look at"), ("up", "Up"), ("down", "Down")];
        if (!allSides && direction == "all") direction = "look";
        for (int i = 0; i < choices.Length; i++)
        {
            if (i > 0) ui.SameLine();
            if (Chip(ui, "direction." + choices[i].Id, choices[i].Label, direction == choices[i].Id)) { direction = choices[i].Id; OptionsChanged(); }
        }
    }

    // ---- the jobs ----

    private void DrawFill(UiDraw ui, UiKit k)
    {
        var v = VariantOf(job)!;
        DrawVariantTiles(ui, k);
        DrawContext(ui, v);
        DrawMaterialSlot(ui, k, v);
        if (v.Op == "hollow") Number(ui, "Wall thickness in cells", ref thickness, 1, 32);
        DrawMoreOptions(ui);
    }

    private void DrawShapes(UiDraw ui, UiKit k)
    {
        var v = VariantOf(job)!;
        DrawVariantTiles(ui, k);
        if (ui.Toggle("Fit the marked area", ref useSelectionSize)) Choose(job!, v, close: false);
        if (useSelectionSize) { DrawContext(ui, v); ui.InfoLine("The shape fills your marked area. Nothing changes outside it."); }
        else
        {
            Number(ui, "Size: cells from the middle", ref radius, 1, 128);
            ui.InfoLine($"{2 * radius + 1} cells across.");
            if (v.Op is "cyl" or "cone" or "pyramid" or "arch" or "ellipsoid" or "masonry") Number(ui, "Height in cells", ref height, 1, 256);
        }
        if (v.Op is "hollowsphere" or "arch" or "line") Number(ui, "Thickness in cells", ref thickness, 1, 32);
        DrawMaterialSlot(ui, k, v);
        DrawMoreOptions(ui);
        if (!useSelectionSize && ui.ActionButton("Place it in the world", UiButtonKind.Primary)) Arm(MakeDraft(v), v.Label, 0, close: true);
    }

    private void DrawGround(UiDraw ui, UiKit k)
    {
        var v = VariantOf(job)!;
        bool whole = v.Group == "area";
        if (Chip(ui, "ground.brush", "Brush", !whole)) SwitchGroup("");
        ui.SameLine();
        if (Chip(ui, "ground.area", "Whole area", whole, disabled: !job!.Group("area").Any(x => ShaperJobs.Allowed(x, session.Grant)))) SwitchGroup("area");
        DrawVariantTiles(ui, k);
        v = VariantOf(job)!;
        if (v.Group == "area")
        {
            DrawContext(ui, v);
            if (v.Op == "flatten") Number(ui, "Level: cell row from the bottom", ref height, 1, 256);
            if (v.Op is "raise" or "lower") Number(ui, "Cells to move the ground", ref amount, 1, 256);
            if (v.Op is "smooth" or "flatten") Number(ui, "Strength", ref strength, 1, 100);
            DrawMaterialSlot(ui, k, v);
            DrawMoreOptions(ui);
            return;
        }
        Number(ui, "Brush size in cells", ref radius, 1, 64);
        Number(ui, "Strength", ref strength, 1, 100);
        (string Id, string Label)[] edges = [("none", "Firm edge"), ("linear", "Fading edge"), ("smooth", "Soft edge")];
        for (int i = 0; i < edges.Length; i++)
        {
            if (i > 0) ui.SameLine();
            if (Chip(ui, "edge." + edges[i].Id, edges[i].Label, brushFalloff == edges[i].Id)) { brushFalloff = edges[i].Id; OptionsChanged(); }
        }
        DrawMaterialSlot(ui, k, v);
        DrawMoreOptions(ui);
        ui.InfoLine("Hold left click to shape. Shift + wheel: size · Alt + wheel: strength. Each dab is one undo step.");
        if (ui.ActionButton("Start shaping", UiButtonKind.Primary)) Arm(MakeDraft(v), "Brush: " + v.Label, 0, close: true);
    }

    private void SwitchGroup(string group)
    {
        var list = job!.Variants.ToList();
        var first = list.FirstOrDefault(x => x.Group == group && ShaperJobs.Allowed(x, session.Grant));
        if (first is null || VariantOf(job)?.Group == group) return;
        variantOf[job.Id] = list.IndexOf(first);
        Drop(); debounce.Cancel(); Disarm(); Changed();
    }

    private void DrawCopy(UiDraw ui, UiKit k)
    {
        var v = VariantOf(job)!;
        DrawVariantTiles(ui, k);
        DrawContext(ui, v);
        ui.SectionDivider("Your copy");
        if (Chip(ui, "copy.turn", "Turn 90°")) { Drop(); RequestFromUi("rotate", new ShaperArgs().Set("degrees", 90)); }
        ui.SameLine();
        if (Chip(ui, "copy.mirror", "Mirror east–west")) { Drop(); RequestFromUi("flip", new ShaperArgs().Set("axis", "east-west")); }
        ui.SameLine();
        if (Chip(ui, "copy.mirror2", "Mirror north–south")) { Drop(); RequestFromUi("flip", new ShaperArgs().Set("axis", "north-south")); }
        ui.SameLine();
        if (Chip(ui, "copy.flip", "Upside down")) { Drop(); RequestFromUi("flip", new ShaperArgs().Set("axis", "up-down")); }
        bool changed = ui.Toggle("Keep existing blocks", ref merge) | ui.Toggle("Copy empty space too", ref includeAir) | ui.Toggle("Copy objects too", ref includeProps);
        if (changed) OptionsChanged();
        if (v.Op == "stack") { Number(ui, "Copies", ref repeats, 1, 64); DrawDirections(ui, false); }
        if (v.Op == "move") { Number(ui, "Move by cells", ref amount, 1, 256); DrawDirections(ui, false); }
        DrawMoreOptions(ui);
        var paste = job!.Variants.First(x => x.Op == "paste");
        if (ui.ActionButton("Place a copy in the world", UiButtonKind.Primary, new() { Disabled = !ShaperJobs.Allowed(paste, session.Grant) }))
            Choose(job, paste, close: true);
    }

    private void DrawArea(UiDraw ui, UiKit k)
    {
        DrawVariantTiles(ui, k);
        var s = session.Selection;
        if (s.Selection is { } sel)
        {
            ui.InfoLine($"{sel.Bounds.SizeX} × {sel.Bounds.SizeY} × {sel.Bounds.SizeZ} cells · {s.Cells:N0} cells");
            if (cellSize > 0) ui.InfoLine($"{sel.Bounds.SizeX * cellSize:0.#} × {sel.Bounds.SizeY * cellSize:0.#} × {sel.Bounds.SizeZ * cellSize:0.#} metres");
            if (Chip(ui, "area.clear", "Clear the area")) { Drop(); RequestFromUi("sel", new ShaperArgs().Set("#0", "clear")); }
        }
        else ui.InfoLine("Left click one corner, right click the opposite corner, or use the buttons below.");
        if (Chip(ui, "corner1", "Corner 1 where I aim")) RequestFromUi("pos1");
        ui.SameLine();
        if (Chip(ui, "corner2", "Corner 2 where I aim")) RequestFromUi("pos2");
        ui.SectionDivider("Grow, shrink or move");
        Number(ui, "Cells", ref amount, 1, 256);
        DrawDirections(ui, true);
        if (Chip(ui, "grow", "Grow")) { Drop(); RequestFromUi("expand", new ShaperArgs().Set("cells", amount).Set("face", Direction(true))); }
        ui.SameLine();
        if (Chip(ui, "shrink", "Shrink")) { Drop(); RequestFromUi("contract", new ShaperArgs().Set("cells", amount).Set("face", Direction(true))); }
        ui.SameLine();
        if (Chip(ui, "shift", "Move the area", disabled: direction == "all")) { Drop(); RequestFromUi("shift", new ShaperArgs().Set("cells", amount).Set("face", Direction(false))); }
    }

    private void DrawHistory(UiDraw ui)
    {
        ui.InfoLine("Your changes on this server. They are lost when the server restarts.");
        if (Chip(ui, "history.undo", "Undo")) Stage(new("undo", session.Temporary));
        ui.SameLine(); if (Chip(ui, "history.redo", "Redo")) Stage(new("redo", session.Temporary));
        ui.SameLine(); if (Chip(ui, "history.read", "Refresh")) RefreshHistory();
        if (History.Entries.Count == 0) { ui.InfoLine("Nothing yet. Your changes show here."); return; }
        foreach (var h in History.Entries.Take(40))
        {
            ui.ListRow("##history." + h.Id, new UiRowContent { Title = h.Name, Subtitle = $"{h.Cells:N0} cells", Badge = h.Undone ? "Undone" : "Kept" });
            if (Chip(ui, "jump." + h.Id, h.Undone ? "Redo up to here" : "Undo back to here"))
                Stage(new(h.Undone ? "redo" : "undo", session.Temporary, Parameters: new Dictionary<string, string> { ["to"] = h.Id.ToString(CultureInfo.InvariantCulture) }));
        }
    }

    private void DrawSettings(UiDraw ui, UiKit k)
    {
        var area = k.ContentArea;
        float half = (area.Width - k.U(20)) / 2;
        try
        {
            if (ui.BeginChild("##settings.left", half, area.Height))
            {
                ui.SectionDivider("Preview");
                int budget = renderer.FallbackBudget;
                float n = budget;
                if (ui.ValueSlider("Preview detail", ref n, 100, 10_000, 100, "%.0f", new() { Width = 260 })) SavePreviewBudget((int)MathF.Round(n));
                ui.InfoLine("Lower detail helps when your game cannot draw see-through faces.");
                DrawKeepSelection(ui);
                ui.SectionDivider("Saving your changes");
                if (Chip(ui, "kept", "Kept", !temporary)) { temporary = false; session.Temporary = false; OptionsChanged(); }
                ui.SameLine();
                if (Chip(ui, "temporary", "Temporary", temporary)) { temporary = true; session.Temporary = true; OptionsChanged(); }
                ui.InfoLine(temporary ? "Your changes go at the next server restart." : "Your changes stay after a restart.");
                ui.SectionDivider("Tips");
                ui.Toggle("Show a tip on the glance card", ref showTips);
            }
        }
        finally { ui.EndChild(); }
        ui.SameLine();
        try
        {
            if (ui.BeginChild("##settings.right", half, area.Height))
            {
                ui.SectionDivider("Undo");
                ui.InfoLine($"The server keeps your newest {session.Grant.HistoryEntries:N0} undo steps. They are lost at a restart.");
                ui.SectionDivider("Kept areas");
                ui.InfoLine($"Your kept areas add {KeptAreas:N0} extra Flame Altars to the world's list. These are save areas, not usable altars.");
                if (Chip(ui, "kept.read", "Refresh kept areas")) RefreshKept();
                foreach (var row in keptRows)
                {
                    ui.InfoLine($"Saved area {row.Index} · {row.Chunks:N0} parts");
                    ui.SameLine();
                    if (Chip(ui, "release." + row.Index, "See what releasing it does"))
                        Stage(new("release", Parameters: new Dictionary<string, string> { ["area"] = row.Index.ToString(CultureInfo.InvariantCulture) }));
                }
                ui.InfoLine(Message);
                if (HasPreview && ui.ActionButton("Release it · Enter", UiButtonKind.Destructive, new() { Disabled = State.Phase != PreviewPhase.Ready })) Apply();
            }
        }
        finally { ui.EndChild(); }
    }

    /// <summary>Props, loot chests, zones and tool tuning keep their own tab code: the card hosts it as the old window did.</summary>
    private void DrawHosted(UiDraw ui, UiKit k)
    {
        var tab = HostedTab(ShaperPanelTabs.For(session.Grant), job!.Tab);
        if (tab is null) { ui.InfoLine(ShaperJobs.Why(job!, session.Grant)); return; }
        tab.Build(new(session, new PanelTabContainer(ui, k, k.ContentArea, Stage, Drop)));
    }

    // ---- the material flyout ----

    private void DrawFlyout(UiDraw ui)
    {
        lock (gate)
        {
            if (disposed) return;
            // Esc and B are the card's (Back closes this picker first): read here too, one press could step back twice,
            // since both windows see the same key in the same frame.
            if (!ui.HasLayout || !UiWidgets.Available) return;
            var k = flyoutKit.Begin(ui);
            if (!flyoutPlaced && flyout is not null)
            {
                flyoutPlaced = true;
                flyout.Resize(476, 520);
                flyout.MoveTo(1 - FlyoutRight / CanvasWidth, 1 - CardBottom / CanvasHeight, 1, 1);
            }
            var c = ui.Cursor;
            k.Text(c.ScreenX, c.ScreenY, fromSlot ? "WHAT TO CHANGE" : "MATERIAL", GameTextStyle.UiCaption, 12);
            k.Text(c.ScreenX, c.ScreenY + k.U(16), "Choose a material", GameTextStyle.UiSubsection, 22);
            k.At(c.ScreenX, c.ScreenY + k.U(50));
            ui.SearchField("##shaper.material.search", ref materialSearch, "Find a material");
            var tabs = new List<string> { "Recent" };
            tabs.AddRange(Materials.Categories);
            flyoutCategory = Math.Clamp(flyoutCategory, 0, tabs.Count - 1);
            ui.TabStrip("##shaper.material.tabs", tabs, ref flyoutCategory);
            string term = materialSearch.Trim();
            IReadOnlyList<MaterialChoice> list = flyoutCategory == 0
                ? recent.Select(m => Materials.Choices.FirstOrDefault(x => x.Material == m)).OfType<MaterialChoice>()
                    .Where(x => term.Length == 0 || x.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase)).ToArray()
                : Materials.Find(tabs[flyoutCategory], materialSearch);
            MaterialChoice? hovered = null;
            var grid = ui.Cursor;
            float gap = k.U(10), side = Math.Min(k.U(96), (grid.AvailWidth - 3 * gap) / 4);
            if (list.Count == 0)
                ui.InfoLine(flyoutCategory == 0 ? "Materials you pick show here." : Materials.Choices.Count == 0 ? "Materials are loading." : "No materials found. Try another search.");
            byte current = fromSlot ? (byte)(fromMaterial ?? 0) : material;
            for (int i = 0; i < list.Count && i < 64; i++)
            {
                var choice = list[i];
                float x = grid.ScreenX + i % 4 * (side + gap), y = grid.ScreenY + i / 4 * (side + gap);
                var (clicked, item) = k.Hit("##material." + choice.Material, x, y, x + side, y + side);
                k.ItemSlot(x, y, x + side, y + side, Ui.ItemImage(choice.Icon), current == choice.Material || mix.ContainsKey(choice.Material), item);
                if (item.Hovered) hovered = choice;
                if (clicked) PickMaterial(choice.Material, (ui.HeldMods & KeyMods.Shift) != 0);
            }
            if (list.Count > 0) k.At(grid.ScreenX, grid.ScreenY + (Math.Min(list.Count, 64) + 3) / 4 * (side + gap));
            var named = hovered ?? Materials.Choices.FirstOrDefault(x => x.Material == current);
            ui.InfoLine(named?.Name ?? (fromSlot ? "Pick the material to change." : "Pick a material. Shift + click adds it to a mix."));
            if (Chip(ui, "flyout.done", "Done")) flyoutOpen = false;
        }
    }

    private void PickMaterial(byte value, bool addToMix)
    {
        if (fromSlot) { SetFromMaterial(value); flyoutOpen = false; return; }
        if (addToMix)
        {
            if (mix.Count == 0 && material != 0) mix[material] = 1;
            mix[value] = Math.Min(100, mix.GetValueOrDefault(value) + 1);
            OptionsChanged();
            return;
        }
        SetMaterial(value);
        flyoutOpen = false;
    }

    // ---- pictures ----

    /// <summary>A line icon in one colour (PanelArt), loaded once per colour.</summary>
    private UiImage? GlyphImage(string id, byte r, byte g, byte b)
    {
        string key = $"g:{id}:{r},{g},{b}";
        return art.Get(key, () => ArtPng(key, () => PanelArt.Glyph(id, r, g, b)) is { } png ? Ui.LoadImage(png) : null);
    }

    /// <summary>A variant's picture: the shape's own model, the fill operation's voxel picture, or its line icon.</summary>
    private (UiImage? Image, bool Glyph) VariantPicture(JobVariant v, byte r, byte g, byte b)
    {
        if (v.Icon.StartsWith("shape.", StringComparison.Ordinal))
        {
            string kind = v.Icon["shape.".Length..];
            int i = ShapeChoices.All.ToList().FindIndex(s => (s.Masonry?.ToString() ?? s.Id) == kind);
            if (i >= 0)
            {
                if (!shapePng.TryGetValue(i, out var png)) shapePng[i] = png = ShapeThumbnail(ShapeChoices.All[i]);
                return (Picture("shape." + i, png), false);
            }
        }
        if (v.Icon.StartsWith("op.", StringComparison.Ordinal) && FillOps.Contains(v.Op))
            return (Picture("op." + v.Op, ArtPng("op." + v.Op, () => PanelArt.OpPicture(v.Op))), false);
        string glyph = PanelArt.HasGlyph(v.Icon) ? v.Icon : ShaperJobs.Ring.FirstOrDefault(j => j.Variants.Contains(v))?.Icon ?? "more";
        return (GlyphImage(glyph, r, g, b), true);
    }

    private byte[]? ArtPng(string key, Func<byte[]> make)
    {
        if (artPng.TryGetValue(key, out var png)) return png;
        try { png = make(); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or IOException) { png = null; }
        if (artPng.Count > 256) artPng.Clear();
        return artPng[key] = png is not null && SafePicture(png) ? png : null;
    }

    private void DisposeArt() { art.Dispose(); artPng.Clear(); }

    /// <summary>An image in a square at (x, y) screen pixels inside a window (the cursor moves there first).</summary>
    private static void PictureAt(UiDraw ui, UiKit k, UiImage image, float x, float y, float size)
    {
        k.At(x, y);
        ui.Image(image, size, size);
    }

    // ---- keys the card can't see itself ----

    /// <summary>Number keys 1–8 (UiKey has no digits) and the Tab release while a Kiln window has the input. Runs on the
    /// game's window thread: it only queues work for the client tick.</summary>
    private void ListenForKeys()
    {
        try { keys = KeyInput.Listen(OnPanelKey, KeyListenFlags.None); }
        catch (Exception e) when (e is InvalidOperationException or NotSupportedException or DllNotFoundException or EntryPointNotFoundException) { keys = null; }
    }

    private bool OnPanelKey(KeyPress k)
    {
        if (k.TextInput || k.IsMouse || k.IsPad || k.IsPointer) return false;
        if (k.Down && !k.Repeat && k.Captured && k.Code is >= 0x31 and <= 0x38)
        {
            int number = (int)k.Code - 0x30;
            incoming.Enqueue(() => { if (State.Open && !UiWidgets.Input.TextActive) JumpTo(number); });
        }
        else if (!k.Down && k.Code == Client.ShaperInput.Tab)
            incoming.Enqueue(() => { if (Palette.Mode == PaletteMode.Held) TabUp(); });
        return false;
    }
}

/// <summary>A tab that isn't built in this build: the card says so instead of hiding the job.</summary>
public abstract class EmptyPanelSlot(ShaperTabs tab, string title) : IShaperPanelTab
{
    public ShaperTabs Tab => tab;
    public string Title => title;
    public int Order => ShaperPanelTabs.Order(tab);
    public void Build(ShaperPanelContext context) { if (context.Container is PanelTabContainer c) c.Draw.InfoLine("These tools are not ready in this build."); }
}
public sealed class PropsPanelSlot() : EmptyPanelSlot(ShaperTabs.Props, "Props");
public sealed class ChestsPanelSlot() : EmptyPanelSlot(ShaperTabs.Chests, "Chests");
public sealed class ZonesPanelSlot() : EmptyPanelSlot(ShaperTabs.Zones, "Zones");
public sealed class TuningPanelSlot() : EmptyPanelSlot(ShaperTabs.Tuning, "Tuning");
