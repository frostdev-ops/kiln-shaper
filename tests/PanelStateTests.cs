using Kiln;
using KilnShaper.Panel;
using Xunit;
namespace KilnShaper.Tests;
public sealed class PanelStateTests
{
    [Fact] public void Tab_only_toggles_window_not_staged_edit()
    {
        var state = new PanelState(); state.Stage(10, new("set")); state.Ready(10);
        state.Toggle(); Assert.True(state.Open); state.Toggle(); Assert.False(state.Open);
        Assert.Equal(PreviewPhase.Ready, state.Phase);
    }
    [Fact] public void Enter_cannot_apply_before_preview_and_applies_only_once()
    {
        var s = new PanelState(); Assert.Null(s.Apply()); s.Stage(7, new("replace", true, 42));
        Assert.Null(s.Apply()); Assert.False(s.Ready(6)); Assert.True(s.Ready(7));
        Assert.Equal(new("replace", true, 42), s.Apply()); Assert.Null(s.Apply());
        Assert.False(s.Finish(6)); Assert.True(s.Finish(7)); Assert.Equal(PreviewPhase.Empty, s.Phase);
    }
    [Fact] public void Esc_invalidates_late_preview_and_never_cancels_running_edit()
    {
        var s = new PanelState(); s.Stage(1, new("set")); s.Drop(); Assert.False(s.Ready(1));
        s.Stage(2, new("set")); s.Ready(2); s.Apply(); s.Drop(); Assert.Equal(PreviewPhase.Applying, s.Phase);
    }
    [Fact] public void New_parameters_invalidate_previous_preview()
    {
        var s = new PanelState(); s.Stage(1, new("set")); s.Ready(1); s.Stage(2, new("walls"));
        Assert.False(s.Ready(1)); Assert.Null(s.Apply()); Assert.Equal("walls", s.Draft!.Operation);
    }
    [Fact] public void Jobs_are_correlated_clamped_and_cancel_only_once()
    {
        var j = new JobView(); j.Start(4); Assert.False(j.Update(3, 10, 10, "Old"));
        Assert.True(j.Update(4, 20, 10, "Filling")); Assert.Equal(1, j.Fraction);
        Assert.True(j.Cancel()); Assert.False(j.Cancel()); Assert.False(j.CanCancel);
        Assert.True(j.Update(4, 2, 10, "Putting it back", true)); Assert.Equal(.2f, j.Fraction);
        Assert.False(j.CanCancel); Assert.False(j.Complete(3)); Assert.True(j.Complete(4));
    }
    [Theory] [InlineData(-5, 10, 0)] [InlineData(3, 0, 0)] [InlineData(5, 10, .5f)]
    public void Job_progress_handles_unknown_and_bad_counts(long done, long total, float fraction)
    {
        var j = new JobView(); j.Start(1); j.Update(1, done, total, "Working"); Assert.Equal(fraction, j.Fraction);
    }
    [Fact] public void Picker_uses_supplied_assets_and_combines_category_and_search()
    {
        var p = new MaterialPicker([new(1, "Forest dirt", "Ground", new(11), Color.White),
            new(128, "Rough stone", "Blocks", new(22), Color.White), new(2, "Stone", "Ground", new(33), Color.White)]);
        Assert.Equal(new[] { "All", "Blocks", "Ground" }, p.Categories);
        Assert.Equal((uint)22, Assert.Single(p.Find("Blocks", " stone ")).Icon.Value);
        Assert.Equal(2, p.Find("All", "STONE").Count); Assert.Empty(p.Find("Ground", "rough"));
    }
    [Theory] [InlineData(10, int.MaxValue, 1, 64, 64)] [InlineData(1, -1, 1, 64, 1)] [InlineData(3, 1, 1, 64, 4)]
    public void Number_arrows_stay_in_bounds(int value, int delta, int min, int max, int result) =>
        Assert.Equal(result, PanelNumbers.Step(value, delta, min, max));
}
