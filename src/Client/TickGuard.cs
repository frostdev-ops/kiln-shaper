namespace KilnShaper.Client;

/// <summary>Runs one part of a client tick on its own (hotfix-101): a part that throws is logged once, with its stack, and
/// the caller goes on with the next part. Kiln drops a whole Client.Tick handler after 5 faults in a row, so a tick handler
/// that runs its parts through this never faults, and one broken part can't stop the wand, the brush, the panel or Shaper
/// mode. A part that works again and later breaks again is logged again, once a minute at most. One thread (the tick that owns it).</summary>
internal sealed class TickGuard(Action<string> warn)
{
    private readonly HashSet<string> failing = new(StringComparer.Ordinal);

    /// <summary>Milliseconds (tests set it).</summary>
    internal Func<long> Clock { get; set; } = () => Environment.TickCount64;

    /// <summary>A guard that warns in <paramref name="context"/>'s log (none without one: tests).</summary>
    public static TickGuard For(Kiln.ModContext? context) => new(line => context?.Log.Warn(line));

    /// <summary>Whether <paramref name="part"/> threw on its last run.</summary>
    public bool Failing(string part) => failing.Contains(part);

    /// <summary>Runs <paramref name="step"/>; false when it threw (logged the first time in a row, with the stack).</summary>
    public bool Run(string part, Action step)
    {
        try
        {
            step();
            failing.Remove(part);
            return true;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (failing.Add(part) && Due(part, out int skipped))
            {
                string more = skipped > 0 ? $" ({skipped} more failures since the last line were not logged)" : "";
                try { warn($"Kiln Shaper: the {part} failed on the client tick{more}; the rest keeps running (again: not logged): {e}"); }
                catch (Exception l) when (l is not OutOfMemoryException) { /* logging must never take the tick down */ }
            }
            return false;
        }
    }

    // review-101: a part that fails on and off (every other tick) starts a new run of failures each time; it is logged
    // again only a minute after its last line, so it can't write a stack trace on every second tick.
    private const long RelogMs = 60_000;
    private readonly Dictionary<string, (long At, int Skipped)> logged = new(StringComparer.Ordinal);

    private bool Due(string part, out int skipped)
    {
        long now = Clock();
        if (logged.TryGetValue(part, out var last) && now - last.At < RelogMs)
        {
            logged[part] = (last.At, last.Skipped + 1);
            skipped = 0;
            return false;
        }
        skipped = last.Skipped;
        logged[part] = (now, 0);
        return true;
    }
}
