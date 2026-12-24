using Kiln;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Selections;

namespace KilnShaper.Panel;

/// <summary>The Copy &amp; paste card, and the direction picker it shares with the Area card.</summary>
public sealed partial class ShaperPanel
{
    private void DrawCopy(UiDraw ui, UiKit k)
    {
        DrawVariantTiles(ui, k);
        var v = VariantOf(job)!;
        CantUse(ui, k, v);
        if (DrawOptions(ui, k, v)) return;
        if (v.Op == "paste") { DrawPaste(ui, k, v); return; }
        Section(ui, k, ShaperLocale.Get("panel.row.area"));
        DrawMarkedArea(ui, k);
        DrawAreaHeight(ui, k, v);
        switch (v.Op)
        {
            case "copy":
                Section(ui, k, ShaperLocale.Get("panel.copy.heading"));
                DrawCopyHeld(ui, k);
                DrawCopyActions(ui, k, back: null);
                return;
            case "stack":
                CellsOrCount(ui, k, "stack.count", ShaperLocale.Get("panel.copy.copies"), ref repeats, 1, 64, null);
                Sentence(ui, k, Numbered("stack.row", new(repeats + 1), static n => ShaperLocale.Get("panel.copy.in_a_row", n.A)));
                DrawSides(ui, k, allSides: false);
                DrawReplaces(ui, k);
                break;
            case "move":
                CellsOption(ui, k, "move.cells", ShaperLocale.Get("panel.row.distance"), ref amount, 1, 256);
                DrawSides(ui, k, allSides: false);
                DrawReplaces(ui, k);
                break;
        }
        OptionSwitch(ui, "copy.objects", ShaperLocale.Get("panel.copy.include_props"), ref includeProps);
        DrawMoreOptions(ui, k, v);
    }

    private void CellsOrCount(UiDraw ui, UiKit k, string id, string label, ref int count, int min, int max, string? beside)
    {
        if (NumberRow(ui, k, id, label, ref count, min, max, beside: beside)) OptionsChanged();
    }

    // ---- Paste ----

    private void DrawPaste(UiDraw ui, UiKit k, JobVariant v)
    {
        Section(ui, k, ShaperLocale.Get("panel.copy.heading"));
        DrawCopyHeld(ui, k);
        // two presses make half a turn; a mirror and a turn make the other mirror
        int turn = ButtonRow(ui, k, "copy.turn",
        [
            new(ChipLabel(ShaperLocale.Get("panel.copy.turn_left"), "turn.left")),
            new(KeyLabel("turn.right", ShaperLocale.Get("panel.copy.turn_right"), "rotate")),
            new(KeyLabel("turn.mirror", ShaperLocale.Get("panel.copy.mirror"), "mirror")),
            new(ChipLabel(ShaperLocale.Get("panel.copy.upside_down"), "turn.over")),
        ]);
        if (turn >= 0) TurnCopy(turn);
        Section(ui, k, ShaperLocale.Get("panel.copy.lands"));
        // a copy fitted to the ground has its own rule for what is in the way
        if (!siteFit) DrawReplaces(ui, k);
        OptionSwitch(ui, "copy.objects", ShaperLocale.Get("panel.copy.bring_props"), ref includeProps);
        bool fit = siteFit;
        if (Switch(ui, ChipLabel(ShaperLocale.Get("panel.copy.fit_ground"), "copy.site"), ref fit)) SetSiteFit(fit);
        if (!siteFit && Pointed(k, ui.LastItem)) Hint(ShaperLocale.Get("panel.blueprints.fit_ground_hint"));
        if (siteFit && !DrawSiteSummary(ui, k)) Sentence(ui, k, ShaperLocale.Get("panel.blueprints.fit_ground_hint"));
        bool lineUp = session.LineUpPieces;
        if (Switch(ui, ChipLabel(ShaperLocale.Get("panel.copy.line_up"), "copy.line_up"), ref lineUp)) SetLineUpPieces(lineUp);
        if (Pointed(k, ui.LastItem)) Hint(ShaperLocale.Get("panel.copy.line_up_hint"));
        DrawCopyActions(ui, k, CopiedAt, onMark: MayHaveCopy);
        DrawMoreOptions(ui, k, v);
    }

    /// <summary>Turns or mirrors the copy: left, right, mirror, upside down (R and M do the middle two).</summary>
    internal void TurnCopy(int how)
    {
        Drop();
        if (how is 0 or 1) RequestFromUi("rotate", new ShaperArgs().Set("degrees", how == 0 ? 270 : 90));
        else if (how == 2) RequestFromUi("flip");
        else RequestFromUi("flip", new ShaperArgs().Set("axis", "up-down"));
    }

    // A button's words with the key that does the same ("Turn right (R)"), made again when the key or the language changes.
    private readonly Dictionary<string, (int Words, string Text)> keyLabels = [];
    private string KeyLabel(string id, string words, string action)
    {
        if (keyLabels.TryGetValue(id, out var kept) && kept.Words == footerWords) return kept.Text;
        string text = (Shortcuts[action].IsNone ? words : ShaperLocale.Get("panel.copy.with_key", words, Client.ShaperHintBoard.KeyName(Shortcuts.Label(action)))) + "##" + id;
        keyLabels[id] = (footerWords, text);
        return text;
    }

    /// <summary>What a copy takes the place of where it lands: only what its own cells touch, all of its box, or nothing.</summary>
    internal enum Landing { Touches, Box, Nothing }

    internal Landing Lands
    {
        get => merge ? Landing.Nothing : includeAir ? Landing.Box : Landing.Touches;
        set { merge = value == Landing.Nothing; includeAir = value == Landing.Box; }
    }

    private void DrawReplaces(UiDraw ui, UiKit k)
    {
        var now = Lands;
        int pick = ButtonRow(ui, k, "copy.replaces",
        [
            new(ChipLabel(ShaperLocale.Get("panel.copy.replaces.touches"), "replaces.touches"), now == Landing.Touches),
            new(ChipLabel(ShaperLocale.Get("panel.copy.replaces.box"), "replaces.box"), now == Landing.Box),
            new(ChipLabel(ShaperLocale.Get("panel.copy.replaces.nothing"), "replaces.nothing"), now == Landing.Nothing),
        ], ShaperLocale.Get("panel.copy.replaces.label"));
        if (pick >= 0) { Lands = (Landing)pick; OptionsChanged(); }
    }

    // ---- the copy in hand ----

    private (int X, int Y, int Z)? copySize;
    /// <summary>Where the copy was taken: its low corner; null when that isn't known (a loaded blueprint).</summary>
    internal CellPos? CopiedAt { get; private set; }

    /// <summary>An answer that changed the copy: its size, and where it was taken.</summary>
    private void NoteCopy(ShaperResult r)
    {
        if (!r.Ok || r.Id == State.PreviewId && State.Phase == PreviewPhase.Loading) return;
        switch (r.Op)
        {
            case "copy" or "cut" when (r.Op == "cut" ? frozenSelection : session.Selection.Selection) is { } s:
                copySize = (s.Bounds.SizeX, s.Bounds.SizeY, s.Bounds.SizeZ);
                CopiedAt = new(s.Bounds.X, s.Bounds.Y, s.Bounds.Z);
                break;
            case "rotate" when copySize is { } size: copySize = (size.Z, size.Y, size.X); break;
            // a Blueprint may be the copy now: nothing is known of its size or of where it was taken
            case "schem" or "share.transfer" or "share.library": copySize = null; CopiedAt = null; copyUnknown = true; return;
            default: return;
        }
        copyUnknown = false;
    }
    private bool copyUnknown;

    /// <summary>The copy in hand: as the session says, or a server that doesn't say, as this panel saw it copied and turned.</summary>
    private (int X, int Y, int Z)? CopySize => session.Copy is { } copy ? (copy.SizeX, copy.SizeY, copy.SizeZ) : copySize;

    private void DrawCopyHeld(UiDraw ui, UiKit k)
    {
        if (CopySize is not { } s) { if (!copyUnknown) Sentence(ui, k, ShaperLocale.Get("panel.copy.none")); return; }
        ValueLine(ui, k, Numbered("copy.cells", new(s.X, s.Y, s.Z), static n => ShaperLocale.Get("panel.context.cells", n.A, n.B, n.C)),
            cellSize <= 0 ? null : Numbered("copy.metres", new(s.X * cellSize, s.Y * cellSize, s.Z * cellSize), static n => ShaperLocale.Get("panel.context.metres", n.A, n.B, n.C)));
    }

    /// <summary>Paste where the copy was taken: its preview there; Enter makes it.</summary>
    private void PasteBack(CellPos from)
    {
        if (VariantOf(job) is not { Op: "paste" } v) return;
        var draft = MakeDraft(v);
        Stage(draft with { Parameters = new Dictionary<string, string>(draft.Parameters!) { ["at"] = ShaperArgs.FormatCell(from) } });
    }

    // ---- which way ----

    private ShaperFace? pickedSide;
    private bool everySide;

    internal static bool TakesSide(JobVariant v) => v.Op is "stack" or "move";

    /// <summary>The picker's button as clicking it does ("left", "up", "all").</summary>
    internal void PickSide(string id)
    {
        lock (gate)
        {
            everySide = id == SideChoice.All;
            if (!everySide) pickedSide = SideChoice.Side(id, SafeWedgeLook());
            OptionsChanged();
        }
    }

    /// <summary>The picked side; without a pick, away from the player now, and that from then on.</summary>
    private ShaperFace SideNow() => pickedSide ??= SideChoice.Side("away", SafeWedgeLook());

    /// <summary>The side as the server's word. <paramref name="allSides"/>: growing and shrinking also take every side.</summary>
    private string Direction(bool allSides) => allSides && everySide ? SideChoice.All : ShaperText.Face(SideNow());

    private void DrawSides(UiDraw ui, UiKit k, bool allSides)
    {
        string now = everySide && allSides ? SideChoice.All : SideChoice.Id(SideNow(), SafeWedgeLook());
        ReadOnlySpan<RowButton> sides =
        [
            new(ChipLabel(ShaperLocale.Get("panel.direction.left"), "direction.left"), now == "left"),
            new(ChipLabel(ShaperLocale.Get("panel.direction.right"), "direction.right"), now == "right"),
            new(ChipLabel(ShaperLocale.Get("panel.direction.away"), "direction.away"), now == "away"),
            new(ChipLabel(ShaperLocale.Get("panel.direction.towards"), "direction.towards"), now == "towards"),
            new(ChipLabel(ShaperLocale.Get("panel.direction.up"), "direction.up"), now == "up"),
            new(ChipLabel(ShaperLocale.Get("panel.direction.down"), "direction.down"), now == "down"),
            new(ChipLabel(ShaperLocale.Get("panel.direction.all"), "direction.all"), now == SideChoice.All),
        ];
        int pick = ButtonRow(ui, k, allSides ? "direction.all" : "direction", allSides ? sides : sides[..6]);
        if (pick >= 0) PickSide(pick < 6 ? SideChoice.Ids[pick] : SideChoice.All);
    }
}
