using Kiln;
using KilnShaper.Ops;
using KilnShaper.Protocol;
using Xunit;
using Cell = KilnShaper.Core.Cell;
using CellChange = KilnShaper.Core.CellChange;

namespace KilnShaper.Tests;

public sealed class EmptyCellPreviewTests
{
    [Fact]
    public void Invisible_material_changes_are_written_but_do_not_hide_adjacent_repaint_faces()
    {
        List<CellChange> changes =
        [
            new(new(0, 0, 0), new Cell(5), new Cell(9)),
            new(new(1, 0, 0), Cell.Of(200, 0), Cell.Of(210, 0)),
            new(new(2, 0, 0), Cell.Of(5), Cell.Of(9)),
        ];
        using var plan = KernelPlan.From(changes, new CellBox(0, 0, 0, 3, 1, 1));
        Assert.Equal(3, plan.Count); // All three exact-byte changes must still reach the world and undo.
        Assert.Equal(2, plan.Repainted);
        Assert.Equal((ushort)9, plan.Edit(new(0, 0, 0), Voxel.Of(5, 0)).Raw);
        var sparse = ProposedSurface.Faces(plan.Changes().ToDictionary(c => c.Position, c => c.Cell));
        var dense = ProposedSurface.Thinned(plan, 100, TestContext.Current.CancellationToken);
        Assert.Equal(10, sparse[PreviewKind.Repainted].Count);
        Assert.Equal(sparse[PreviewKind.Repainted], dense[PreviewKind.Repainted].Faces);
        Assert.DoesNotContain(dense[PreviewKind.Repainted].Faces, f => f.Cell.X == 0);
        Assert.Contains(dense[PreviewKind.Repainted].Faces, f => f.Cell.X == 1 && f.Direction == BuildFaceDirection.NegativeX);
    }
}
