using System.Buffers.Binary;
using Kiln;
using KilnShaper.Core.Ops;
using KilnShaper.Core.Schematics;
using KilnShaper.Protocol;
using SCellPos = KilnShaper.Core.CellPos;
using SCellBox = KilnShaper.Core.CellBox;

namespace KilnShaper.Panel;

public sealed partial class ShaperPanel
{
    private SchematicLibrary? library;
    private readonly PanelPictureCache<UiImage> pictures = new(48);
    private readonly Dictionary<int, byte[]> shapePng = [];
    private uint historyId, keptId;
    private int historyOffset, keptOffset;
    private readonly List<PanelHistoryEntry> historyRows = [];
    public IReadOnlyList<int> KeptAreaNumbers => keptRows.Select(x => x.Index).ToArray();
    /// <summary>One kept area as the card shows it: its number, its size and the way there, as <c>/sh kept</c> says it.</summary>
    private sealed record KeptRow(int Index, string Words) { public string ButtonId { get; } = "release." + Index.ToString(System.Globalization.CultureInfo.InvariantCulture); }
    /// <summary>The kept areas' lines (tests).</summary>
    internal IReadOnlyList<string> KeptLines { get { lock (gate) return keptRows.Select(x => x.Words).ToArray(); } }
    /// <summary>Where the player looks from; null without a camera (tests replace it).</summary>
    internal Func<WorldPosition?> LooksFrom { get; init; } = () => Render.CameraAvailable ? Render.Camera.Position : null;

    /// <summary>"Saved area 2 · 5 parts (about 120 m north)". An older server doesn't send where it is.</summary>
    private string KeptWords(int number, int chunks, string? box)
    {
        string row = ShaperLocale.Get("panel.settings.kept_row", number, chunks);
        if (cellSize <= 0 || LooksFrom() is not { } at || box?.Split(',') is not { Length: 6 } n) return row;
        Span<double> v = stackalloc double[6];
        for (int i = 0; i < 6; i++) if (!double.TryParse(n[i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v[i])) return row;
        double x = Math.Clamp(at.X, origin.X + v[0] * cellSize, origin.X + (v[0] + Math.Max(0, v[3])) * cellSize) - at.X,
            y = Math.Clamp(at.Y, origin.Y + v[1] * cellSize, origin.Y + (v[1] + Math.Max(0, v[4])) * cellSize) - at.Y,
            z = Math.Clamp(at.Z, origin.Z + v[2] * cellSize, origin.Z + (v[2] + Math.Max(0, v[5])) * cellSize) - at.Z;
        double metres = Math.Sqrt(x * x + y * y + z * z);
        return !double.IsFinite(metres) ? row
            // the camera is a few metres behind the player
            : metres < 8 ? ShaperLocale.Get("errors.protected.here", row)
            : ShaperLocale.Get("errors.protected.where", row, Math.Round(metres), ShaperLocale.Get("errors.protected.dir." + Server.RequestPipeline.Direction(x, y, z))); // text-keys: errors.protected.dir.*
    }
    private readonly List<KeptRow> keptRows = [];
    public void SetLibraryDirectory(string path)
    {
        lock (gate)
        {
            library = new(path);
            var lib = library;
            incoming.Enqueue(() => LibraryWork(() => lib.Rescan())); // the headers, so the first look at the list is quick; not on the tick
        }
    }
    /// <summary>Uses the same core geometry as the edit and M4's isometric renderer, rather than generic icon artwork.</summary>
    public static byte[] ShapeThumbnail(ShapeChoice choice)
    {
        const int n = 11;
        var cells = new ushort[n * n * n];
        var bounds = new SCellBox(0, 0, 0, n, n, n);
        Generation? generation = choice.Shape is { } shape
            // Across the picture: the viewer looks from the +x, +z corner, and a line towards that corner is a dot.
            ? shape == GenerateKind.Line ? Generation.Line(new(1, 1, 9), new(9, 9, 1), 2)
            // The Wedge low on the east, so its slope faces the picture's viewer (who looks from the +x, +z corner).
            : shape == GenerateKind.Wedge ? Generation.Wedge(new(0, 0, 0, n, 8, n), KilnShaper.Core.Face.East)
            // An Oval lower than it is wide, or it is the Ball's picture.
            : shape == GenerateKind.Ellipsoid ? new(shape, new SCellBox(0, 2, 0, n, 6, n)) : new(shape, bounds)
            : null;
        for (int z = 0; z < n; z++) for (int y = 0; y < n; y++) for (int x = 0; x < n; x++)
        {
            bool round = (x - 5) * (x - 5) + (z - 5) * (z - 5) <= 25;
            bool roundWall = round && (x - 5) * (x - 5) + (z - 5) * (z - 5) >= 16;
            bool filled = generation?.Contains(new SCellPos(x, y, z)) ?? choice.Masonry switch
            {
                MasonryKind.BoxSolid => true,
                MasonryKind.BoxWalls => x == 0 || x == n - 1 || z == 0 || z == n - 1,
                MasonryKind.BoxFloor => y == 0,
                MasonryKind.RoundSolid => round,
                MasonryKind.RoundWalls => roundWall,
                MasonryKind.RoundFloor => round && y == 0,
                _ => false
            };
            // The Hollow ball with its top off: its inside shows, at a tile's size too.
            if (choice.Shape == GenerateKind.HollowSphere && y > 7) filled = false;
            if (filled) cells[(z * n + y) * n + x] = 0xff01;
        }
        return SchematicThumbnails.Render(new(n, n, n), cells, new Dictionary<byte, ThumbnailColor> { [1] = new(170, 185, 165) }).Png;
    }
    private UiImage? Picture(string key, byte[]? png)
    {
        if (png is null || !SafePicture(png)) return null;
        return pictures.Get(key, () => Ui.LoadImage(png));
    }
    public static bool SafePicture(ReadOnlySpan<byte> png)
    {
        ReadOnlySpan<byte> signature = [137, 80, 78, 71, 13, 10, 26, 10];
        return png.Length is >= 33 and <= 524_288 && png[..8].SequenceEqual(signature) &&
            png.Slice(12, 4).SequenceEqual("IHDR"u8) &&
            BinaryPrimitives.ReadUInt32BigEndian(png[16..]) is >= 1 and <= 512 &&
            BinaryPrimitives.ReadUInt32BigEndian(png[20..]) is >= 1 and <= 512;
    }
    /// <summary>The integration's export chooser supplies pack rules and a destination; no implicit writes to the game folder.</summary>
    public event Action<SchematicLibraryEntry>? SchematicExportRequested;
    public void RefreshHistory()
    {
        lock (gate)
        {
            if (started && Environment.CurrentManagedThreadId != clientThread) { incoming.Enqueue(RefreshHistory); return; }
            historyRows.Clear(); historyOffset = 0;
            historyId = session.Send("history", new ShaperArgs().Set("offset", 0).Set("limit", 12));
        }
    }
    public void RefreshKept()
    {
        lock (gate)
        {
            if (started && Environment.CurrentManagedThreadId != clientThread) { incoming.Enqueue(RefreshKept); return; }
            keptRows.Clear(); keptOffset = 0; settingsSaid = ""; releaseProtected = false;
            keptId = session.Send("kept", new ShaperArgs().Set("offset", 0).Set("limit", 12));
        }
    }
    // The area whose release was asked for last, and whether something protected stopped it. The Settings card has no
    // footer: what the server says to a release goes on the card itself.
    private int releaseAsked;
    private bool releaseProtected;

    /// <summary>The kept area whose release something protected stopped, or 0 (tests).</summary>
    internal int ReleaseStopped { get { lock (gate) return releaseProtected ? releaseAsked : 0; } }
    /// <summary>The Settings card's own line (tests).</summary>
    internal string SettingsSaid { get { lock (gate) return settingsSaid; } }

    /// <summary>Previews releasing a kept area. <paramref name="anyway"/>: an admin's second step after something protected
    /// stopped it (the typed command's <c>-p</c>), for this one release.</summary>
    internal bool PreviewRelease(int area, bool anyway = false)
    {
        lock (gate)
        {
            releaseAsked = area; releaseProtected = false; settingsSaid = "";
            return Stage(new("release", Parameters: new Dictionary<string, string> { ["area"] = area.ToString(System.Globalization.CultureInfo.InvariantCulture) },
                IncludeProtected: anyway && session.Grant.Admin));
        }
    }

    private bool AboutRelease(uint id) => id != 0 && State.Draft?.Operation == "release" && (id == applyId || id == State.PreviewId);

    private void ReadReleaseRefusal(ShaperRefusal refusal)
    {
        if (!AboutRelease(refusal.Id)) return;
        releaseProtected = refusal.Code == RefusalCode.Protected;
        settingsSaid = !releaseProtected ? refusal.Text
            // the server tells an admin about the typed command's -p, others that nothing was changed; the card has the button for it
            : (AnywayWords.Protected(refusal.Text), session.Grant.Admin) switch
            {
                ({ } what, true) => ShaperLocale.Get("panel.settings.release_protected_what_admin", what),
                (null, true) => ShaperLocale.Get("panel.settings.release_protected_admin"),
                ({ } what, false) => ShaperLocale.Get("panel.settings.release_protected_what", what),
                (null, false) => ShaperLocale.Get("panel.settings.release_protected", refusal.Text),
            };
    }

    private void ReadReleaseResult(ShaperResult result)
    {
        if (!AboutRelease(result.Id)) return;
        settingsSaid = result.Text;
        if (!result.Ok || result.Id != applyId) return;
        string said = result.Text;
        incoming.Enqueue(() => { RefreshKept(); settingsSaid = said; }); // the released area goes from the list
    }

    private bool ReadPanelResult(ShaperResult result)
    {
        ReadReleaseResult(result);
        if (result.Id == historyId && historyId != 0)
        {
            historyId = 0;
            if (result.Ok && result.Data.GetInt("offset") == historyOffset)
            {
                foreach (var list in new[] { "undo", "redo" })
                    for (int i = 0; i < Math.Clamp(result.Data.GetInt(list), 0, 12); i++)
                        historyRows.Add(new(result.Data.GetLong($"{list}.{i}.id"), result.Data.GetString($"{list}.{i}.label", ShaperLocale.Get("panel.history.edit")), result.Data.GetLong($"{list}.{i}.cells"), list == "redo", result.Data.GetLong($"{list}.{i}.at")));
                History.Replace(historyRows.DistinctBy(x => (x.Id, x.Undone)).Take(Math.Clamp(session.Grant.HistoryEntries, 0, 1024)));
                int next = result.Data.GetInt("next", -1);
                if (result.Data.GetBool("more") && next > historyOffset && next <= 2048)
                {
                    historyOffset = next;
                    historyId = session.Send("history", new ShaperArgs().Set("offset", next).Set("limit", 12));
                }
                else placedPieces.Sync(History.Entries);
            }
            // The list itself says how many there are, and the card says once that a restart empties it.
            if (!result.Ok) Message = result.Text;
            return true;
        }
        if (result.Id == keptId && keptId != 0)
        {
            keptId = 0;
            if (result.Ok && result.Data.GetInt("offset") == keptOffset)
            {
                KeptAreas = result.Data.GetInt("total");
                for (int i = 0; i < Math.Clamp(result.Data.GetInt("count"), 0, 12); i++)
                {
                    int number = result.Data.GetInt($"area.{i}.index");
                    if (number > 0 && keptRows.All(x => x.Index != number)) keptRows.Add(new(number, KeptWords(number, result.Data.GetInt($"area.{i}.chunks"), result.Data.Get($"area.{i}.box"))));
                }
                int next = result.Data.GetInt("next", -1);
                if (result.Data.GetBool("more") && next > keptOffset && next <= 4096)
                {
                    keptOffset = next;
                    keptId = session.Send("kept", new ShaperArgs().Set("offset", next).Set("limit", 12));
                }
            }
            return true; // the card says it in its own words
        }
        return false;
    }
    private bool ReadPanelRefusal(ShaperRefusal refusal)
    {
        ReadReleaseRefusal(refusal);
        if ((refusal.Id != historyId || historyId == 0) && (refusal.Id != keptId || keptId == 0)) return false;
        if (refusal.Id == historyId) historyId = 0;
        if (refusal.Id == keptId) { keptId = 0; settingsSaid = refusal.Text; }
        Message = refusal.Text;
        return true;
    }
    private void DisposePictures() => pictures.Dispose();
}
