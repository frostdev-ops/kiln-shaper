namespace KilnShaper.Panel;

/// <summary>Owns only mod-loaded pictures, never Ui.ItemImage's shared game icons. Evicts one least-recently-used image,
/// not an entire grid that has just submitted draw commands. A page draws at most 16 pictures, under the 48-image cap.</summary>
internal sealed class PanelPictureCache<T>(int capacity) : IDisposable where T : class, IDisposable
{
    private readonly Dictionary<string, (T Image, long Used)> entries = [];
    private long clock;
    public T? Get(string key, Func<T?> create)
    {
        if (entries.TryGetValue(key, out var old)) { entries[key] = (old.Image, ++clock); return old.Image; }
        var image = create();
        if (image is null) return null;
        if (entries.Count >= capacity)
        {
            var victim = entries.MinBy(x => x.Value.Used);
            victim.Value.Image.Dispose(); entries.Remove(victim.Key);
        }
        entries.Add(key, (image, ++clock)); return image;
    }
    public void Dispose() { foreach (var entry in entries.Values) entry.Image.Dispose(); entries.Clear(); }
}
