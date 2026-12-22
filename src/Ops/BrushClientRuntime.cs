using Kiln;
using KilnShaper.Client;
using KilnShaper.Panel;
using KilnShaper.Protocol;

namespace KilnShaper.Ops;

/// <summary>A <c>//brush</c> the server checked and kept comes back here with the whole setup and which numbered brush it is
/// for: that brush dabs with it from now on and the game's settings file keeps it (s3-brush). It also arms Shaper mode's brush, as
/// before, unless the panel's Start shaping asked (the panel arms its own). This feature never writes the world.</summary>
public sealed class BrushClientRuntime : IShaperClientFeature
{
    private readonly IShaperSession session;
    private bool disposed;

    /// <summary>Constructed by Shaper's client-feature discovery.</summary>
    public BrushClientRuntime(ModContext context, IShaperSession session, Func<bool> modeActive) => this.session = session;

    /// <inheritdoc/>
    public bool TryCommand(string op, ShaperArgs args)
    {
        if (disposed || op != "brush" || !session.Connected || !session.Grant.CanUse || !args.Has(ShaperToolIds.Kind)) return false;
        bool used = false;
        // No number: number 1 (also from a server that keeps only one). A number this version doesn't have changes no brush.
        int number = !args.Has(BrushPreset.NumberKey) ? 1
            : args.TryGetLong(BrushPreset.NumberKey, out long n) && n is >= 1 and <= Tools.ShaperBrushItem.Count ? (int)n : 0;
        if (number > 0 && BrushPreset.Read(args.Items) is { } preset && session is Tools.IShaperBrushHost host)
        {
            host.UseBrush(number, preset);
            used = true;
        }
        if (args.Get(BrushPreset.SetKey) == "1") return used; // the panel's Start shaping armed its own
        var parameters = args.Items.Where(p => !p.Key.StartsWith('#') && p.Key is not ("center" or "at" or BrushPreset.SetKey or BrushPreset.NumberKey))
            .ToDictionary(p => p.Key, p => p.Value);
        string kind = args.Get(ShaperToolIds.Kind)!;
        string tool = BrushPreset.Kinds.Contains(kind)
            ? Client.ShaperToolText.BrushName(kind)
            : char.ToUpperInvariant(kind[0]) + kind[1..];
        string name = ShaperLocale.Get("ops.brush.draft_name", tool);
        return ShaperPanelStaging.TryArmTool(new PanelDraft("brush", session.Temporary,
            unchecked((ulong)Random.Shared.NextInt64()), parameters), name, 10) || used;
    }

    /// <inheritdoc/>
    public void Dispose() => disposed = true;
}
