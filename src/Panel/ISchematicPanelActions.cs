using KilnShaper.Core.Schematics;

namespace KilnShaper.Panel;

/// <summary>M10's upload/share/gallery/export bridge. Calls come from the render thread; the implementation queues work
/// onto its client/session tick and reports progress in Status. Every server request still uses IShaperSession.
/// Gallery may draw only during DrawGallery and must not retain the per-frame container.</summary>
public interface ISchematicPanelActions
{
    bool Available { get; }
    string Status { get; }
    void Load(SchematicLibraryEntry entry);
    void Share(SchematicLibraryEntry entry);
    void ImportCode(string canonicalCode);
    void Export(SchematicLibraryEntry entry);
    void DrawGallery(PanelTabContainer container);
    /// <summary>The bridge can save the current selection or clipboard to this PC.</summary>
    bool CanSave => false;
    void SaveBlueprint(string name, bool fromSelection) { }
    void SaveBlueprintWithOptions(string name, bool fromSelection, bool includeTerrain, bool includeProps) =>
        SaveBlueprint(name, fromSelection);
    /// <summary>ux-library: saves under <paramref name="name"/>; without <paramref name="replace"/> a Blueprint that already has it is
    /// left alone and nothing is saved. A bridge that can't tell saves as before.</summary>
    void SaveBlueprintAs(string name, bool fromSelection, bool includeTerrain, bool includeProps, bool replace)
    {
        if (includeTerrain && includeProps) SaveBlueprint(name, fromSelection);
        else SaveBlueprintWithOptions(name, fromSelection, includeTerrain, includeProps);
    }
}

/// <summary>M10 registers its client-scoped bridge once and disposes the returned lease on unload. Late registration is
/// supported: the panel's local library is already usable while the gallery feature starts.</summary>
public static class ShaperSchematicActions
{
    private static ISchematicPanelActions? current;
    public static ISchematicPanelActions? Current => Volatile.Read(ref current);
    public static IDisposable Register(ISchematicPanelActions actions)
    {
        ArgumentNullException.ThrowIfNull(actions);
        Interlocked.Exchange(ref current, actions);
        return new Lease(actions);
    }
    private sealed class Lease(ISchematicPanelActions actions) : IDisposable
    {
        public void Dispose() => Interlocked.CompareExchange(ref current, null, actions);
    }
}
