using System.Text.Json;

namespace KilnShaper.Panel;

/// <summary>Client-only onboarding progress, keyed by the local Steam player rather than a reused world entity slot.
/// Complete only changes memory on the render thread; Flush writes on the client tick. No network or world state.</summary>
internal sealed class PanelHelpProgress(Func<string?> read, Action<string> write)
{
    private HashSet<ulong>? completed;
    private bool dirty;
    internal ulong Player { get; set; }
    internal bool Visible { get { Load(); return !completed!.Contains(Player); } }

    internal void Complete()
    {
        Load();
        dirty |= completed!.Add(Player);
    }

    internal void Flush()
    {
        if (!dirty) return;
        write(JsonSerializer.Serialize(completed!.Order().ToArray()));
        dirty = false;
    }

    private void Load()
    {
        if (completed is not null) return;
        try { completed = JsonSerializer.Deserialize<HashSet<ulong>>(read() ?? "[]") ?? []; }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { completed = []; }
    }
}
