using KilnShaper.Client;

namespace KilnShaper.Panel;

/// <summary>The panel's one preview, as a feature's own tool (the props tool) needs it for the same gesture as the panel's tools:
/// whose preview is on screen, make it, take it away. Client main thread.</summary>
internal interface IPreviewHost
{
    /// <summary>The preview on screen, being built or ready; 0: none. A tool remembers the one its own click asked for.</summary>
    uint PreviewShown { get; }
    /// <summary>Enter would make it now.</summary>
    bool PreviewReady { get; }
    /// <summary>The player had time to see it before the button of <paramref name="click"/> went down. A click that came sooner makes
    /// nothing: it is the second half of a double click.</summary>
    bool PreviewSeen(in ShaperToolClick click);
    /// <summary>A change is being made: a click does nothing but say so (<see cref="SayStillMaking"/>).</summary>
    bool Making { get; }
    void SayStillMaking();
    /// <summary>What Enter does: makes the preview, or says why not yet.</summary>
    bool Apply();
    void Drop();
    /// <summary>This preview is out of date (its tool asks for the new one soon): Enter must wait for that.</summary>
    void OutOfDate(uint preview);
    /// <summary>The tool asked for this preview, and does so once more with <paramref name="again"/> (as it is in the hand then, in the same
    /// place; false: it no longer can). The panel needs it when the player lets a refused change include what is protected.</summary>
    void AskedBy(uint preview, Func<bool> again);
}

/// <summary>Persistent staging hook for an armed extra-lane tool. Safe from either the client tick or a render callback;
/// it uses the panel's exact freeze/preview/Enter pipeline. False: no live panel, no rights, or an edit is busy.
/// The per-frame PanelTabContainer must not be retained; keep a PanelDraft and call this instead.</summary>
public static class ShaperPanelStaging
{
    private sealed record Registration(Func<PanelDraft, bool> Stage, Func<PanelDraft, string?, double, bool>? Arm, IPreviewHost? Host);
    private static Registration? current;
    public static bool TryStage(PanelDraft draft) => Volatile.Read(ref current)?.Stage(draft) ?? false;
    /// <summary>Arms the live panel's preview-first tool (for validated commands). False when no panel can arm it.</summary>
    public static bool TryArmTool(PanelDraft draft, string? name = null, double repeatsPerSecond = 0) =>
        Volatile.Read(ref current)?.Arm?.Invoke(draft, name, repeatsPerSecond) ?? false;
    /// <summary>The live panel's preview; null without a panel.</summary>
    internal static IPreviewHost? Host => Volatile.Read(ref current)?.Host;
    internal static IDisposable Attach(Func<PanelDraft, bool> callback, Func<PanelDraft, string?, double, bool>? arm = null, IPreviewHost? host = null)
    {
        var registration = new Registration(callback, arm, host);
        Interlocked.Exchange(ref current, registration);
        return new Lease(registration);
    }
    private sealed class Lease(Registration registration) : IDisposable
    {
        public void Dispose() => Interlocked.CompareExchange(ref current, null, registration);
    }
}
