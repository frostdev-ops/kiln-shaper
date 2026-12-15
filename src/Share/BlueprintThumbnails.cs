using KilnShaper.Core.Schematics;
using KilnShaper.Core.Texts;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Server;

namespace KilnShaper.Share;

/// <summary>A read-only picture of a caller-owned server copy or an authorised library item. Reuses the PNG already made
/// by SchemOperation.Captured; older files use the same isometric renderer. No clipboard, pull slot or local file changes.</summary>
internal static class BlueprintThumbnails
{
    public static async Task<OperationOutcome> Read(ShaperServices services, OperationContext context, bool library)
    {
        if (!ShareRequestBudget.Take(context, "pictures", 12, 4))
            return OperationOutcome.Refused(RefusalCode.RateLimited, ShaperLocale.In(context.Language, "share.pictures.wait"));
        string name = context.Args.GetString("name");
        byte[]? copy = null;
        if (!library && !services.Schematics.TryGet(context.Caller.Player, name, out copy))
            throw TextErrors.InvalidData(TextRef.Of("share.not_in_copies"), "That blueprint is not in your server copies.");
        var data = await context.OffTick("shaper.blueprint.picture", _ =>
        {
            byte[] bytes;
            if (library)
            {
                if (!services.Library.TryLoad(ShareServerLibrary.PlainName(name), out bytes))
                    throw TextErrors.InvalidData(TextRef.Of("share.not_in_library"), "That blueprint is not in the server library.");
            }
            else bytes = copy!;
            SchematicSiteMetadata? siteMeta = null;
            byte[] kschemBytes = bytes;
            if (SchematicSitePackage.IsPackage(bytes))
                (siteMeta, kschemBytes) = SchematicSitePackage.Read(bytes);
            var header = ShareFiles.Validate(kschemBytes, out bool hasTerrain, 0, siteMeta?.Included);
            byte[] png = SharePersonalFiles.Thumbnail(kschemBytes);
            // A picture is one existing transfer page (16 bounded text fields). A huge imported PNG still gets dimensions
            // and a crisp placeholder, rather than changing the protocol or silently truncating the image.
            var result = png.Length <= ShareTransferPages.PageBytes ? ShareTransferPages.Encode(new(0, png)) : new ShaperArgs();
            return result.Set("sizeX", header.Size.X).Set("sizeY", header.Size.Y).Set("sizeZ", header.Size.Z)
                .Set("props", header.PropCount).Set("bytes", bytes.Length).Set("hasTerrain", hasTerrain);
        });
        return OperationOutcome.Done(ShaperLocale.In(context.Language, "share.pictures.done"), data: data);
    }
}
