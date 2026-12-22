using Kiln;
using KilnShaper.Preview;
using KilnShaper.Protocol;
using KilnShaper.Selections;

namespace KilnShaper.Panel;

/// <summary>The arrow in the world for the chosen tool's side (<see cref="SideArrow"/>). It also shows while the card is open: that is
/// where the side is picked.</summary>
public sealed partial class ShaperPanel
{
    /// <summary>The side the chosen tool goes to at the marked area: the picked one, or the one its preview fixed. For a ramp made in the
    /// area, its low side. Null: no such tool, or nothing picked yet.</summary>
    internal ShaperFace? PickedSide
    {
        get
        {
            lock (gate)
            {
                if (VariantOf(job) is not { } v) return null;
                if (v.Op == "wedge") return KindOf(v) == JobKind.Area ? RampSide() : null;
                return TakesSide(v) || job!.Id == "area" && State.Open && (!everySide || session.Selection.Selection?.Shape == SelectionShape.Curve) ? pickedSide : null;
            }
        }
    }

    // "Face me" is the side the preview on screen has, not the one the camera has turned to since.
    private ShaperFace? RampSide() => WedgeFacingNow(
        HasPreview && State.Draft is { Operation: "wedge", Parameters: { } made } && made.TryGetValue(ShaperToolIds.Facing, out var fixedNow) ? fixedNow : wedgeFacing);

    private sealed record SideShown(ShaperFace Side, string Word);
    private volatile SideShown? sideShown; // made on the tick, read by the frame without the lock

    private void TickSideArrow()
    {
        var side = (modeOn || State.Open) && !(State.Open && Palette.Open) && session.Selection.Selection is not null ? PickedSide : null;
        if (side is not { } way) { sideShown = null; return; }
        var v = VariantOf(job)!;
        string word = v.Op == "wedge" ? ShaperLocale.Get("panel.shapes.wedge_low_side") : TakesSide(v) ? v.Label : "";
        if (sideShown is not { } now || now.Side != way || now.Word != word) sideShown = new(way, word);
    }

    private void DrawSideArrow(RenderFrameEvent frame)
    {
        if (!frame.PlayHudShown || sideShown is not { } shown || session.Selection.Selection is not { } area) return;
        if (WorldCanvas.Of(frame) is not { Ready: true } world) return;
        var (min, max) = session.Grid.Corners(area.Bounds);
        SideArrow.Draw(world, min, max, shown.Side, shown.Word);
    }
}
