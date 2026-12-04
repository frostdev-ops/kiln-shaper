namespace KilnShaper.Panel;

/// <summary>Persistent staging hook for an armed extra-lane tool. Safe from either the client tick or a render callback;
/// it uses the panel's exact freeze/preview/Enter pipeline. False: no live panel, no rights, or an edit is busy.
/// The per-frame PanelTabContainer must not be retained; keep a PanelDraft and call this instead.</summary>
public static class ShaperPanelStaging
{
    private sealed record Registration(Func<PanelDraft, bool> Stage, Func<PanelDraft, string?, double, bool>? Arm);
    private static Registration? current;
    public static bool TryStage(PanelDraft draft) => Volatile.Read(ref current)?.Stage(draft) ?? false;
    /// <summary>Arms the live panel's preview-first tool (for validated commands). False when no panel can arm it.</summary>
    public static bool TryArmTool(PanelDraft draft, string? name = null, double repeatsPerSecond = 0) =>
        Volatile.Read(ref current)?.Arm?.Invoke(draft, name, repeatsPerSecond) ?? false;
    internal static IDisposable Attach(Func<PanelDraft, bool> callback, Func<PanelDraft, string?, double, bool>? arm = null)
    {
        var registration = new Registration(callback, arm);
        Interlocked.Exchange(ref current, registration);
        return new Lease(registration);
    }
    private sealed class Lease(Registration registration) : IDisposable
    {
        public void Dispose() => Interlocked.CompareExchange(ref current, null, registration);
    }
}
