namespace KilnShaper.Panel;

public sealed partial class ShaperPanel
{
    internal static string FragmentRepairName => ShaperLocale.Get("panel.fragments.name");
    internal static string FragmentRepairOption => ShaperLocale.Get("panel.fragments.option");
    internal static string FragmentRepairHelp => ShaperLocale.Get("panel.fragments.help");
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
