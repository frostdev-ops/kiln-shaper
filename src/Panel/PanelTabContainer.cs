using Kiln;

namespace KilnShaper.Panel;

/// <summary>The object in ShaperPanelContext.Container, valid only during IShaperPanelTab.Build on the render thread.
/// Draw and Kit are already inside the tab's scrolling child; Area is its content rectangle in screen pixels.
/// A tab draws with UiKit and stages edits through Preview; it never writes the client world. It may keep its own view
/// model, but must not retain this per-frame object or call UiDraw outside Build.</summary>
public sealed record PanelTabContainer(UiDraw Draw, UiKit Kit, UiRect Area, Func<PanelDraft, bool> Preview, Action Drop);
