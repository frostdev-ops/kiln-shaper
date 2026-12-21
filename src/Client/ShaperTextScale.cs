using Kiln;

namespace KilnShaper.Client;

/// <summary>Kiln's <b>Text size</b> (Settings &gt; Kiln: 80 %, 100 %, 120 % or 140 %) for the text Shaper draws itself: the tool
/// ring, the badge, the toast, the hint row, the tool strip and the panels' explicit sizes. Kiln's own menus follow the same
/// rule (Kiln 0.2.0-dev.33.7): every type size is its size times the Text size, while rows and boxes that hold text grow
/// by <see cref="Grow"/> (Kiln's <c>UiKit.TextGrow</c>: never smaller than 100 %). Kiln applies it to a style's own size,
/// to ImGui text and to its widgets, but draws an explicit <c>UiKit.Text</c> size and every <c>RenderDraw.Text</c> as given,
/// so Shaper multiplies those itself (as Kiln's Creative menu does).
/// <para>1.6.1: Shaper's own <b>Text size</b> (Shaper's Settings card, <see cref="ShaperClientSettings.TextSize"/>) overrides
/// Kiln's for Shaper only: "Same as Kiln" (0, the default) reads Kiln's, 80 % to 140 % replace it. Every reader goes through
/// <see cref="Current"/> or the kit helpers here, so the ring's caches (keyed on <see cref="Current"/>) follow a change at once.</para></summary>
public static class ShaperTextScale
{
    /// <summary>The setting's smallest and largest steps.</summary>
    public const float Min = .8f, Max = 1.4f;

    /// <summary>The steps of Shaper's own setting, in percent: 0 is "Same as Kiln".</summary>
    public static IReadOnlyList<int> Steps { get; } = [0, 80, 100, 120, 140];

    private static Func<int>? setting;
    private static int chosen = -1;

    /// <summary>Where Shaper's own setting is read from (the client settings file's <see cref="ShaperClientSettings.TextSize"/>);
    /// null: none (a server, the host tests), so Kiln's Text size applies.</summary>
    public static void Use(Func<int>? source)
    {
        setting = source;
        chosen = -1;
    }

    /// <summary>Stops reading <paramref name="source"/> (its client is going away), unless another source replaced it.</summary>
    public static void Forget(Func<int> source)
    {
        if (ReferenceEquals(setting, source)) Use(null);
    }

    /// <summary>The settings file's key for <see cref="ShaperClientSettings.TextSize"/>.</summary>
    public const string SettingKey = "textSize";

    /// <summary>Saves Shaper's own Text size (<paramref name="percent"/>, 0 for "Same as Kiln") in the client settings file. Tick
    /// thread only (<c>ConfigFile.TrySet</c>).</summary>
    public static bool Save(ConfigFile? config, int percent, out string error)
    {
        if (config is null)
        {
            error = ShaperLocale.Get("panel.settings.file_not_loaded");
            return false;
        }
        return config.TrySet(SettingKey, Percent(percent), out error);
    }

    /// <summary>The player picked <paramref name="percent"/> on the Settings card: it applies now, before the settings file has it
    /// (the write waits for Kiln's tick thread), and gives way to the file once the file says the same.</summary>
    public static void Choose(int percent) => Volatile.Write(ref chosen, Percent(percent));

    /// <summary>Shaper's own Text size in percent (80, 100, 120 or 140), or 0 for "Same as Kiln".</summary>
    public static int OwnPercent
    {
        get
        {
            int saved = setting is { } read ? Percent(read()) : 0;
            int pick = Volatile.Read(ref chosen);
            if (pick < 0) return saved;
            // Read on the render thread and the panel's input thread: let go only of this pick, never of a newer one made meanwhile.
            if (pick == saved && setting is not null) Interlocked.CompareExchange(ref chosen, -1, pick);
            return pick;
        }
    }

    /// <summary>A saved value made one of <see cref="Steps"/>: 0 (or anything not above 0) is "Same as Kiln"; any other value
    /// snaps to the nearest 20 % step between 80 % and 140 %.</summary>
    public static int Percent(int value) => value <= 0 ? 0 : Math.Clamp((int)MathF.Round(value / 20f, MidpointRounding.AwayFromZero) * 20, 80, 140);

    /// <summary>Kiln's own Text size now (<c>UiGameLook.Tokens.TextScale</c>); 1 without Kiln's game look (a server, an older
    /// Kiln, the host tests).</summary>
    public static float KilnScale => UiGameLook.Available ? Of(UiGameLook.Tokens.TextScale) : 1;

    /// <summary>The Text size Shaper draws at now: Shaper's own setting, or Kiln's when it says "Same as Kiln". Any thread; cheap
    /// to ask every frame.</summary>
    public static float Current => OwnPercent is > 0 and var own ? own / 100f : KilnScale;

    /// <summary>The Text size for text drawn with kit <paramref name="k"/>: Shaper's own setting, or the kit's Text size (its
    /// tokens when the frame began) when it says "Same as Kiln".</summary>
    public static float Of(UiKit k) => OwnPercent is > 0 and var own ? own / 100f : Of(k.Tokens.TextScale);

    /// <summary>Kiln's own Text size in kit <paramref name="k"/> (its tokens when the frame began), whatever Shaper's own setting
    /// says: Kiln's kit text (its buttons' words) grows with it (footer-review: the card footer's layout key).</summary>
    public static float KilnOf(UiKit k) => Of(k.Tokens.TextScale);

    /// <summary>How much rows and boxes that hold text grow in kit <paramref name="k"/> (in place of <c>UiKit.TextGrow</c>).</summary>
    public static float Grow(UiKit k) => Math.Max(1, Of(k));

    /// <summary><paramref name="textScale"/> made safe: between <see cref="Min"/> and <see cref="Max"/>, 1 when not a number.</summary>
    public static float Of(float textScale) => float.IsFinite(textScale) && textScale > 0 ? Math.Clamp(textScale, Min, Max) : 1;

    /// <summary>How much a row or box that holds text grows: 1 at 100 % and below, 1.4 at 140 % (Kiln's <c>UiKit.TextGrow</c>).</summary>
    public static float Grow(float textScale) => Math.Max(1, Of(textScale));

    /// <summary>A kit text size in units at the kit's Text size (its tokens when the frame began).</summary>
    public static float Sz(UiKit k, float units) => units * Of(k);
}
