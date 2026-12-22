namespace KilnShaper.Panel;

/// <summary>Owns only mod-loaded pictures, never Ui.ItemImage's shared game icons. Evicts one least-recently-used image,
/// not an entire grid that has just submitted draw commands. A page draws at most 16 pictures, under the 48-image cap.
/// A picture that doesn't load (a damaged PNG in a blueprint file) is tried again once a second, not in every frame.</summary>
internal sealed class PanelPictureCache<T>(int capacity, Func<long>? now = null) : IDisposable where T : class, IDisposable
{
    private const long RetryMs = 1_000;
    private readonly Func<long> now = now ?? (() => Environment.TickCount64);
    private readonly Dictionary<string, (T Image, long Used)> entries = [];
    private readonly Dictionary<string, long> broken = []; // when each picture that did not load may be tried again
    private long clock;
    public T? Get(string key, Func<T?> create)
    {
        if (entries.TryGetValue(key, out var old)) { entries[key] = (old.Image, ++clock); return old.Image; }
        if (broken.TryGetValue(key, out long again) && now() < again) return null;
        var image = create();
        if (image is null)
        {
            if (broken.Count >= 256) broken.Clear();
            broken[key] = now() + RetryMs;
            return null;
        }
        broken.Remove(key);
        if (entries.Count >= capacity)
        {
            var victim = entries.MinBy(x => x.Value.Used);
            victim.Value.Image.Dispose(); entries.Remove(victim.Key);
        }
        entries.Add(key, (image, ++clock)); return image;
    }
    public void Dispose() { foreach (var entry in entries.Values) entry.Image.Dispose(); entries.Clear(); }
}
