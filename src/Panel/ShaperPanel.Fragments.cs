namespace KilnShaper.Panel;

public sealed partial class ShaperPanel
{
    internal const string FragmentRepairName = "Clear floating bits";
    internal const string FragmentRepairOption = "Clear floating bits only";
    internal const string FragmentRepairHelp = "Removes detached near-empty bits in the marked area and leaves the shape as it is.";
    private bool fragmentsOnly;

    private bool FragmentRepair(JobVariant v) => fragmentsOnly && v.Op == "smooth" && v.Kind == JobKind.Area;
    private string AreaToolLabel(JobVariant v) => FragmentRepair(v) ? FragmentRepairName : v.Label;

    /// <summary>The Smooth area's visual toggle uses the same automatic preview and undo path as ordinary smoothing.
    /// Changing it drops the old preview before rebuilding, so Enter cannot apply the previous mode.</summary>
    internal void SetFragmentRepair(bool only)
    {
        lock (gate)
        {
            if (disposed || fragmentsOnly == only) return;
            fragmentsOnly = only;
            OptionsChanged();
        }
    }
}
