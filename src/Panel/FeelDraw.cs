using Kiln;
using KilnShaper.Client;

namespace KilnShaper.Panel;

/// <summary>A hand-drawn tile's drawn rectangle this frame (lifted on hover, inset on press) and its state, for the
/// content drawn in it and for <see cref="FeelDraw.TileFront"/>. The hit rectangle never moves: only the drawing does.
/// <paramref name="Unit"/>: the pixels per unit its lift, edges, bar, badge and lock were drawn at (0: the kit's).</summary>
internal readonly record struct FeelTile(bool Clicked, UiItem Item, float X0, float Y0, float X1, float Y1, bool Cream,
    FeelState State, bool Disabled, long Now, float Unit = 0)
{
    public float Width => X1 - X0;
    public float Height => Y1 - Y0;
}

/// <summary>Animated controls over Kiln's UiKit: tiles with hover lift, press inset, click ripples, a gold selected look
/// with a check badge and a lock on unavailable ones; item slots that pop when picked; click flashes and a sliding gold
/// underline for Kiln's own buttons; a value pulse for numbers; the ready glow. Every look is from <see cref="FeelLook"/>
/// and every state from <see cref="PanelFeel.Ui"/>. Draws only on the current window's layer; input is Kiln's, unchanged.
/// Render thread, inside a draw callback.</summary>
internal static class FeelDraw
{
    // ---- tiles (UiKit.Tile's place) ----

    /// <summary>A clickable tile: <see cref="UiKit.Hit"/> over (x0, y0)-(x1, y1), then its animated ground (shadow, fill,
    /// edge). Draw the content inside the answer's rectangle, then <see cref="TileFront"/>. <paramref name="unit"/>: pixels per
    /// unit for its lift, shadow and edges (0: the kit's <see cref="UiKit.Scale"/>; the side panel passes the game look's,
    /// which its layout and text are in).</summary>
    public static FeelTile Tile(UiKit k, string id, float x0, float y0, float x1, float y1, bool selected, bool disabled = false, long now = 0,
        float unit = 0)
    {
        if (now <= 0) now = PanelFeel.Now;
        var ui = k.Draw;
        var (clicked, item) = k.Hit(id, x0, y0, x1, y1);
        var (px, py) = ClickPoint(ui, x0, y0, x1, y1);
        var s = PanelFeel.Ui.Track(id, now, item.Hovered, item.Hovered && item.Active, selected, disabled, clicked, px, py);
        float h = s.Hover.At(now), p = s.Press.At(now), sel = Math.Clamp(s.Selected.At(now), 0, 1);
        float inset = s.Inset(now) * Math.Min(x1 - x0, y1 - y0), lift = U(k, unit, s.Lift(now));
        float dx0 = x0 + inset, dy0 = y0 + inset - lift, dx1 = x1 - inset, dy1 = y1 - inset - lift;
        bool cream = item.Focused && k.NavVisible;
        if (h > .01f && lift > .01f)
        {
            float drop = U(k, unit, FeelLook.ShadowUnits) * h;
            ui.DrawRect(UiLayer.Window, dx0 + U(k, unit, 1), dy0 + drop, dx1 + U(k, unit, 1), dy1 + drop, FeelLook.Fade(FeelLook.Shadow, FeelLook.ShadowAlpha * .5f * h));
            ui.DrawRect(UiLayer.Window, dx0, dy0 + drop * .5f, dx1, dy1 + drop * .5f, FeelLook.Fade(FeelLook.Shadow, FeelLook.ShadowAlpha * h));
        }
        var fill = FeelLook.Mix(k.TokenColor(UiToken.Panel), k.TokenColor(UiToken.Hover), h);
        fill = FeelLook.Mix(fill, k.TokenColor(UiToken.Selected), sel);
        if (cream) fill = k.TokenColor(UiToken.FocusFill);
        fill = FeelLook.Darken(fill, FeelLook.PressDarken * p);
        ui.DrawRect(UiLayer.Window, dx0, dy0, dx1, dy1, fill);
        var edge = FeelLook.Mix(k.TokenColor(UiToken.Edge), FeelLook.Gold, FeelLook.HoverEdgeGold * h * (1 - s.Disabled.At(now)));
        ui.DrawRect(UiLayer.Window, dx0, dy0, dx1, dy1, edge, 0, Math.Max(1, U(k, unit, 1)));
        return new(clicked, item, dx0, dy0, dx1, dy1, cream, s, disabled, now, unit);
    }

    /// <summary>The tile's front, after its content: the click ripple (warm on an unavailable tile), the selected gold
    /// outline, bar and check badge (<paramref name="badge"/>: false for a tab or a switch, whose words sit where the badge
    /// would), the unavailable veil and lock, and Kiln's focus ring.</summary>
    public static void TileFront(UiKit k, in FeelTile t, bool badge = true)
    {
        var ui = k.Draw;
        var s = t.State;
        Ripple(ui, t.X0, t.Y0, t.X1, t.Y1, s, t.Now, t.Disabled ? FeelLook.Warm : FeelLook.Cream);
        float bar = s.Bar(t.Now);
        if (bar > .01f) Selected(k, t.X0, t.Y0, t.X1, t.Y1, bar, bar: true, badge, t.Unit);
        float d = s.Disabled.At(t.Now);
        if (d > .01f)
        {
            ui.DrawRect(UiLayer.Window, t.X0, t.Y0, t.X1, t.Y1, FeelLook.Fade(k.TokenColor(UiToken.Panel), FeelLook.DisabledVeil * d));
            float size = U(k, t.Unit, FeelLook.LockUnits);
            Lock(ui, t.X1 - U(k, t.Unit, 4) - size, t.Y0 + U(k, t.Unit, 4), size, FeelLook.Fade(FeelLook.Muted, d));
        }
        if (t.Item.Focused) k.Focus(t.X0, t.Y0, t.X1, t.Y1);
    }

    /// <summary>The selected look over (x0, y0)-(x1, y1) at <paramref name="strength"/> (it overshoots a little as it
    /// grows in): a gold outline, a gold bar growing from the middle of the left edge (<paramref name="bar"/>) and a check
    /// badge in the top right corner (<paramref name="badge"/>; where: <see cref="BadgeRect"/>). <paramref name="unit"/>: as
    /// <see cref="Tile"/>'s.</summary>
    public static void Selected(UiKit k, float x0, float y0, float x1, float y1, float strength, bool bar, bool badge = true, float unit = 0)
    {
        var ui = k.Draw;
        float a = Math.Clamp(strength, 0, 1);
        ui.DrawRect(UiLayer.Window, x0, y0, x1, y1, FeelLook.Fade(FeelLook.Gold, a), 0, Math.Max(1, U(k, unit, FeelLook.SelectedEdgeUnits)));
        if (bar)
        {
            float half = (y1 - y0) / 2 * Math.Clamp(strength, 0, 1), cy = (y0 + y1) / 2;
            ui.DrawRect(UiLayer.Window, x0, cy - half, x0 + U(k, unit, FeelLook.BarUnits), cy + half, FeelLook.Fade(FeelLook.Gold, a));
        }
        if (!badge) return;
        float u = unit > 0 ? unit : k.Scale;
        float size = FeelLook.BadgeUnits * u * Math.Clamp(strength, 0, BadgeOvershoot);
        if (size < 2) return;
        float bx = x1 - BadgeInsetUnits * u - FeelLook.BadgeUnits * u / 2, by = y0 + BadgeInsetUnits * u + FeelLook.BadgeUnits * u / 2;
        Disc(ui, bx, by, size / 2, FeelLook.Fade(FeelLook.Gold, a));
        Check(ui, bx, by, size * .62f, Math.Max(1, size * .14f), FeelLook.Fade(FeelLook.DarkInk, a));
    }

    // ---- item slots (UiKit.ItemSlot's place) ----

    /// <summary>A game item slot with Kiln's own hover and pressed looks, plus a pop when it is clicked or becomes selected,
    /// a click ripple and (selected, unless <paramref name="badge"/> is false) a check badge. <paramref name="enter"/> (0–1)
    /// scales it in (the picker's opening).</summary>
    public static (bool Clicked, UiItem Item) Slot(UiKit k, string id, float x0, float y0, float x1, float y1, UiImage? icon,
        bool selected, bool disabled = false, Color? rarity = null, string? corner = null, long now = 0, float enter = 1, bool badge = true,
        float unit = 0)
    {
        if (now <= 0) now = PanelFeel.Now;
        var ui = k.Draw;
        var (clicked, item) = k.Hit(id, x0, y0, x1, y1);
        var (px, py) = ClickPoint(ui, x0, y0, x1, y1);
        var s = PanelFeel.Ui.Track(id, now, item.Hovered, item.Hovered && item.Active, selected, disabled, clicked, px, py);
        if (clicked) s.PickAt = Math.Max(1, now);
        float scale = s.Pop(now) * Math.Clamp(enter, 0, 1.2f);
        var (sx0, sy0, sx1, sy1) = Scaled(x0, y0, x1, y1, scale);
        if (scale > .05f) k.ItemSlot(sx0, sy0, sx1, sy1, icon, selected, item, rarity, corner, disabled);
        Ripple(ui, sx0, sy0, sx1, sy1, s, now, disabled ? FeelLook.Warm : FeelLook.Cream);
        float bar = s.Bar(now);
        float u = unit > 0 ? unit : k.Scale;
        if (badge && selected && bar > .01f && x1 - x0 >= 36 * u)
        {
            float size = FeelLook.BadgeUnits * u * Math.Clamp(bar, 0, BadgeOvershoot) * Math.Min(1, scale);
            float bx = sx1 - BadgeInsetUnits * u - FeelLook.BadgeUnits * u / 2, by = sy0 + BadgeInsetUnits * u + FeelLook.BadgeUnits * u / 2;
            Disc(ui, bx, by, size / 2, FeelLook.Gold);
            Check(ui, bx, by, size * .62f, Math.Max(1, size * .14f), FeelLook.DarkInk);
        }
        return (clicked, item);
    }

    // ---- Kiln's own buttons ----

    /// <summary>After a Kiln button (<see cref="UiDraw.LastItem"/>): a ripple and an edge flash from where it was clicked,
    /// and for a <paramref name="selected"/> one the gold underline of its choice group (<see cref="PanelFeel.GroupOf"/>),
    /// which slides from the last choice.</summary>
    public static void AfterButton(UiDraw ui, string label, bool clicked, bool selected, bool disabled, long now = 0)
    {
        if (now <= 0) now = PanelFeel.Now;
        var it = ui.LastItem;
        if (!it.Visible || it.Width <= 0) return;
        var (px, py) = ClickPoint(ui, it.MinX, it.MinY, it.MaxX, it.MaxY);
        var s = PanelFeel.Ui.Track(label, now, it.Hovered, it.Hovered && it.Active, selected, disabled, clicked, px, py);
        Ripple(ui, it.MinX, it.MinY, it.MaxX, it.MaxY, s, now, FeelLook.Cream);
        float flash = ShaperUiMotion.Pulse(now, s.ClickAt, FeelLook.RippleMs);
        if (flash > .01f) ui.DrawRect(UiLayer.Window, it.MinX, it.MinY, it.MaxX, it.MaxY, FeelLook.Fade(FeelLook.Gold, .8f * flash), 0, Math.Max(1, 2 * ui.Scale));
        if (selected) Underline(ui, PanelFeel.Ui.GroupFor(label), label, s.SelectedAt == now, it, now);
    }

    /// <summary>The choice group's gold underline under <paramref name="chosen"/> (<paramref name="label"/>), sliding from the
    /// group's last choice when it was <paramref name="justSelected"/>. Kept in the window's content coordinates, so it never
    /// lags a scroll or a moved window.</summary>
    public static void Underline(UiDraw ui, string group, string label, bool justSelected, in UiItem chosen, long now)
    {
        var c = ui.Cursor;
        float ox = c.WindowX, oy = c.WindowY - c.ScrollY, s = ui.Scale;
        var (x0, x1, y) = PanelFeel.Ui.Underline(group, label, justSelected, chosen.MinX - ox, chosen.MaxX - ox, chosen.MaxY - oy, now);
        float top = y + oy + FeelLook.UnderlineGapUnits * s;
        ui.DrawRect(UiLayer.Window, x0 + ox + 2 * s, top, x1 + ox - 2 * s, top + Math.Max(1, FeelLook.UnderlineUnits * s), FeelLook.Gold);
    }

    /// <summary>A number's value pulse over its slider (<paramref name="slider"/>, whose label is <paramref name="id"/>),
    /// <paramref name="changed"/> this frame or lately.</summary>
    public static void ValuePulse(UiDraw ui, string id, in UiItem slider, bool changed, long now = 0)
    {
        if (now <= 0) now = PanelFeel.Now;
        var s = PanelFeel.Ui.Get(id, now);
        if (changed) s.ChangedAt = Math.Max(1, now);
        float p = s.ValuePulse(now);
        if (p <= .01f || !slider.Visible) return;
        ui.DrawRect(UiLayer.Window, slider.MinX, slider.MinY, slider.MaxX, slider.MaxY, FeelLook.Fade(FeelLook.Gold, .16f * p));
        ui.DrawRect(UiLayer.Window, slider.MinX, slider.MinY, slider.MaxX, slider.MaxY, FeelLook.Fade(FeelLook.Gold, p), 0, Math.Max(1, 2 * ui.Scale * p));
    }

    /// <summary>A soft glow of rings around (x0, y0)-(x1, y1), <paramref name="strength"/> 0–1 (the ready button's breath).</summary>
    public static void Glow(UiDraw ui, float x0, float y0, float x1, float y1, float strength, Color color)
    {
        if (strength <= .01f) return;
        float s = ui.Scale;
        for (int i = 1; i <= 3; i++)
        {
            float r = FeelLook.GlowUnits * s * i / 3;
            ui.DrawRect(UiLayer.Window, x0 - r, y0 - r, x1 + r, y1 + r, FeelLook.Fade(color, FeelLook.GlowAlpha * strength * (1 - (i - 1) / 3f)), r, Math.Max(1, 1.5f * s));
        }
    }

    // ---- shapes ----

    /// <summary>A click's ripple: a cream square growing from the click point, cut to the control, fading out.</summary>
    public static void Ripple(UiDraw ui, float x0, float y0, float x1, float y1, FeelState s, long now, Color color)
    {
        var (grow, alpha) = s.Ripple(now);
        if (alpha <= .005f) return;
        float w = x1 - x0, h = y1 - y0, cx = x0 + s.ClickX * w, cy = y0 + s.ClickY * h, r = grow * Math.Max(w, h);
        ui.DrawRect(UiLayer.Window, Math.Max(x0, cx - r), Math.Max(y0, cy - r), Math.Min(x1, cx + r), Math.Min(y1, cy + r), FeelLook.Fade(color, alpha));
        ui.DrawRect(UiLayer.Window, x0, y0, x1, y1, FeelLook.Fade(color, alpha * 1.6f), 0, Math.Max(1, ui.Scale));
    }

    /// <summary>A filled circle (a fully rounded square).</summary>
    public static void Disc(UiDraw ui, float cx, float cy, float r, Color color)
    {
        if (r <= .25f) return;
        ui.DrawRect(UiLayer.Window, cx - r, cy - r, cx + r, cy + r, color, r);
    }

    /// <summary>A round-ended stroke from (x0, y0) to (x1, y1), <paramref name="width"/> pixels wide, made of discs.</summary>
    public static void Stroke(UiDraw ui, float x0, float y0, float x1, float y1, float width, Color color)
    {
        float len = MathF.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0));
        int steps = Math.Clamp((int)MathF.Ceiling(len / Math.Max(.5f, width * .5f)), 1, 24);
        for (int i = 0; i <= steps; i++)
        {
            float t = (float)i / steps;
            Disc(ui, x0 + (x1 - x0) * t, y0 + (y1 - y0) * t, width / 2, color);
        }
    }

    /// <summary>A check mark <paramref name="size"/> pixels across, centred on (cx, cy).</summary>
    public static void Check(UiDraw ui, float cx, float cy, float size, float width, Color color)
    {
        float u = size / 2;
        Stroke(ui, cx - u * .8f, cy, cx - u * .2f, cy + u * .6f, width, color);
        Stroke(ui, cx - u * .2f, cy + u * .6f, cx + u * .85f, cy - u * .6f, width, color);
    }

    /// <summary>A cross <paramref name="size"/> pixels across, centred on (cx, cy).</summary>
    public static void Cross(UiDraw ui, float cx, float cy, float size, float width, Color color)
    {
        float u = size / 2 * .7f;
        Stroke(ui, cx - u, cy - u, cx + u, cy + u, width, color);
        Stroke(ui, cx + u, cy - u, cx - u, cy + u, width, color);
    }

    /// <summary>A padlock <paramref name="size"/> pixels tall with its top left at (x, y).</summary>
    public static void Lock(UiDraw ui, float x, float y, float size, Color color)
    {
        float w = size * .78f, bodyTop = y + size * .42f, line = Math.Max(1, size * .14f);
        ui.DrawRect(UiLayer.Window, x + w * .2f, y, x + w * .8f, bodyTop + size * .25f, color, w * .3f, line);
        ui.DrawRect(UiLayer.Window, x, bodyTop, x + w, y + size, color, size * .1f);
    }

    /// <summary>The building spinner: <paramref name="dots"/> dots on a circle of radius <paramref name="r"/>, the lit one
    /// going round once every <see cref="FeelLook.SpinMs"/>.</summary>
    public static void Spinner(UiDraw ui, float cx, float cy, float r, long now, Color color, int dots = 8)
    {
        float head = (float)(now % FeelLook.SpinMs) / FeelLook.SpinMs * dots;
        for (int i = 0; i < dots; i++)
        {
            float behind = (head - i + dots) % dots;
            float a = MathF.Max(.18f, 1 - behind / dots * 1.4f);
            float angle = i / (float)dots * MathF.Tau - MathF.PI / 2;
            Disc(ui, cx + MathF.Cos(angle) * r, cy + MathF.Sin(angle) * r, Math.Max(1, r * .28f), FeelLook.Fade(color, a));
        }
    }

    // ---- helpers ----

    /// <summary>The check badge's gap from the tile's top right corner, in units.</summary>
    public const float BadgeInsetUnits = 3;
    /// <summary>How far past its size the badge grows as it pops in (<see cref="Selected"/>'s overshoot).</summary>
    public const float BadgeOvershoot = 1.25f;

    /// <summary>The most a selected tile's check badge covers of (x0, y0)-(x1, y1) at <paramref name="unit"/> pixels per unit,
    /// overshoot included (for a layout that keeps words and icons clear of it).</summary>
    public static (float X0, float Y0, float X1, float Y1) BadgeRect(float x1, float y0, float unit)
    {
        float r = FeelLook.BadgeUnits * unit * BadgeOvershoot / 2, cx = x1 - BadgeInsetUnits * unit - FeelLook.BadgeUnits * unit / 2,
            cy = y0 + BadgeInsetUnits * unit + FeelLook.BadgeUnits * unit / 2;
        return (cx - r, cy - r, cx + r, cy + r);
    }

    private static float U(UiKit k, float unit, float units) => units * (unit > 0 ? unit : k.Scale);

    /// <summary>Where the pointer is in (x0, y0)-(x1, y1), as shares of its size (the middle when it is elsewhere: a key or
    /// controller press).</summary>
    public static (float X, float Y) ClickPoint(UiDraw ui, float x0, float y0, float x1, float y1)
    {
        if (ui.Pointer is not { } p || p.X < x0 || p.X > x1 || p.Y < y0 || p.Y > y1) return (.5f, .5f);
        return ((p.X - x0) / Math.Max(1, x1 - x0), (p.Y - y0) / Math.Max(1, y1 - y0));
    }

    /// <summary>Whether the pointer is over (x0, y0)-(x1, y1) (Kiln reports no hover for a disabled button).</summary>
    public static bool PointerIn(UiDraw ui, float x0, float y0, float x1, float y1) =>
        ui.Pointer is { } p && p.X >= x0 && p.X <= x1 && p.Y >= y0 && p.Y <= y1;

    /// <summary>(x0, y0)-(x1, y1) scaled by <paramref name="scale"/> about its centre.</summary>
    public static (float X0, float Y0, float X1, float Y1) Scaled(float x0, float y0, float x1, float y1, float scale)
    {
        if (Math.Abs(scale - 1) < .001f) return (x0, y0, x1, y1);
        float cx = (x0 + x1) / 2, cy = (y0 + y1) / 2, hw = (x1 - x0) / 2 * scale, hh = (y1 - y0) / 2 * scale;
        return (cx - hw, cy - hh, cx + hw, cy + hh);
    }
}
