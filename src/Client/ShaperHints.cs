using Kiln;

namespace KilnShaper.Client;

/// <summary>What a hint's glyph shows: a mouse button, the wheel, or a key cap.</summary>
public enum ShaperHintInput { LeftClick, RightClick, Wheel, Key }

/// <summary>One hint: what to press and a short word for what it does ("Corner 1"). <see cref="Key"/> is the key cap's text
/// for <see cref="ShaperHintInput.Key"/> ("Tab", "Ctrl+Z"), or the modifier held with the wheel or a click ("Shift"; empty: none).</summary>
public readonly record struct ShaperHint(ShaperHintInput Input, string Label, string Key = "")
{
    /// <summary>Left click: <paramref name="label"/>; with <paramref name="mods"/> held ("Shift"; empty: none, s7-curve).</summary>
    public static ShaperHint Left(string label, string mods = "") => new(ShaperHintInput.LeftClick, label, mods);

    /// <summary>Right click: <paramref name="label"/>; with <paramref name="mods"/> held ("Shift"; empty: none, s7-curve).</summary>
    public static ShaperHint Right(string label, string mods = "") => new(ShaperHintInput.RightClick, label, mods);

    /// <summary>The wheel, with <paramref name="mods"/> held ("Shift", "Alt"; empty: none).</summary>
    public static ShaperHint Wheel(string label, string mods = "") => new(ShaperHintInput.Wheel, label, mods);

    /// <summary>A key: <paramref name="key"/> is the cap's text ("Tab", "Esc", "Ctrl+Z").</summary>
    public static ShaperHint Press(string key, string label) => new(ShaperHintInput.Key, label, key);
}

/// <summary>One owner's hint row: the hints, and a separate status chip ("Nothing selected", "6 × 4 × 10") that is never part
/// of the hint words. The highest <see cref="Priority"/> shows (ShaperHints.WandPriority and friends).</summary>
public sealed record ShaperHintRow(IReadOnlyList<ShaperHint> Hints, string? Status = null, int Priority = 0);

/// <summary>A piece of the laid-out hint row, in screen pixels (what <see cref="ShaperHintBoard.Draw"/> draws).</summary>
internal enum HintPiece { Backing, Key, Mouse, Label, StatusBacking, Status }

internal readonly record struct HintPart(HintPiece Piece, float X0, float Y0, float X1, float Y1, string Text = "",
    ShaperHintInput Input = ShaperHintInput.Key, float Size = 0);

/// <summary>Shaper's small, game-like hint row for the wand, Shaper mode and Shaper's items (brushes): mouse glyphs and key
/// caps with short words, on a faint backing, between the held item's name and the hotbar (A3: under "Shaper's Wand"), so
/// it covers neither the item name nor the crosshair. Kiln's GameHints can't show the left or right mouse button, so Shaper
/// draws the row itself. Owners set and clear their row from any thread; the client draws the board once a frame on the play
/// HUD and applies the player's ShowHud setting, so owners never check it.</summary>
public sealed class ShaperHintBoard
{
    /// <summary>The row's middle, in UI units up from the screen's bottom edge (A3: 936 of 1080), and its height.</summary>
    public const float RowFromBottom = 144, RowHeight = 28;

    /// <summary>The zone the row must stay inside, in UI units up from the bottom: above the hotbar (its slot numbers start
    /// 95 up) and below the held item's name (its text ends about 168 up).</summary>
    public const float HotbarTop = 95, ItemNameBottom = 168;

    /// <summary>The label's text size and the key caps' and status chip's, in UI units: small, like the game's own hints.</summary>
    public const float LabelSize = 15, CapSize = 12, StatusSize = 13;

    private readonly object gate = new();
    private readonly Dictionary<string, (ShaperHintRow Row, long Order)> rows = new(StringComparer.Ordinal);
    private long order;

    /// <summary>Adds or replaces <paramref name="owner"/>'s row. Any thread.</summary>
    public void Show(string owner, ShaperHintRow row)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(row);
        lock (gate) rows[owner] = (row, ++order);
    }

    /// <summary>Takes <paramref name="owner"/>'s row away; false when it had none. Any thread.</summary>
    public bool Hide(string owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        lock (gate) return rows.Remove(owner);
    }

    /// <summary>The row that shows: the highest priority, the newest on a tie; null when none.</summary>
    public ShaperHintRow? Top
    {
        get
        {
            lock (gate)
            {
                ShaperHintRow? best = null;
                long bestOrder = -1;
                foreach (var (row, at) in rows.Values)
                    if (best is null || row.Priority > best.Priority || row.Priority == best.Priority && at > bestOrder)
                        (best, bestOrder) = (row, at);
                return best;
            }
        }
    }

    /// <summary>Takes every row away.</summary>
    public void Clear() { lock (gate) rows.Clear(); }

    /// <summary>Lays out <paramref name="row"/> for a <paramref name="width"/> × <paramref name="height"/> screen at
    /// <paramref name="u"/> pixels per UI unit, centred; <paramref name="measure"/> gives a text's width in pixels at a size
    /// in pixels. Pure: the tests check it, <see cref="Draw"/> draws it.</summary>
    internal static IReadOnlyList<HintPart> Lay(ShaperHintRow row, float width, float height, float u, Func<string, float, float> measure,
        float textScale = 1)
    {
        var parts = new List<HintPart>();
        if (u <= 0 || !float.IsFinite(u)) return parts;
        // The words follow Kiln's Text size; the row, its key caps and the status chip grow with them (never below 100 %).
        float ts = ShaperTextScale.Of(textScale), grow = ShaperTextScale.Grow(ts);
        float mid = height - RowFromBottom * u, top = mid - RowHeight * grow / 2 * u, bottom = mid + RowHeight * grow / 2 * u;
        float pad = 8 * u, gap = 4 * u, between = 14 * u, capHeight = 20 * grow * u, mouseWidth = 14 * u, mouseHeight = 20 * u;
        float label = LabelSize * ts * u, cap = CapSize * ts * u, status = StatusSize * ts * u;
        // the row's pieces from x = 0, moved to the centre once the width is known
        var line = new List<HintPart>();
        float x = 0;
        foreach (var h in row.Hints)
        {
            if (string.IsNullOrWhiteSpace(h.Label)) continue;
            if (line.Count > 0) x += between;
            if (h.Input == ShaperHintInput.Key || h.Key.Length > 0)
            {
                string text = h.Key.StartsWith('/') ? h.Key : h.Key.ToUpperInvariant(); // a chat command is shown as it is typed
                float w = Math.Max(capHeight, measure(text, cap) + 10 * u);
                line.Add(new(HintPiece.Key, x, mid - capHeight / 2, x + w, mid + capHeight / 2, text, ShaperHintInput.Key, cap));
                x += w + gap;
            }
            if (h.Input != ShaperHintInput.Key)
            {
                line.Add(new(HintPiece.Mouse, x, mid - mouseHeight / 2, x + mouseWidth, mid + mouseHeight / 2, "", h.Input));
                x += mouseWidth + gap;
            }
            float lw = measure(h.Label, label);
            line.Add(new(HintPiece.Label, x, mid - label / 2, x + lw, mid + label / 2, h.Label, h.Input, label));
            x += lw;
        }
        float hintsWidth = x, statusWidth = 0;
        string? said = string.IsNullOrWhiteSpace(row.Status) ? null : row.Status.Trim();
        if (said is not null) statusWidth = measure(said, status) + 2 * pad;
        float total = (line.Count > 0 ? hintsWidth + 2 * pad : 0) + (line.Count > 0 && said is not null ? between : 0) + statusWidth;
        if (total <= 0) return parts;
        if (total > width - 24 * u)
        {
            float fitted = u * Math.Max(.001f, (width - 24 * u) / total);
            float shiftY = (RowFromBottom * (fitted - u));
            return Lay(row, width, height, fitted, measure, ts)
                .Select(p => p with { Y0 = p.Y0 + shiftY, Y1 = p.Y1 + shiftY }).ToArray();
        }
        float left = width / 2 - total / 2;
        if (line.Count > 0)
        {
            parts.Add(new(HintPiece.Backing, left, top, left + hintsWidth + 2 * pad, bottom));
            foreach (var p in line) parts.Add(p with { X0 = p.X0 + left + pad, X1 = p.X1 + left + pad });
            left += hintsWidth + 2 * pad + (said is not null ? between : 0);
        }
        if (said is not null)
        {
            float sTop = mid - (status + 8 * grow * u) / 2, sBottom = mid + (status + 8 * grow * u) / 2;
            parts.Add(new(HintPiece.StatusBacking, left, sTop, left + statusWidth, sBottom));
            parts.Add(new(HintPiece.Status, left + pad, mid - status / 2, left + statusWidth - pad, mid + status / 2, said, ShaperHintInput.Key, status));
        }
        return parts;
    }

    /// <summary>Draws the top row on the play HUD (render thread). The caller applies ShowHud and draws only while the play
    /// HUD shows.</summary>
    public void Draw(RenderDraw d, float width, float height, float u)
    {
        if (Top is { } row) Draw(d, row, width, height, u);
    }

    // Apart from the check above: the lambda below costs an object as soon as its method starts, every frame in every world.
    private static void Draw(RenderDraw d, ShaperHintRow row, float width, float height, float u)
    {
        foreach (var p in Lay(row, width, height, u, (text, size) => d.MeasureText(text, size).Width, ShaperTextScale.Current))
        {
            switch (p.Piece)
            {
                case HintPiece.Backing: d.FillRect(p.X0, p.Y0, p.X1, p.Y1, Backing, 4 * u); break;
                case HintPiece.StatusBacking: d.FillRect(p.X0, p.Y0, p.X1, p.Y1, StatusBack, 3 * u); break;
                case HintPiece.Key:
                    d.FillRect(p.X0, p.Y0, p.X1, p.Y1, Cream, 3 * u);
                    d.Text((p.X0 + p.X1) / 2, (p.Y0 + p.Y1) / 2, p.Text, DarkInk, p.Size, TextAlign.Center, TextStyle.Plain, middle: true);
                    break;
                case HintPiece.Mouse: Mouse(d, p, u); break;
                case HintPiece.Label: d.Text(p.X0, (p.Y0 + p.Y1) / 2, p.Text, Ink, p.Size, TextAlign.Left, TextStyle.Shadow, middle: true); break;
                case HintPiece.Status: d.Text(p.X0, (p.Y0 + p.Y1) / 2, p.Text, Muted, p.Size, TextAlign.Left, TextStyle.Shadow, middle: true); break;
            }
        }
    }

    /// <summary>A small mouse: its body, the button the hint means filled in gold (the wheel: the middle).</summary>
    private static void Mouse(RenderDraw d, HintPart p, float u)
    {
        float mx = (p.X0 + p.X1) / 2, split = p.Y0 + (p.Y1 - p.Y0) * .42f;
        d.FillRect(p.X0, p.Y0, p.X1, p.Y1, Cream, 6 * u);
        switch (p.Input)
        {
            case ShaperHintInput.LeftClick: d.FillRect(p.X0 + u, p.Y0 + u, mx - .5f * u, split, Gold, 5 * u); break;
            case ShaperHintInput.RightClick: d.FillRect(mx + .5f * u, p.Y0 + u, p.X1 - u, split, Gold, 5 * u); break;
            case ShaperHintInput.Wheel: d.FillRect(mx - 1.5f * u, p.Y0 + 3 * u, mx + 1.5f * u, split + u, Gold, u); break;
        }
        d.Line(p.X0 + u, split, p.X1 - u, split, DarkInk, Math.Max(1, .8f * u));
        if (p.Input != ShaperHintInput.Wheel) d.Line(mx, p.Y0 + u, mx, split, DarkInk, Math.Max(1, .8f * u));
    }

    private static readonly Color Backing = new(14, 16, 26, 110), StatusBack = new(14, 16, 26, 90), Cream = new(236, 228, 206, 235),
        DarkInk = new(30, 30, 38, 255), Ink = new(246, 242, 232, 255), Muted = new(206, 200, 186, 230), Gold = new(232, 160, 64, 255);
}

/// <summary>Shaper's one hint board (<see cref="ShaperHintBoard"/>): the wand, Shaper mode and Shaper's items (brushes) show
/// their row here; the client draws it. Use an owner name of your own ("wand", "mode", "brush").</summary>
public static class ShaperHints
{
    /// <summary>Priorities: Shaper mode's row wins over a held Shaper item's, which wins over the wand's.</summary>
    public const int WandPriority = 0, ItemPriority = 10, ModePriority = 20;

    /// <summary>The board the client draws.</summary>
    public static ShaperHintBoard Board { get; } = new();

    /// <summary>Adds or replaces <paramref name="owner"/>'s row. Any thread.</summary>
    public static void Show(string owner, ShaperHintRow row) => Board.Show(owner, row);

    /// <summary>Takes <paramref name="owner"/>'s row away. Any thread.</summary>
    public static void Hide(string owner) => Board.Hide(owner);

    /// <summary>Pixels per UI unit for a frame: the game look's scale, else the screen's size against 1920 × 1080.</summary>
    public static float Scale(float width, float height) => Math.Min(Math.Min(width / 1200f, height / 1080f),
        UiGameLook.Available && UiGameLook.Scale.Scale > 0 ? UiGameLook.Scale.Scale : Math.Min(width / 1920f, height / 1080f));
}
