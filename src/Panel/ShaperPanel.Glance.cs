namespace KilnShaper.Panel;

public sealed partial class ShaperPanel
{
    private bool showTips = true;

    /// <summary>The old look-only glance card is now the central tool strip, clear of game area banners.</summary>
    internal static (float X0, float Y0, float X1) GlanceBounds(float width, float height, float? scale = null)
    {
        var layout = new ShaperUiLayout(width, height, scale ?? Math.Min(width / 1920f, height / 1080f));
        return (layout.Strip.X, layout.Strip.Y, layout.Strip.Right);
    }
}
