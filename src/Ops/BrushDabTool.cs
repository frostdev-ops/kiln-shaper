using System.Globalization;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Panel;
using KilnShaper.Protocol;

namespace KilnShaper.Ops;

/// <summary>A held brush in either wand or Shaper mode. Each click/repeat applies one fresh-seeded dab immediately,
/// through the normal server pipeline, and is one undo entry. Panel code may arm this instead of a preview-first tool.</summary>
public sealed class BrushDabTool : IShaperTool
{
    private readonly IShaperSession session;
    private readonly PanelDraft draft;
    private readonly Dictionary<string, string> parameters;
    private int offsetY;
    private long seed = Random.Shared.NextInt64();

    /// <summary>Copies the draft's settings; never retains a per-frame panel container.</summary>
    public BrushDabTool(IShaperSession session, PanelDraft draft, string? name = null)
    {
        if (draft.Operation != "brush") throw new ArgumentException("Choose a brush draft.", nameof(draft));
        this.session = session; this.draft = draft;
        parameters = draft.Parameters is null ? [] : new(draft.Parameters);
        parameters.Remove("preview.token"); parameters.Remove("preview.auto");
        string kind = parameters.GetValueOrDefault("kind", "add");
        Name = name ?? "Brush: " + CultureInfo.InvariantCulture.TextInfo.ToTitleCase(kind);
    }

    /// <inheritdoc/>
    public string Name { get; }
    /// <inheritdoc/>
    public string ClickHint => "hold left click to shape; each dab is one undo step";
    /// <inheritdoc/>
    public double RepeatPerSecond => session.Grant.StrokesPerSecond > 0 ? Math.Min(60, session.Grant.StrokesPerSecond) : 60;

    /// <inheritdoc/>
    public void Primary(ShaperToolClick click)
    {
        if (!session.Connected || !session.Grant.CanUse) return;
        CellPos at;
        try { at = new(click.Cell.X, checked(click.Cell.Y + offsetY), click.Cell.Z); }
        catch (OverflowException) { return; }
        var args = new ShaperArgs();
        foreach (var (key, value) in parameters) args.Set(key, value);
        args.Set("center", at).Set("at", at);
        var flags = draft.Temporary ? RequestFlags.Temporary : RequestFlags.None;
        if (draft.IncludeProtected) flags |= RequestFlags.IncludeProtected;
        session.Send("brush", args, flags, seed: Interlocked.Increment(ref seed));
    }

    /// <inheritdoc/>
    public bool Secondary(ShaperToolClick click) => true;

    /// <inheritdoc/>
    public bool TryWheel(int steps, KeyMods mods, bool vertical)
    {
        if (vertical) { offsetY = (int)Math.Clamp((long)offsetY + steps, -256, 256); return true; }
        if ((mods & KeyMods.Alt) != 0)
        {
            double strength = Number("strength", 1);
            int next = (int)Math.Clamp(Math.Round(strength * 100) + (long)steps * 5, 0, 100);
            parameters["strength"] = (next / 100d).ToString("R", CultureInfo.InvariantCulture);
            return true;
        }
        if ((mods & KeyMods.Shift) == 0) return false;
        int radius = (int)Math.Clamp(Math.Ceiling(Number("radius", Number("size", 4))), 0, 64);
        int nextRadius = (int)Math.Clamp((long)radius + steps, 0, 64);
        parameters["radius"] = parameters["size"] = nextRadius.ToString(CultureInfo.InvariantCulture);
        return true;
    }

    private double Number(string key, double fallback) =>
        double.TryParse(parameters.GetValueOrDefault(key), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value)
            ? value : fallback;
}
