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
    // Each press is a new stroke (Flatten keeps its first landing's height); a random start keeps two tools apart.
    private long stroke = Random.Shared.NextInt64(1, long.MaxValue / 2);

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
        long next = click.Repeat ? stroke : stroke + 1;
        if (DabArgs(parameters, click, offsetY, next) is not { } args) return;
        stroke = next;
        var flags = draft.Temporary ? RequestFlags.Temporary : RequestFlags.None;
        if (draft.IncludeProtected) flags |= RequestFlags.IncludeProtected;
        session.Send("brush", args, flags, seed: Interlocked.Increment(ref seed));
    }

    /// <summary>The settings this tool dabs with, wheel changes included.</summary>
    internal IReadOnlyDictionary<string, string> Settings => parameters;

    /// <summary>Dabs with <paramref name="settings"/> from now on (the Shaper Brush after a <c>//brush</c>); the height and
    /// the stroke stay.</summary>
    internal void Use(IEnumerable<KeyValuePair<string, string>> settings)
    {
        parameters.Clear();
        foreach (var (key, value) in settings)
            if (key is not ("preview.token" or "preview.auto")) parameters[key] = value;
    }

    /// <summary>Q+wheel: cells above (or below) the landing.</summary>
    internal int Lift => offsetY;

    /// <summary>The stroke of the last dab sent; the next press sends the one after.</summary>
    internal long Stroke => stroke;

    /// <summary>What one dab at <paramref name="click"/> sends (<see cref="Primary"/> and <see cref="Tools.HeldBrush.DabArgs"/>
    /// both use this): the settings, the view ray, the crosshair's ground cell that fits the tool as <c>at</c>/<c>center</c>
    /// when there is one, the lift and the stroke. Null when it would not dab: in the air with no ray, or a spot past the
    /// world's cell range.</summary>
    internal static ShaperArgs? DabArgs(IReadOnlyDictionary<string, string> parameters, ShaperToolClick click, int lift, long stroke)
    {
        // Owner bug 12-04: a brush never dabs at the air point. The server follows the view ray to the ground (BrushAim); the
        // crosshair's own ground cell (the one that fits this brush) rides along for a server that can't cast the ray.
        bool add = parameters.GetValueOrDefault("kind", "add") == "add";
        CellPos? landing = click.Ray is { } aim ? (add ? aim.Outside : aim.Solid) : click.InAir ? null : click.Cell;
        if (landing is null && click.Ray is null) return null;
        var args = new ShaperArgs();
        foreach (var (key, value) in parameters) args.Set(key, value);
        if (landing is { } cell)
        {
            long y = (long)cell.Y + lift;
            if (y < int.MinValue || y > int.MaxValue) return null;
            var at = new CellPos(cell.X, (int)y, cell.Z);
            args.Set("center", at).Set("at", at);
        }
        if (click.Ray is { } ray) args.Set(BrushAim.RayKey, BrushAim.FormatRay(ray.Origin, ray.Direction));
        if (lift != 0) args.Set(BrushAim.LiftKey, lift);
        args.Set(BrushAim.StrokeKey, stroke);
        return args;
    }

    /// <inheritdoc/>
    public bool Secondary(ShaperToolClick click) => true;

    /// <inheritdoc/>
    public bool TryWheel(int steps, KeyMods mods, bool vertical)
    {
        if (vertical) { offsetY = (int)Math.Clamp((long)offsetY + steps, -BrushAim.MaxLift, BrushAim.MaxLift); return true; }
        if ((mods & KeyMods.Alt) != 0)
        {
            double strength = Number("strength", 1);
            int next = (int)Math.Clamp(Math.Round(strength * 100) + (long)steps * 5, 0, 100);
            parameters["strength"] = (next / 100d).ToString("R", CultureInfo.InvariantCulture);
            return true;
        }
        if ((mods & KeyMods.Shift) == 0) return false;
        int radius = (int)Math.Clamp(Math.Ceiling(Number("radius", Number("size", 4))), 0, BrushPreset.MaxSize);
        int nextRadius = (int)Math.Clamp((long)radius + steps, 0, BrushPreset.MaxSize);
        parameters["radius"] = parameters["size"] = nextRadius.ToString(CultureInfo.InvariantCulture);
        return true;
    }

    private double Number(string key, double fallback) =>
        double.TryParse(parameters.GetValueOrDefault(key), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value)
            ? value : fallback;
}
