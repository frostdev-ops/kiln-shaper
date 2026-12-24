using System.Globalization;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Panel;
using KilnShaper.Protocol;

namespace KilnShaper.Ops;

/// <summary>A held brush in either wand or Shaper mode. Each click/repeat applies one fresh-seeded dab immediately,
/// through the normal server pipeline. One press and all its repeats share one undo entry; release closes it.</summary>
public sealed class BrushDabTool : IShaperTool, KilnShaper.Preview.IAimLookTool
{
    private readonly IShaperSession session;
    private readonly PanelDraft draft;
    // Published dictionaries are never edited: render readers can keep one coherent settings snapshot.
    private volatile Dictionary<string, string> parameters = [];
    private int offsetY;
    private bool dabbing;
    private long seed = Random.Shared.NextInt64();
    // Each press is a new stroke (Flatten keeps its first landing's height); a random start keeps two tools apart.
    private long stroke = Random.Shared.NextInt64(1, long.MaxValue / 2);

    /// <summary>Copies the draft's settings; never retains a per-frame panel container.</summary>
    public BrushDabTool(IShaperSession session, PanelDraft draft, string? name = null)
    {
        if (draft.Operation != "brush") throw new ArgumentException("Choose a brush draft.", nameof(draft));
        this.session = session; this.draft = draft;
        Use(draft.Parameters ?? new Dictionary<string, string>());
        string kind = parameters.GetValueOrDefault("kind", "add");
        Name = ShaperToolText.BrushName(kind);
    }

    /// <inheritdoc/>
    public string Name { get; }
    /// <inheritdoc/>
    public string Summary => ShaperToolText.BrushSummary(parameters);
    /// <inheritdoc/>
    public string ClickHint => ShaperLocale.Get("ops.brush.click_hint");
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
        if (session.Send("brush", args, flags, seed: Interlocked.Increment(ref seed)) != 0) dabbing = true;
    }

    /// <inheritdoc/>
    public void Released()
    {
        if (!dabbing) return;
        dabbing = false;
        session.Send("brush", new ShaperArgs().Set(BrushAim.EndKey, "1").Set(BrushAim.StrokeKey, stroke));
    }

    private (Dictionary<string, string> Settings, int Lift, KilnShaper.Preview.AimToolState Look)? look;

    /// <summary>How the aim shows this brush (its footprint's kind, size, strength, edge, material and lift), worked out again
    /// only when the wheel or a <c>//brush</c> changed them. Client tick.</summary>
    KilnShaper.Preview.AimToolState KilnShaper.Preview.IAimLookTool.AimLook
    {
        get
        {
            var settings = parameters;
            if (look is { } l && ReferenceEquals(l.Settings, settings) && l.Lift == offsetY) return l.Look;
            var state = KilnShaper.Preview.AimToolState.ForBrush(KilnShaper.Preview.BrushLook.Of(settings, offsetY));
            look = (settings, offsetY, state);
            return state;
        }
    }

    /// <summary>The settings this tool dabs with, wheel changes included.</summary>
    internal IReadOnlyDictionary<string, string> Settings => parameters;

    /// <summary>Its strokes take protected objects and zones along (an admin's switch on its card).</summary>
    internal bool IncludesProtected => draft.IncludeProtected;

    /// <summary>Dabs with <paramref name="settings"/> from now on (the Shaper Brush after a <c>//brush</c>); the height and
    /// the stroke stay.</summary>
    internal void Use(IEnumerable<KeyValuePair<string, string>> settings)
    {
        var next = new Dictionary<string, string>();
        foreach (var (key, value) in settings)
            if (key is not ("preview.token" or "preview.auto")) next[key] = value;
        parameters = next;
    }

    /// <summary>Q+wheel: cells above (or below) the landing.</summary>
    internal int Lift { get => offsetY; set => offsetY = value; }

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
        if ((mods & (KeyMods.Alt | KeyMods.Shift)) == 0) return false;
        var nextSettings = new Dictionary<string, string>(parameters);
        if ((mods & KeyMods.Alt) != 0)
        {
            double strength = Number(nextSettings, "strength", 1);
            int next = (int)Math.Clamp(Math.Round(strength * 100) + (long)steps * 5, 0, 100);
            nextSettings["strength"] = (next / 100d).ToString("R", CultureInfo.InvariantCulture);
        }
        else
        {
            int radius = (int)Math.Clamp(Math.Ceiling(Number(nextSettings, "radius", Number(nextSettings, "size", 4))), 0, BrushPreset.MaxSize);
            int nextRadius = (int)Math.Clamp((long)radius + steps, 0, BrushPreset.MaxSize);
            nextSettings["radius"] = nextSettings["size"] = nextRadius.ToString(CultureInfo.InvariantCulture);
        }
        parameters = nextSettings;
        return true;
    }

    private static double Number(IReadOnlyDictionary<string, string> parameters, string key, double fallback) =>
        double.TryParse(parameters.GetValueOrDefault(key), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value)
            ? value : fallback;
}
