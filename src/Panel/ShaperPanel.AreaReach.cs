using System.Globalization;
using Kiln;
using KilnShaper.Protocol;
using KilnShaper.Selections;

namespace KilnShaper.Panel;

/// <summary>The marked area's height on the tools' cards, and what Raise, Lower and Level area do with it.</summary>
public sealed partial class ShaperPanel
{
    // ---- Height (Depth where the tool goes down) ----

    /// <summary>The slider's end for an area's height in cells; a click on the value takes more.</summary>
    private const int TallestArea = 128;
    /// <summary>How long a height that was asked for shows while the server hasn't answered.</summary>
    private const long HeightPatienceMs = 2000;

    // The height the player set and the area hasn't yet: sent once the number rests (the preview's own pause).
    private sealed record HeightEdit(int Wanted, uint Revision, bool Down, long At, bool Sent, string? Refusal);
    private HeightEdit? heightEdit;

    /// <summary>The tools whose card has the marked area's height: not Raise, Lower and Level, which reach as far as they need.</summary>
    internal static bool ShowsAreaHeight(JobVariant v) => v.Op != "path" && !AreaReach.Reaches(v.Op);

    /// <summary>Clear and Drain go down from the area's top: their row is Depth.</summary>
    internal static bool GoesDown(JobVariant v) => v.Op is "excavate" or "drain";

    private void DrawAreaHeight(UiDraw ui, UiKit k, JobVariant v)
    {
        if (!ShowsAreaHeight(v) || session.Selection.Selection is not { } s || s.Shape == SelectionShape.Curve) return;
        int now = s.Bounds.SizeY, shown = AreaHeightShown(now);
        if (CellsRow(ui, k, "area.height", GoesDown(v) ? ShaperLocale.Get("panel.row.depth") : ShaperLocale.Get("panel.row.height"), ref shown, 1, Math.Max(TallestArea, now)))
            SetAreaHeight(shown);
    }

    /// <summary>The height the row shows: the one just set, until the area has it, the server turned it down or it never answers.</summary>
    private int AreaHeightShown(int now)
    {
        if (heightEdit is not { } e) return now;
        if (e.Revision != session.Selection.Revision) { heightEdit = null; return now; }
        if (e.Sent && (Clock() - e.At > HeightPatienceMs || cardRefusal is not null && !ReferenceEquals(cardRefusal, e.Refusal)))
        {
            heightEdit = null;
            Changed(); // the area is as it was: its preview again
            return now;
        }
        return e.Wanted;
    }

    /// <summary>Makes the marked area <paramref name="cells"/> high (its top moves; Depth: its bottom), as the card's row does.</summary>
    internal void SetAreaHeight(int cells)
    {
        lock (gate)
        {
            if (VariantOf(job) is not { } v || session.Selection.Selection is null) return;
            Drop();
            heightEdit = new(Math.Max(1, cells), session.Selection.Revision, GoesDown(v), Clock(), false, cardRefusal);
            debounce.Changed(Clock()); // also for Copy, which has no preview of its own
        }
    }

    /// <summary>The number rested: the area is asked to grow or shrink; its answer builds the preview. False: nothing to ask.</summary>
    private bool SendAreaHeight()
    {
        if (heightEdit is not { Sent: false } e) return false;
        int by = session.Selection.Selection is { } s && e.Revision == session.Selection.Revision ? e.Wanted - s.Bounds.SizeY : 0;
        if (by == 0) { heightEdit = null; return false; }
        heightEdit = e with { Sent = true, At = Clock() };
        ResizeArea(by > 0 ? "expand" : "contract", Math.Abs(by), e.Down ? "down" : "up");
        return true;
    }

    /// <summary>Grows, shrinks or moves the marked area. Its first corner's height stays the player's.</summary>
    private void ResizeArea(string op, int cells, string face)
    {
        resizedAt = Clock();
        RequestFromUi(op, new ShaperArgs().Set("cells", cells).Set("face", face));
    }

    // ---- the first corner's height ----

    // When the player last grew, shrank or moved the area; an area that changes much later is a new one (a refused resize changes
    // nothing, and no answer says so).
    private long? resizedAt;
    private const long ResizePatienceMs = 5000;
    private int? firstCorner;
    private CellBox? cornerArea;

    /// <summary>A new area: the height Level goes to.</summary>
    private void NoteFirstCorner()
    {
        var s = session.Selection;
        firstCorner = AreaReach.FirstCorner(firstCorner, cornerArea, s.Selection, s.Pos1?.Y, resizedAt is { } at && Clock() - at < ResizePatienceMs);
        cornerArea = s.Selection?.Bounds;
        resizedAt = null;
    }

    private int LevelHeight(SelectionWire area) => firstCorner ?? AreaReach.FirstCorner(null, null, area, session.Selection.Pos1?.Y, false)!.Value;

    /// <summary>The area the tool's preview is sent with, where it isn't the marked one as it is; null: that one.</summary>
    private SelectionWire? ReachOf(JobVariant v) => !AreaReach.Reaches(v.Op) || session.Selection.Selection is not { } s ? null
        : AreaReach.Of(v.Op, s, amount, v.Op == "flatten" ? LevelHeight(s) : 0, session.Grant.MaxCells, FollowsGround);

    private bool FollowsGround => (session.ServerCan & ServerCan.FollowsGround) != 0;

    /// <summary>With an area taller than the marked one goes what was marked, so that the server knows which ground is meant.</summary>
    private void AddMarkedHeights(Dictionary<string, string> p, JobVariant v)
    {
        if (!AreaReach.Reaches(v.Op) || !FollowsGround || session.Selection.Selection is not { } s || s.Shape == SelectionShape.Curve) return;
        p[ShaperToolIds.Marked] = string.Create(CultureInfo.InvariantCulture, $"{s.Bounds.Y},{s.Bounds.Y + s.Bounds.SizeY - 1}");
    }
}
