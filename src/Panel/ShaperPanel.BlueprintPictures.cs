using KilnShaper.Protocol;
using KilnShaper.Share;

namespace KilnShaper.Panel;

public sealed partial class ShaperPanel
{
    private uint blueprintPictureId;
    private string? blueprintPictureKey;
    private long blueprintPictureAt, blueprintPictureNext;
    private readonly HashSet<string> blueprintPicturesAsked = [];

    private void ResetBlueprintPictures()
    {
        blueprintPictureId = 0; blueprintPictureKey = null; blueprintPictureNext = 0;
        blueprintPicturesAsked.Clear(); blueprints.ClearPreviews();
    }

    /// <summary>Selected picture first, then this page, at most one outstanding and fewer than four requests a second.
    /// Requesting a picture never saves a file to the PC or loads/replaces the paste clipboard.</summary>
    private void TickBlueprintPictures()
    {
        long now = Clock();
        if (blueprintPictureId != 0 && now - blueprintPictureAt > 10_000) blueprintPictureId = 0;
        if (!session.Connected || job?.Id != "blueprints" || !State.Open || blueprintPictureId != 0 || now < blueprintPictureNext) return;
        var candidates = blueprints.Selected is { } selected ? new[] { selected }.Concat(blueprints.PageItems) : blueprints.PageItems;
        var card = candidates.FirstOrDefault(c => c.ServerName is not null && !blueprintPicturesAsked.Contains(c.Key));
        if (card is null) return;
        blueprintPicturesAsked.Add(card.Key);
        blueprintPictureKey = card.Key; blueprintPictureAt = now; blueprintPictureNext = now + 350;
        blueprintPictureId = session.Send(card.Source == BlueprintSource.ServerLibrary ? "share.library" : "share.transfer",
            new ShaperArgs().Set("action", "pull").Set("phase", "picture").Set("name", card.ServerName!));
    }

    private bool ReadBlueprintPicture(ShaperResult result)
    {
        if (blueprintPictureId == 0 || result.Id != blueprintPictureId) return false;
        blueprintPictureId = 0;
        if (!result.Ok || blueprintPictureKey is not { } key) return true;
        try
        {
            byte[]? png = result.Data.GetInt("count") > 0 ? ShareTransferPages.Decode(result.Data).Bytes : null;
            int? props = result.Data.Has("props") ? Math.Max(0, result.Data.GetInt("props")) : null;
            bool? hasTerrain = result.Data.Has("hasTerrain") ? result.Data.GetBool("hasTerrain") : null;
            blueprints.SetPreview(key, new(result.Data.GetInt("sizeX"), result.Data.GetInt("sizeY"), result.Data.GetInt("sizeZ")),
                props, png is not null && SafePicture(png) ? png : null, hasTerrain);
        }
        catch (Exception e) when (e is InvalidDataException or ArgumentException) { } // old or damaged replies keep the placeholder
        return true;
    }

    private bool ReadBlueprintPictureRefusal(ShaperRefusal result)
    {
        if (blueprintPictureId == 0 || result.Id != blueprintPictureId) return false;
        blueprintPictureId = 0;
        return true; // an older server may not support pictures; all the blueprint actions still work
    }
}
