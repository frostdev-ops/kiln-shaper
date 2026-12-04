using KilnShaper.Core.Schematics;
using KilnShaper.Panel;
using Xunit;
namespace KilnShaper.Tests;
public sealed class PanelSchematicBridgeTests
{
    private sealed class Bridge : ISchematicPanelActions
    {
        public bool Available => true;
        public string Status => "Ready";
        public void Load(SchematicLibraryEntry e) { }
        public void Share(SchematicLibraryEntry e) { }
        public void ImportCode(string code) { }
        public void Export(SchematicLibraryEntry e) { }
        public void DrawGallery(PanelTabContainer c) { }
    }
    [Fact] public void Late_gallery_bridge_registration_is_scoped_and_old_dispose_does_not_remove_new_provider()
    {
        var first = new Bridge(); var second = new Bridge();
        using var a = ShaperSchematicActions.Register(first); Assert.Same(first, ShaperSchematicActions.Current);
        using var b = ShaperSchematicActions.Register(second); a.Dispose(); Assert.Same(second, ShaperSchematicActions.Current);
        b.Dispose(); Assert.Null(ShaperSchematicActions.Current);
    }
}
