using Kiln;
using KilnShaper.Client;
using KilnShaper.Protocol;
using KilnShaper.Selections;

namespace KilnShaper.Panel;

/// <summary>The tool cards' bodies: what the tool is made of, each thing once and in the order the player needs it. Fill's and the
/// parts every card shares are here (the materials, the marked area, More options); the rows themselves are in
/// ShaperPanel.CardBody.cs.</summary>
public sealed partial class ShaperPanel
{
    /// <summary>The cards made of <see cref="CardBody"/>'s rows.</summary>
    internal static bool RowCard(string jobId) => jobId is "fill" or "shapes" or "ground" or "copy" or "area" or "history";

    private void DrawRowCard(UiDraw ui, UiKit k)
    {
        using var look = ui.TokenOverride(BodyTokens(k));
        using var gaps = ui.PushVar(UiStyleVar.ItemSpacing, k.U(CardBody.Gap), k.U(CardBody.RowGap));
        switch (job!.Id)
        {
            case "fill": DrawFill(ui, k); break;
            case "shapes": DrawShapes(ui, k); break;
            case "ground": DrawGround(ui, k); break;
            case "copy": DrawCopy(ui, k); break;
            case "area": DrawArea(ui, k); break;
            case "history": DrawHistory(ui, k); break;
        }
    }

    // ---- words with numbers in them ----

    private readonly record struct Numbers(double A, double B = 0, double C = 0, double D = 0);
    private readonly Dictionary<string, (Numbers Of, int Words, string Text)> numbered = [];

    /// <summary>A text with numbers in it (<paramref name="id"/>: its place on the card), made again only when one of them or the
    /// language changes: the card is drawn every frame.</summary>
    private string Numbered(string id, Numbers of, Func<Numbers, string> words)
    {
        if (numbered.TryGetValue(id, out var kept) && kept.Of == of && kept.Words == footerWords) return kept.Text;
        string text = words(of);
        numbered[id] = (of, footerWords, text);
        return text;
    }

    // ---- the materials ----

    /// <summary>The tools that change one material into another: their card has a row for each.</summary>
    internal static bool Swaps(JobVariant v) => v.Op is "replace" or "tapestry" || v.Op == "brush" && v.Value == "replace";

    /// <summary>The material the tool takes, or the one it changes and the one it becomes.</summary>
    private void DrawMaterials(UiDraw ui, UiKit k, JobVariant v)
    {
        bool swap = Swaps(v);
        if (!swap && !v.NeedsMaterial) return;
        Section(ui, k, ShaperLocale.Get("panel.material.heading"));
        if (CanUseGroundsOwn(v))
        {
            if (Switch(ui, ChipLabel(ShaperLocale.Get("panel.material.grounds_own"), "ground.own"), ref groundsOwn)) OptionsChanged();
            if (groundsOwn) return;
        }
        bool into = swap && ChangeFilled(v);
        if (swap) MaterialRow(ui, k, from: true, SwapCaption(from: true, next: !into), next: !into);
        MaterialRow(ui, k, from: false, swap ? SwapCaption(from: false, next: into) : null, next: into);
        if (WaterFor(v)) Sentence(ui, k, WaterBlocked(v) ?? WaterNote());
        else if (air && v.Op == "path") Sentence(ui, k, ShaperLocale.Get("panel.enter.pick_material"));
        // card-footer: the picker's bottom line stays short; what Air does with Replace is said here
        else if (air && v.Op == "replace") Sentence(ui, k, ShaperLocale.Get("panel.picker.air_replace"));
        // a middle click while a mix is on keeps the mix: the material it took is one click away
        if (pendingMixSample is { } pending && HasActiveMix && SmallLine(ui, k, "sample.replace_mix", TerrainSampleText.ReplaceMix(pending.Name))) ApplyPendingSampleReplacingMix();
    }

    /// <summary>"Change" and "Into"; the one the next middle click fills names that key ("Into (Middle button)").</summary>
    internal string SwapCaption(bool from, bool next)
    {
        string words = from ? ShaperLocale.Get("panel.material.change") : ShaperLocale.Get("panel.material.into");
        if (!next || Shortcuts["sample"].IsNone) return words;
        ref var kept = ref swapCaptions[from ? 0 : 1];
        if (kept.Text is null || kept.Words != footerWords) kept = (footerWords, ShaperLocale.Get("panel.copy.with_key", words, Client.ShaperHintBoard.KeyName(Shortcuts.Label("sample"))));
        return kept.Text;
    }
    private readonly (int Words, string? Text)[] swapCaptions = new (int, string?)[2];

    // The width of a name's longest word, by the name and its size.
    private readonly Dictionary<(string Name, float Size), float> longestWords = [];
    private float LongestWord(UiKit k, string name, float size)
    {
        if (longestWords.TryGetValue((name, size), out float kept)) return kept;
        if (longestWords.Count >= 256) longestWords.Clear();
        float longest = 0;
        foreach (string word in name.Split(' ')) longest = Math.Max(longest, WordsWidth(k, word, GameTextStyle.UiControl, size));
        return longestWords[(name, size)] = longest;
    }

    /// <summary>One material in a row: its picture, its name beside it, the ones used last, and All, which opens the picker. A mix
    /// shows its materials in the picture and a button that ends it.</summary>
    private void MaterialRow(UiDraw ui, UiKit k, bool from, string? caption, bool next = false)
    {
        var c = ui.Cursor;
        long now = Clock();
        float size = Sz(k, CardBody.Text), words = Sz(k, CardBody.ButtonText), small = Sz(k, CardBody.Caption), text = Client.ShaperTextScale.Of(k);
        float width = MathF.Floor(c.AvailWidth / k.Scale), slot = caption is not null || tightBody ? MaterialRowLayout.SwapSlot : MaterialRowLayout.Slot;
        bool mixed = !from && mix.Count > 0, isWater = !from && water, isAir = !from && air;
        byte value = from ? (byte)(fromMaterial ?? 0) : material;
        var choice = mixed || isWater || isAir ? null : Materials.Of(value);
        string name = mixed ? MixWords() : isAir ? AirName : isWater ? WaterName : choice?.Name ?? ShaperLocale.Get("panel.material.pick_one");

        string allId = from ? "slot.from.all" : "slot.into.all", all = ChipLabel(ShaperLocale.Get("panel.material.all"), allId);
        string more = ChipLabel(ShaperLocale.Get("side_panel.more_materials"), allId);
        string clear = ChipLabel(ShaperLocale.Get("panel.material.clear_mix"), "mix.clear");
        float allWide = WordsWidth(k, all, GameTextStyle.UiButton, words) + CardBody.ButtonPad, moreWide = WordsWidth(k, more, GameTextStyle.UiButton, words) + CardBody.ButtonPad;
        float clearWide = mixed ? WordsWidth(k, clear, GameTextStyle.UiButton, words) + CardBody.ButtonPad : 0;
        int others = 0;
        if (!from && !mixed) foreach (byte m in recent) if ((m != material || isWater || isAir) && Materials.Of(m) is { Unlisted: false }) others++;
        float line = k.LineHeight(GameTextStyle.UiControl, size), captionHigh = caption is null ? 0 : k.LineHeight(GameTextStyle.UiCaption, small);
        float captionWide = caption is null ? 0 : WordsWidth(k, caption, GameTextStyle.UiCaption, small);
        float nameOnly = WordsWidth(k, name, GameTextStyle.UiControl, size), ending = mixed ? clearWide + CardBody.Gap : 0;
        int nameLines = Math.Max(1, (int)((k.U(slot) - captionHigh) / line));
        string? plain = next && caption is not null ? SwapCaption(from, next: false) : null;
        float plainWide = plain is null ? captionWide : WordsWidth(k, plain, GameTextStyle.UiCaption, small);
        var (row, longer, keyless) = MaterialRowLayout.Fit(width, slot, nameOnly, LongestWord(k, name, size), captionWide, plainWide, others, allWide + ending, moreWide + ending, nameLines);
        if (longer) (all, allWide) = (more, moreWide);
        if (keyless) caption = plain;

        // the name wraps between its words; the row grows with it
        float wrap = k.U(row.NameWidth), px = k.U(size);
        bool oneLine = WordsWidth(k, name, GameTextStyle.UiControl, size) <= row.NameWidth;
        float nameHigh = oneLine ? line : ui.MeasureText(name, px, wrap).Height, high = Math.Max(k.U(slot), captionHigh + nameHigh);
        float x = c.ScreenX, y = c.ScreenY, side = k.U(slot), top = y + (high - side) / 2;

        string slotId = from ? "##slot.from" : "##slot.into";
        // a new material in the slot (picked in the picker, a recent one, a number key): the slot pops
        var feel = PanelFeel.Ui.Get(slotId, now);
        if (MaterialShown(from ? "slot.from" : "slot.into", mixed ? -3 : isAir ? -1 : isWater ? -2 : value)) feel.PickAt = Math.Max(1, now);
        bool open = flyoutOpen && !siteSupportSlot && fromSlot == from;
        var (clicked, item) = FeelDraw.Slot(k, slotId, x, top, x + side, top + side,
            mixed ? null : isAir ? AirPicture() : isWater ? WaterPicture() : choice is null ? null : PictureOf(choice), open, now: now, badge: false);
        if (mixed) DrawMixPictures(ui, k, x, top, side);
        float at = y + (high - captionHigh - nameHigh) / 2, nx = x + k.U(row.Name);
        if (caption is not null) k.Text(nx, at, caption, GameTextStyle.UiCaption, small, next ? UiToken.Gold : null);
        var ink = open ? UiToken.Gold : UiToken.Ink;
        if (oneLine) k.Text(nx, at + captionHigh, name, GameTextStyle.UiControl, size, ink);
        else ui.DrawText(UiLayer.Window, nx, at + captionHigh, name, k.TokenColor(ink), px, wrap);
        if (Pointed(k, item)) Hint(from ? ShaperLocale.Get("panel.feel.hint.pick_from") : ShaperLocale.Get("panel.feel.hint.pick_material"));
        if (clicked) OpenFlyout(from);

        if (row.Recents > 0)
        {
            float rx = x + k.U(row.Recent), wide = k.U(MaterialRowLayout.SmallSlot), ry = y + (high - wide) / 2;
            int shown = 0;
            for (int i = 0; i < recent.Count && shown < row.Recents; i++)
            {
                byte m = recent[i];
                if (m == material && !isWater && !isAir || Materials.Of(m) is not { Unlisted: false } other) continue;
                shown++;
                var (picked, tile) = FeelDraw.Slot(k, RecentId(m), rx, ry, rx + wide, ry + wide, Ui.ItemImage(other.Icon), false, now: now);
                if (Pointed(k, tile)) { k.Tip(rx, ry - k.U(24), other.Name, x + c.AvailWidth); Hint(ShaperLocale.Get("panel.feel.hint.recent", other.Name)); }
                if (picked) { SetMaterial(m); break; } // the list has a new order now
                rx += wide + k.U(MaterialRowLayout.SmallGap);
            }
        }
        float by = y + (high - k.U(CardBody.ButtonAt(text))) / 2;
        if (mixed && SmallButton(ui, k, clear, x + k.U(row.All), by, clearWide)) { mix.Clear(); OptionsChanged(); }
        if (SmallButton(ui, k, all, x + k.U(width - allWide), by, allWide, selected: false)) OpenFlyout(from);
        EndRow(ui, k, x, y, x + c.AvailWidth, y + high);
        if (tightBody && caption is null) sparedBody += Math.Max(0, k.U(MaterialRowLayout.Slot) - high);
    }

    private readonly Dictionary<byte, string> recentIds = [];
    private string RecentId(byte m) => recentIds.TryGetValue(m, out var id) ? id : recentIds[m] = "##recent." + m;

    // A mix's first four materials in the slot, two and two.
    private void DrawMixPictures(UiDraw ui, UiKit k, float x, float y, float side)
    {
        float edge = side * .14f, half = (side - 2 * edge) / 2;
        int i = 0;
        foreach (byte m in mix.Keys)
        {
            if (i == 4) break;
            if (Materials.Of(m) is { } c && PictureOf(c) is { } picture)
                PanelLayout.Picture(ui, k, picture, x + edge + i % 2 * half, y + edge + i / 2 * half, half);
            i++;
        }
    }

    // ---- the marked area ----

    /// <summary>The marked area in cells and metres with Unmark at the end, or how to mark one. <paramref name="sayEmpty"/>: a
    /// card where it matters that the area holds no ground and no block says so.</summary>
    private void DrawMarkedArea(UiDraw ui, UiKit k, bool sayEmpty = false)
    {
        if (session.Selection.Selection is not { } s) { Sentence(ui, k, ShaperLocale.Get("panel.context.no_area")); return; }
        if (ValueLine(ui, k, AreaCells(s.Bounds), AreaMetres(s.Bounds), ChipLabel(ShaperLocale.Get("panel.context.clear"), "area.clear"))) Unmark();
        if (sayEmpty && session.GroundOfArea() is { Inside: false } empty) Sentence(ui, k, EmptyArea(empty.Under));
    }

    /// <summary>The tools that only change what is there: an empty area gives them nothing to do.</summary>
    private static bool ChangesWhatIsThere(string op) => op is "replace" or "excavate" or "hollow" or "overlay" or "tapestry" or "smooth" or "lower";

    // under: how many cells down the ground or a block is (1: the area stands on it); null: none near, or not known.
    private static string EmptyArea(int? under) => under switch
    {
        null => ShaperLocale.Get("panel.context.empty"),
        1 => ShaperLocale.Get("panel.context.empty_stands"),
        _ => ShaperLocale.Get("panel.context.empty_hangs"),
    };

    private string AreaCells(Kiln.CellBox b) =>
        Numbered("area.cells", new(b.SizeX, b.SizeY, b.SizeZ), static n => ShaperLocale.Get("panel.context.cells", n.A, n.B, n.C));

    private string? AreaMetres(Kiln.CellBox b) => cellSize <= 0 ? null
        : Numbered("area.metres", new(b.SizeX * cellSize, b.SizeY * cellSize, b.SizeZ * cellSize), static n => ShaperLocale.Get("panel.context.metres", n.A, n.B, n.C));

    private void Unmark()
    {
        Drop(); debounce.Cancel();
        RequestFromUi("sel", new ShaperArgs().Set("#0", "clear"));
    }

    // ---- numbers of the tool ----

    /// <summary>A setting in cells with its metres; a change goes to the preview or the armed tool.</summary>
    private void CellsOption(UiDraw ui, UiKit k, string id, string label, ref int cells, int min, int max, int step = 1)
    {
        if (CellsRow(ui, k, id, label, ref cells, min, max, step)) OptionsChanged();
    }

    /// <summary>A size "9 cells across", kept as the cells from the middle.</summary>
    private void AcrossOption(UiDraw ui, UiKit k, string id, ref int fromMiddle, int min, int max)
    {
        if (AcrossRow(ui, k, id, ShaperLocale.Get("panel.row.across"), ref fromMiddle, min, max)) OptionsChanged();
    }

    /// <summary>A switch of the tool's.</summary>
    private void OptionSwitch(UiDraw ui, string id, string label, ref bool on)
    {
        if (Switch(ui, ChipLabel(label, id), ref on)) OptionsChanged();
    }

    /// <summary>One small button on a line of its own.</summary>
    private bool SmallLine(UiDraw ui, UiKit k, string id, string label, bool selected = false, bool disabled = false, string? hint = null)
    {
        var c = ui.Cursor;
        string whole = ChipLabel(label, id);
        float text = Client.ShaperTextScale.Of(k), width = Math.Min(WordsWidth(k, whole, GameTextStyle.UiButton, Sz(k, CardBody.ButtonText)) + CardBody.ButtonPad, c.AvailWidth / k.Scale);
        bool clicked = SmallButton(ui, k, whole, c.ScreenX, c.ScreenY, width, selected, disabled);
        if (hint is not null && Pointed(k, ui.LastItem)) Hint(hint);
        EndRow(ui, k, c.ScreenX, c.ScreenY, c.ScreenX + c.AvailWidth, c.ScreenY + k.U(CardBody.ButtonAt(text)));
        return clicked;
    }

    // ---- More options ----

    /// <summary>Whether <paramref name="v"/>'s card offers "Include protected objects and zones": to an admin, and not where it does
    /// nothing (a copy fitted to the ground leaves protected objects where they are either way).</summary>
    internal bool OffersProtected(JobVariant v) => session.Grant.Admin && !(v.Op == "paste" && siteFit);

    /// <summary>Whether <paramref name="v"/>'s card has the More options fold. Remove objects has none: nothing in it is the tool's.</summary>
    internal static bool HasMoreOptions(JobVariant v) => v.Op != ShaperJobs.RemoveObjects;

    /// <summary>The end of a tool's rows: the chest switch and the button to More options, with the ones that are on beside it (they
    /// go with the next change, so they are never out of sight). A brush has the button for its item in the same row.</summary>
    private void DrawMoreOptions(UiDraw ui, UiKit k, JobVariant v)
    {
        DrawAnywaySwitch(ui, k);
        DrawChestSwitch(ui, k);
        if (!HasMoreOptions(v)) return;
        bool brush = v.Kind == JobKind.Brush;
        var on = OptionsOn(v);
        RowButton more = new(ChipLabel(ShaperLocale.Get("panel.options.more"), "more"), Hint: on.Count > 0 ? on.All : null);
        var c = ui.Cursor;
        float top = c.ScreenY, right = c.ScreenX + c.AvailWidth, size = Sz(k, CardBody.Text);
        int hit, inHand = 0;
        if (brush)
        {
            inHand = BrushOnButton;
            var (label, hint) = BrushItemButton(inHand);
            float words = Sz(k, CardBody.ButtonText);
            bool brief = BrushButtonIsBrief(WordsWidth(k, label, GameTextStyle.UiButton, words), WordsWidth(k, more.Label, GameTextStyle.UiButton, words),
                on.Count > 0 ? WordsWidth(k, on.Number, GameTextStyle.UiControl, size) : 0, c.AvailWidth / k.Scale);
            if (brief) (label, hint) = BrushItemButton(inHand, brief: true);
            hit = ButtonRow(ui, k, "more.brush", [new(ChipLabel(label, "brush.item"), Hint: hint), more], version: brief ? -1 - inHand : inHand);
        }
        else hit = ButtonRow(ui, k, "more", [more]);

        if (on.Count > 0)
        {
            float at = rowEnd + k.U(2 * CardBody.Gap);
            string? beside = MostNamed(k, on, (right - at) / k.Scale, size);
            if (beside is null && tightBody)
            {
                beside = on.Number; // no line of its own where the body is short of room: the button's tip names them
                sparedBody += k.LineHeight(GameTextStyle.UiControl, size) + k.U(CardBody.RowGap);
            }
            if (beside is not null)
                k.Text(at, top + (k.U(CardBody.ButtonAt(Client.ShaperTextScale.Of(k))) - k.LineHeight(GameTextStyle.UiControl, size)) / 2, beside, GameTextStyle.UiControl, size, UiToken.Gold);
            else Sentence(ui, k, MostNamed(k, on, c.AvailWidth / k.Scale - 2, size) ?? on.All, UiToken.Gold);
        }
        if (hit == (brush ? 1 : 0)) ToggleMoreOptions();
        else if (hit == 0) GiveBrushItem(inHand);
    }

    /// <summary>Options that are on, in short words. <paramref name="Shorter"/>: with fewer and fewer of them named, "Protected too +2".
    /// <paramref name="Number"/>: only how many, "3 on".</summary>
    internal sealed record OptionsNamed(int On, int Words, int Count, string All, string[] Shorter, string Number);
    private OptionsNamed optionsOn = new(0, -1, 0, "", [], "");

    /// <summary>The options that are on and go with <paramref name="v"/>'s next change, the one that reaches furthest first.</summary>
    internal OptionsNamed OptionsOn(JobVariant v)
    {
        bool masks = !WaterTool(v) && v.Op != "clearcube";
        int on = Fitted(v) ? 0 : (includeProtected && OffersProtected(v) ? 1 : 0) | (temporaryOnce && !temporary ? 2 : 0) | (masks && maskCategory == "Ground" ? 4 : 0) |
            (masks && maskCategory == "Blocks" ? 8 : 0) | (masks && maskSurface ? 16 : 0) | (masks && maskSolid ? 32 : 0) | (masks && maskAir ? 64 : 0);
        return optionsOn.On == on && optionsOn.Words == footerWords ? optionsOn : optionsOn = NameOptions(on, footerWords);
    }

    // On its own: its lambda would cost the steady frame an object.
    private static OptionsNamed NameOptions(int on, int language)
    {
        List<string> words = [];
        if ((on & 1) != 0) words.Add(ShaperLocale.Get("panel.options.on_protected"));
        if ((on & 2) != 0) words.Add(ShaperLocale.Get("panel.options.on_temporary"));
        if ((on & 4) != 0) words.Add(ShaperLocale.Get("panel.options.mask_ground"));
        if ((on & 8) != 0) words.Add(ShaperLocale.Get("panel.options.mask_blocks"));
        if ((on & 16) != 0) words.Add(ShaperLocale.Get("panel.options.mask_surface"));
        if ((on & 32) != 0) words.Add(ShaperLocale.Get("panel.options.mask_solid"));
        if ((on & 64) != 0) words.Add(ShaperLocale.Get("panel.options.mask_air"));
        var shorter = Enumerable.Range(1, Math.Max(0, words.Count - 1)).Select(left => string.Join(" · ", words.SkipLast(left)) + " +" + left).ToArray();
        return new(on, language, words.Count, string.Join(" · ", words), shorter, ShaperLocale.Get("panel.options.on_count", words.Count));
    }

    // As many of them by name as there is room for; null: not even one.
    private string? MostNamed(UiKit k, OptionsNamed on, float room, float size)
    {
        if (WordsWidth(k, on.All, GameTextStyle.UiControl, size) <= room) return on.All;
        foreach (string text in on.Shorter) if (WordsWidth(k, text, GameTextStyle.UiControl, size) <= room) return text;
        return null;
    }

    /// <summary>More options in the place of the tool's own rows, so that the card is no taller for it: masks, a one-off temporary
    /// change, protected objects (admins). False while it is closed.</summary>
    private bool DrawOptions(UiDraw ui, UiKit k, JobVariant v)
    {
        if (!moreOpen || !HasMoreOptions(v)) return false;
        Section(ui, k, ShaperLocale.Get("panel.options.more"));
        if (Fitted(v))
        {
            // the server places all of a fitted copy, for good and nothing protected with it: its options are how it fits
            DrawSiteControls(ui, k);
            if (SmallLine(ui, k, "more", ShaperLocale.Get("panel.options.fewer"), selected: true)) ToggleMoreOptions();
            return true;
        }
        bool changed = false;
        if (WaterTool(v)) Sentence(ui, k, WaterNoMask);
        else if (v.Op != "clearcube")
        {
            int material = ButtonRow(ui, k, "mask",
            [
                new(ChipLabel(ShaperLocale.Get("panel.options.mask_all"), "mask.All"), maskCategory == "All"),
                new(ChipLabel(ShaperLocale.Get("panel.options.mask_ground"), "mask.Ground"), maskCategory == "Ground"),
                new(ChipLabel(ShaperLocale.Get("panel.options.mask_blocks"), "mask.Blocks"), maskCategory == "Blocks"),
            ]);
            if (material >= 0) { maskCategory = material switch { 1 => "Ground", 2 => "Blocks", _ => "All" }; changed = true; }
            changed |= Switch(ui, ShaperLocale.Get("panel.options.mask_surface"), ref maskSurface) | Switch(ui, ShaperLocale.Get("panel.options.mask_solid"), ref maskSolid) |
                Switch(ui, ShaperLocale.Get("panel.options.mask_air"), ref maskAir);
        }
        if (temporary) Sentence(ui, k, ShaperLocale.Get("panel.options.temporary_note"));
        else changed |= Switch(ui, ShaperLocale.Get("panel.options.temporary_once"), ref temporaryOnce);
        if (OffersProtected(v))
        {
            if (Switch(ui, ShaperLocale.Get("panel.options.include_protected"), ref includeProtected)) { protectedForBrush = includeProtected && v.Kind == JobKind.Brush; changed = true; }
            // protect-scope (Wulfhram): the switch is one change only (it turns off when a change is made); say so. A brush's strokes
            // are many: there it stays.
            Sentence(ui, k, v.Kind == JobKind.Brush ? ShaperLocale.Get("panel.options.include_protected_brush") : ShaperLocale.Get("panel.options.include_protected_once"));
        }
        if (alsoChests) DrawChestSwitch(ui, k);
        if (SmallLine(ui, k, "more", ShaperLocale.Get("panel.options.fewer"), selected: true)) ToggleMoreOptions();
        if (changed) OptionsChanged();
        return true;
    }

    // ---- Fill & replace ----

    private void DrawFill(UiDraw ui, UiKit k)
    {
        DrawVariantTiles(ui, k);
        var v = VariantOf(job)!;
        CantUse(ui, k, v);
        if (DrawOptions(ui, k, v)) return;
        if (v.Op == "clearcube") { DrawClearCube(ui, k); DrawMoreOptions(ui, k, v); return; }
        DrawMaterials(ui, k, v);
        Section(ui, k, ShaperLocale.Get("panel.row.area"));
        if (v.Op == "path") DrawPath(ui, k);
        else
        {
            DrawMarkedArea(ui, k, ChangesWhatIsThere(v.Op));
            DrawAreaHeight(ui, k, v);
        }
        switch (v.Op)
        {
            case "drain": Sentence(ui, k, WaterBlocked(v) ?? WaterNote()); break;
            case "hollow": CellsOption(ui, k, "hollow.wall", ShaperLocale.Get("panel.row.wall"), ref thickness, 1, 32); break;
            case "excavate": OptionSwitch(ui, "clear.objects", ShaperLocale.Get("panel.clearcube.props"), ref clearObjects); break;
        }
        DrawMoreOptions(ui, k, v);
    }

    /// <summary>Whether Clear and Clear cube take the loose objects too: their own switch, not Paste's.</summary>
    private bool clearObjects = true;

    /// <summary>A tool the player's group can't use says so first.</summary>
    private void CantUse(UiDraw ui, UiKit k, JobVariant v)
    {
        if (!ShaperJobs.Allowed(v, session.Grant)) Sentence(ui, k, ShaperLocale.Get("panel.enter.group_cant"));
    }

    private static readonly int[] clearSizes = [8, 16, 32, 48];

    private void DrawClearCube(UiDraw ui, UiKit k)
    {
        Section(ui, k, ShaperLocale.Get("panel.row.size"));
        int preset = ButtonRow(ui, k, "clearcube.size",
        [
            new(ChipLabel(ShaperLocale.Get("panel.clearcube.preset_small"), "clearcube.size.8"), clearSize == clearSizes[0]),
            new(ChipLabel(ShaperLocale.Get("panel.clearcube.preset_medium"), "clearcube.size.16"), clearSize == clearSizes[1]),
            new(ChipLabel(ShaperLocale.Get("panel.clearcube.preset_large"), "clearcube.size.32"), clearSize == clearSizes[2]),
            new(ChipLabel(ShaperLocale.Get("panel.clearcube.preset_huge"), "clearcube.size.48"), clearSize == clearSizes[3]),
        ]);
        if (preset >= 0) { clearSize = clearSizes[preset]; OptionsChanged(); }
        CellsOption(ui, k, "clearcube", ShaperLocale.Get("panel.clearcube.across"), ref clearSize, Ops.ClearCubeOperation.MinSize, Ops.ClearCubeOperation.MaxSize, step: 2);
        int anchor = ButtonRow(ui, k, "clearcube.anchor",
        [
            new(ChipLabel(ShaperLocale.Get("panel.clearcube.anchor_bottom"), "clearcube.anchor.bottom"), clearAnchor == "bottom"),
            new(ChipLabel(ShaperLocale.Get("panel.clearcube.anchor_center"), "clearcube.anchor.center"), clearAnchor == "center"),
        ]);
        if (anchor >= 0) { clearAnchor = anchor == 0 ? "bottom" : "center"; OptionsChanged(); }
        OptionSwitch(ui, "clear.objects", ShaperLocale.Get("panel.clearcube.props"), ref clearObjects);
    }

    /// <summary>Make path: its curve, how deep it paints and how much it clears above, and how long it can be in the player's
    /// group.</summary>
    private void DrawPath(UiDraw ui, UiKit k)
    {
        var curve = session.Selection.Selection is { Shape: SelectionShape.Curve, Curve: { } held } ? held : null;
        if (curve is null) Sentence(ui, k, ShaperLocale.Get("panel.enter.need_curve"));
        else DrawMarkedArea(ui, k);
        if (SmallLine(ui, k, "path.edit_curve", ShaperLocale.Get("panel.path.edit_curve"))) Choose("area", "area.curve");
        CellsOption(ui, k, "path.depth", ShaperLocale.Get("panel.row.depth"), ref pathDepth, Core.Ops.PathOperations.MinDepth, Core.Ops.PathOperations.MaxDepth);
        CellsOption(ui, k, "path.clear", ShaperLocale.Get("panel.path.clear_above"), ref pathClear, 0, Core.Ops.PathOperations.MaxClearAbove);
        if (PathLimit(curve) is { } most)
            Sentence(ui, k, Numbered("path.limit", new(most * cellSize), static n => ShaperLocale.Get("panel.path.limit", n.A)));
    }

    /// <summary>The longest path in cells the player's group may paint at this width and depth, as the server reckons it before it
    /// starts; null without a limit.</summary>
    internal double? PathLimit(CurveWire? curve)
    {
        if (session.Grant.MaxCells <= 0 || cellSize <= 0) return null;
        double wide = curve is null ? Core.Selections.Curve.DefaultWidth
            : curve.Section == (byte)Core.Selections.CurveSection.Flat ? curve.Width : 2 * curve.Radius;
        return Math.Max(0, Math.Floor(session.Grant.MaxCells / ((wide + 1) * (pathDepth + pathClear)) - 1 - wide));
    }
}
