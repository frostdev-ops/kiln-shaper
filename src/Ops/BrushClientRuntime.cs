using Kiln;
using KilnShaper.Client;
using KilnShaper.Panel;
using KilnShaper.Protocol;

namespace KilnShaper.Ops;

/// <summary>The validated brush command arms the panel's existing preview-first tool, shared by the wand and mode.
/// This feature never writes the world and leaves point targeting, frozen seeds and repeats to the panel.</summary>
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
        var parameters = args.Items.Where(p => !p.Key.StartsWith('#') && p.Key is not ("center" or "at"))
            .ToDictionary(p => p.Key, p => p.Value);
        string kind = args.Get(ShaperToolIds.Kind)!;
        string name = "Brush: " + char.ToUpperInvariant(kind[0]) + kind[1..];
        return ShaperPanelStaging.TryArmTool(new PanelDraft("brush", session.Temporary,
            unchecked((ulong)Random.Shared.NextInt64()), parameters), name, 10);
    }

    /// <inheritdoc/>
    public void Dispose() => disposed = true;
}
