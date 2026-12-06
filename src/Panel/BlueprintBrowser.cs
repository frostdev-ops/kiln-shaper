using KilnShaper.Core.Schematics;
using KilnShaper.Protocol;
using KilnShaper.Share;

namespace KilnShaper.Panel;

public enum BlueprintSource { ThisPc, ServerCopy, ServerLibrary, Gallery }
public enum BlueprintTab { All, Mine, ThisServer, Gallery }
public enum BlueprintAction { Place, Share, DataPack, SaveToPc, AddToServerLibrary, Remove, CopyCode }

/// <summary>A row of the server library (share.library list) or of your server copies (share.transfer pull list).</summary>
public sealed record BlueprintServerRow(string Name, string Author, long Bytes, long SavedMs);

/// <summary>One card of the Blueprints view, whatever its source.</summary>
public sealed record BlueprintCard(string Key, BlueprintSource Source, string Name, string Author, string Size, string Props,
    IReadOnlyList<string> Tags, long Newest)
{
    public SchematicLibraryEntry? Local { get; init; }
    public string? Code { get; init; }
    public string? ServerName { get; init; }
    public byte[]? ThumbnailPng { get; init; }
    public string PictureKey { get; init; } = "";
    public string Badge => Source switch
    {
        BlueprintSource.ThisPc => ShaperLocale.Get("panel.blueprints.source.pc"),
        BlueprintSource.ServerCopy => ShaperLocale.Get("panel.blueprints.source.server_copy"),
        BlueprintSource.ServerLibrary => ShaperLocale.Get("panel.blueprints.source.server_library"),
        _ => ShaperLocale.Get("panel.blueprints.source.crucible"),
    };
}

/// <summary>Blueprints (the old "Schematics" tab and the gallery's four-way picker): one list with All · Mine · This server ·
/// Gallery tabs and one search. Mine is this PC's library plus your copies kept on the server; This server is the
/// server library (M10b); Gallery is the online gallery (M9), which answers the search itself. Client data only.</summary>
public sealed class BlueprintBrowser
{
    public const int PageSize = 6, MaxSearch = 100;
    private IReadOnlyList<BlueprintCard> local = [], copies = [], library = [], gallery = [];
    private int page;
    private string? selected;
    private readonly Dictionary<string, (SchematicSize Size, int Props, byte[]? Png, string Key)> previews = [];

    public void ClearPreviews() => previews.Clear();
    public void SetPreview(string key, SchematicSize size, int props, byte[]? png)
    {
        if (size.X <= 0 || size.Y <= 0 || size.Z <= 0 || (long)size.X * size.Y > long.MaxValue / 2 / size.Z)
            throw new ArgumentException("Invalid blueprint dimensions.");
        if (previews.Count >= 192) previews.Clear();
        previews[key] = (size, props, png, png is null ? "" : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(png)));
    }
    private BlueprintCard WithPreview(BlueprintCard card) => previews.TryGetValue(card.Key, out var p)
        ? card with { Size = SizeText(p.Size), Props = PropsText(p.Props), ThumbnailPng = p.Png, PictureKey = p.Key }
        : card;
    public BlueprintTab Tab { get; set; }
    public string Search { get; private set; } = "";

    /// <summary>True when the term changed (trimmed, at most <see cref="MaxSearch"/> characters).</summary>
    public bool SetSearch(string text)
    {
        var term = (text ?? "").Trim();
        if (term.Length > MaxSearch) term = term[..MaxSearch];
        if (term == Search) return false;
        Search = term; page = 0;
        return true;
    }

    public void SetLocal(IEnumerable<SchematicLibraryEntry> entries) => local = entries.Select(e => new BlueprintCard("pc:" + e.Path, BlueprintSource.ThisPc,
        e.Name, e.Author, SizeText(e.Size), PropsText(e.PropCount), e.Tags, e.ModifiedUtc.Ticks) { Local = e, ThumbnailPng = e.ThumbnailPng }).OrderByDescending(c => c.Newest).ToArray();

    public void SetServer(bool serverLibrary, IEnumerable<BlueprintServerRow> rows)
    {
        var source = serverLibrary ? BlueprintSource.ServerLibrary : BlueprintSource.ServerCopy;
        var cards = rows.Select(r => new BlueprintCard((serverLibrary ? "lib:" : "copy:") + r.Name, source, r.Name.Replace('_', ' '), r.Author,
            ShaperLocale.Get("panel.blueprints.size_unknown"), "", [], r.SavedMs) { ServerName = r.Name }).OrderByDescending(c => c.Newest).ToArray();
        if (serverLibrary) library = cards; else copies = cards;
    }

    public void SetGallery(IEnumerable<ShareGalleryEntry> entries) => gallery = entries.Select(e => new BlueprintCard("code:" + e.Code, BlueprintSource.Gallery,
        e.Name, e.Author, SizeText(e.Size), PropsText(e.PropCount), e.Tags, 0) { Code = e.Code }).ToArray();

    public static string SizeText(SchematicSize size) => ShaperLocale.Get("panel.blueprints.size", size.X, size.Y, size.Z);
    private static string PropsText(int props) => props switch { <= 0 => ShaperLocale.Get("panel.blueprints.props_none"), 1 => ShaperLocale.Get("panel.blueprints.props_one"), _ => ShaperLocale.Get("panel.blueprints.props", props) };

    private bool Matches(BlueprintCard c) => Search.Length == 0 || c.Source == BlueprintSource.Gallery ||
        c.Name.Contains(Search, StringComparison.CurrentCultureIgnoreCase) || c.Author.Contains(Search, StringComparison.CurrentCultureIgnoreCase) ||
        c.Tags.Any(t => t.Contains(Search, StringComparison.CurrentCultureIgnoreCase));

    private IEnumerable<BlueprintCard> Of(BlueprintTab tab) => tab switch
    {
        BlueprintTab.Mine => local.Concat(copies),
        BlueprintTab.ThisServer => library,
        BlueprintTab.Gallery => gallery,
        _ => local.Concat(copies).Concat(library).Concat(gallery),
    };

    public IReadOnlyList<BlueprintCard> Items => Of(Tab).Where(Matches).Select(WithPreview).ToArray();
    public int Count(BlueprintTab tab) => Of(tab).Count(Matches);
    public int PageCount => Math.Max(1, (Items.Count + PageSize - 1) / PageSize);
    public int Page { get => Math.Clamp(page, 0, PageCount - 1); set => page = Math.Clamp(value, 0, PageCount - 1); }
    public IReadOnlyList<BlueprintCard> PageItems => Items.Skip(Page * PageSize).Take(PageSize).ToArray();
    public BlueprintCard? Selected => selected is null ? null : Items.FirstOrDefault(c => c.Key == selected);
    public void Select(string? key) => selected = key;

    /// <summary>The detail pane's buttons: Place it first, then what the source allows (UX.md §8).</summary>
    public static IReadOnlyList<BlueprintAction> Actions(BlueprintCard card, ShaperGrant grant) => card.Source switch
    {
        BlueprintSource.ThisPc => grant.Share ? [BlueprintAction.Place, BlueprintAction.Share, BlueprintAction.DataPack] : [BlueprintAction.Place, BlueprintAction.DataPack],
        BlueprintSource.ServerCopy => [BlueprintAction.Place, BlueprintAction.SaveToPc, BlueprintAction.AddToServerLibrary],
        BlueprintSource.ServerLibrary => grant.Admin ? [BlueprintAction.Place, BlueprintAction.SaveToPc, BlueprintAction.Remove] : [BlueprintAction.Place, BlueprintAction.SaveToPc],
        _ => [BlueprintAction.Place, BlueprintAction.SaveToPc, BlueprintAction.CopyCode],
    };

    public static string Label(BlueprintAction action) => action switch
    {
        BlueprintAction.Place => ShaperLocale.Get("panel.blueprints.actions.place"),
        BlueprintAction.Share => ShaperLocale.Get("panel.blueprints.actions.share"),
        BlueprintAction.DataPack => ShaperLocale.Get("panel.blueprints.actions.data_pack"),
        BlueprintAction.SaveToPc => ShaperLocale.Get("panel.blueprints.actions.save_to_pc"),
        BlueprintAction.AddToServerLibrary => ShaperLocale.Get("panel.blueprints.actions.add_to_library"),
        BlueprintAction.Remove => ShaperLocale.Get("panel.blueprints.actions.remove"),
        _ => ShaperLocale.Get("panel.blueprints.actions.copy_code"),
    };
}
