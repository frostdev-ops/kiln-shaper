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
        if (!session.Connected || blueprintPictureId != 0 || now < blueprintPictureNext) return;
        BlueprintCard? card = null;
        if (job?.Id == "blueprints" && State.Open)
            card = blueprints.Selected is { } selected && WantsPicture(selected) ? selected : NextPicture(blueprints.PageItems);
        // the side panel's tiles: the player's server copies have no picture on this PC
        if (card is null && sideState.Show == SideShow.Panel && sideTab == SideTab.Blueprints) card = NextPicture(sideBlueprints);
        if (card is null) return;
        blueprintPicturesAsked.Add(card.Key);
        blueprintPictureKey = card.Key; blueprintPictureAt = now; blueprintPictureNext = now + 350;
        blueprintPictureId = session.Send(card.Source == BlueprintSource.ServerLibrary ? "share.library" : "share.transfer",
            new ShaperArgs().Set("action", "pull").Set("phase", "picture").Set("name", card.ServerName!));
    }

    private bool WantsPicture(BlueprintCard card) => card.ServerName is not null && !blueprintPicturesAsked.Contains(card.Key);
    private BlueprintCard? NextPicture(IReadOnlyList<BlueprintCard> cards)
    {
        for (int i = 0; i < cards.Count; i++) if (WantsPicture(cards[i])) return cards[i];
        return null;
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
            if (blueprints.SetPreview(key, new(result.Data.GetInt("sizeX"), result.Data.GetInt("sizeY"), result.Data.GetInt("sizeZ")),
                props, png is not null && SafePicture(png) ? png : null, hasTerrain) is { } dropped) blueprintPicturesAsked.Remove(dropped);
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
