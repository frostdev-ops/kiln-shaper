namespace KilnShaper.Props;

/// <summary>Waits for a short pause in the typing before a search goes to the server. Each request uses one of the player's
/// reads (a dozen, then one a second), so a request per letter soon had a longer word refused.</summary>
internal sealed class SearchPause
{
    /// <summary>How long after the last letter the search is sent.</summary>
    public const long Ms = 250;
    private long due;

    /// <summary>The player changed the text.</summary>
    public void Typed(long now) => due = Math.Max(1, now + Ms);

    /// <summary>Something else sends the text already (a page, another category).</summary>
    public void Clear() => due = 0;

    /// <summary>True once, when the typing paused.</summary>
    public bool Take(long now)
    {
        if (due == 0 || now < due) return false;
        due = 0;
        return true;
    }
}
