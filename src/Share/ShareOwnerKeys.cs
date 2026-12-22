using System.Security.Cryptography;
using System.Text.Json;
using KilnShaper.Core.Texts;

namespace KilnShaper.Share;

/// <summary>A signed-out share's owner key (Crucible's anonymous shares: 32 random bytes as lowercase hex, sent as
/// <c>Authorization: CrucibleOwner &lt;key&gt;</c>). It can only remove that one share. Code is null until Crucible
/// answered with the share's code; Name is the blueprint's name, for the player's list.</summary>
public sealed record ShareOwnerKey(string Key, string? Code, DateTimeOffset Created, string? Name = null);

/// <summary>Where signed-out shares keep their owner keys. A key is kept (<see cref="Begin"/>) before the upload, so a
/// share Crucible made is never left without its key. Every change is stored before it counts; a change that can't be
/// stored throws and changes nothing.</summary>
public interface IShareOwnerKeys
{
    IReadOnlyList<ShareOwnerKey> All { get; }
    /// <summary>A new key, kept before it is used.</summary>
    string Begin(string? name = null);
    void Bind(string key, string code);
    void Forget(string key);
    string? KeyFor(string code);
}

public class MemoryShareOwnerKeys(Func<DateTimeOffset>? clock = null) : IShareOwnerKeys
{
    /// <summary>Kept keys at most (the oldest go first).</summary>
    public const int Max = 2000;
    /// <summary>A key that never got a code (the upload failed in a way that can't tell) goes after this long.</summary>
    public static readonly TimeSpan Unbound = TimeSpan.FromDays(7);
    private readonly object gate = new();
    private List<ShareOwnerKey> keys = [];
    private DateTimeOffset Now => clock?.Invoke() ?? DateTimeOffset.UtcNow;
    public IReadOnlyList<ShareOwnerKey> All { get { lock (gate) return [.. keys]; } }
    public string Begin(string? name = null)
    {
        string key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        Change(list => list.Add(new(key, null, Now, name)));
        return key;
    }
    public void Bind(string key, string code) => Change(list =>
    {
        int i = list.FindIndex(k => k.Key == key);
        if (i >= 0) list[i] = list[i] with { Code = code };
    });
    public void Forget(string key) => Change(list => list.RemoveAll(k => k.Key == key));
    public string? KeyFor(string code) { lock (gate) return keys.LastOrDefault(k => k.Code == code)?.Key; }
    private void Change(Action<List<ShareOwnerKey>> change)
    {
        lock (gate)
        {
            var next = new List<ShareOwnerKey>(Stored() ?? keys); change(next); Prune(next);
            Save(next); keys = next;
        }
    }
    private void Prune(List<ShareOwnerKey> list)
    {
        var cut = Now - Unbound;
        list.RemoveAll(k => k.Code is null && k.Created < cut);
        if (list.Count > Max) list.RemoveRange(0, list.Count - Max);
    }
    /// <summary>The stored list a change starts from, when there is one besides this memory; throws when it can't be read
    /// right now, and then nothing changes.</summary>
    protected virtual IReadOnlyList<ShareOwnerKey>? Stored() => null;
    /// <summary>Stores the whole list; throws when it can't, and then nothing changes.</summary>
    protected virtual void Save(IReadOnlyList<ShareOwnerKey> list) { }
    protected void Load(IEnumerable<ShareOwnerKey> list) { lock (gate) { var loaded = list.ToList(); Prune(loaded); keys = loaded; } }
}

/// <summary>Owner keys in a JSON file next to Shaper's other files: written whole through a temporary file, readable by
/// the player only where the system has file modes, never through a link. A key is the only way to take its share back, so
/// the file is never written over unread: a change starts from what the file holds now (another game on this PC may have
/// added keys), waits while the file can't be opened, and puts a damaged file aside.</summary>
public sealed class FileShareOwnerKeys : MemoryShareOwnerKeys
{
    /// <summary>More than <see cref="MemoryShareOwnerKeys.Max"/> keys take, with the longest names: anything larger isn't
    /// a key list.</summary>
    private const long MaxFileBytes = 4 << 20;
    private readonly string path;
    public FileShareOwnerKeys(string path, Func<DateTimeOffset>? clock = null) : base(clock)
    {
        this.path = Path.GetFullPath(path);
        try { if (Read(out _) is { } list) Load(list); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
    /// <summary>The file's keys; null without a file (a link counts as none, and <see cref="Save"/> refuses it) and for a
    /// <paramref name="damaged"/> one.</summary>
    private List<ShareOwnerKey>? Read(out bool damaged)
    {
        damaged = false;
        var file = new FileInfo(path);
        if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0) return null;
        if (file.Length > MaxFileBytes) { damaged = true; return null; }
        try
        {
            return [.. (JsonSerializer.Deserialize<ShareOwnerKey[]>(File.ReadAllBytes(path)) ?? [])
                .Where(k => k is { Key.Length: 64 } && k.Key.All(char.IsAsciiHexDigitLower))];
        }
        catch (JsonException) { damaged = true; return null; }
    }
    protected override IReadOnlyList<ShareOwnerKey>? Stored()
    {
        var list = Read(out bool damaged);
        if (damaged) File.Move(path, path + ".damaged-" + Guid.NewGuid().ToString("N")[..8]);
        return list;
    }
    protected override void Save(IReadOnlyList<ShareOwnerKey> list)
    {
        string? folder = Path.GetDirectoryName(path);
        if (folder is not null) Directory.CreateDirectory(folder);
        if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw TextErrors.IO(TextRef.Of("share.files.key_link"), "The Crucible key file cannot be a link.");
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        try
        {
            using (var file = new FileStream(temp, options)) { file.Write(JsonSerializer.SerializeToUtf8Bytes(list)); file.Flush(flushToDisk: true); }
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
