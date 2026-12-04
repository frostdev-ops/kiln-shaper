using Kiln;

namespace KilnShaper.Tuning;

/// <summary>Server values with one optional override per field in each of Shaper's four tiers.</summary>
public sealed class TuningSettings
{
    public TuningValues Server { get; set; } = new();
    public TuningOverrides Admin { get; set; } = new();
    public TuningOverrides Trusted { get; set; } = new();
    public TuningOverrides Builder { get; set; } = new();
    public TuningOverrides Limited { get; set; } = new();
    public TuningOverrides? Find(string tier) => tier.ToLowerInvariant() switch
    {
        "admin" => Admin, "trusted" => Trusted, "builder" => Builder, "limited" => Limited, _ => null,
    };
}

public sealed record TuningValues
{
    [Comment("Pickaxe size and matching damage."), Range(1, 4, 0.25)]
    public double DigRadius { get; set; } = 1;
    [Comment("Rake strength."), Range(1, 4, 0.25)]
    public double RakeRadius { get; set; } = 1;
    [Comment("Overgrowth strength."), Range(1, 4, 0.25)]
    public double OvergrowthRadius { get; set; } = 1;
    [Comment("Decay strength."), Range(1, 4, 0.25)]
    public double DecayRadius { get; set; } = 1;
    [Comment("Let pickaxes mine any material the game can damage.")]
    public bool MineAnyMaterial { get; set; }
    [Comment("Allow building in the shroud.")]
    public bool BuildInShroud { get; set; }
}

// Kiln config sections cannot contain nullable primitives. The two entries keep 'inherit' distinct from false/one.
public sealed class RadiusOverride
{
    public bool Override { get; set; }
    [Range(1, 4, 0.25)] public double Value { get; set; } = 1;
}
public sealed class SwitchOverride
{
    public bool Override { get; set; }
    public bool Value { get; set; }
}
public sealed class TuningOverrides
{
    public RadiusOverride DigRadius { get; set; } = new();
    public RadiusOverride RakeRadius { get; set; } = new();
    public RadiusOverride OvergrowthRadius { get; set; } = new();
    public RadiusOverride DecayRadius { get; set; } = new();
    public SwitchOverride MineAnyMaterial { get; set; } = new();
    public SwitchOverride BuildInShroud { get; set; } = new();
}

public static class TuningPolicy
{
    public static TuningValues Resolve(TuningSettings settings, string tier, double maxToolRadius)
    {
        var source = settings.Server;
        var o = settings.Find(tier);
        double max = double.IsFinite(maxToolRadius) ? Math.Clamp(maxToolRadius, 1, 4) : 1;
        double Radius(double value) => double.IsFinite(value) ? Math.Clamp(value, 1, max) : 1;
        return new()
        {
            DigRadius = Radius(o?.DigRadius.Override == true ? o.DigRadius.Value : source.DigRadius),
            RakeRadius = Radius(o?.RakeRadius.Override == true ? o.RakeRadius.Value : source.RakeRadius),
            OvergrowthRadius = Radius(o?.OvergrowthRadius.Override == true ? o.OvergrowthRadius.Value : source.OvergrowthRadius),
            DecayRadius = Radius(o?.DecayRadius.Override == true ? o.DecayRadius.Value : source.DecayRadius),
            MineAnyMaterial = o?.MineAnyMaterial.Override == true ? o.MineAnyMaterial.Value : source.MineAnyMaterial,
            BuildInShroud = o?.BuildInShroud.Override == true ? o.BuildInShroud.Value : source.BuildInShroud,
        };
    }

    /// <summary>Off means Shaper withdraws its waiver, not a denial of another mod's rule.</summary>
    public static PlayerRules RulesFor(TuningValues values) => new()
    {
        DigRadius = values.DigRadius, RakeRadius = values.RakeRadius,
        OvergrowthRadius = values.OvergrowthRadius, DecayRadius = values.DecayRadius,
        MineAnyMaterial = values.MineAnyMaterial ? true : null,
        BuildInShroud = values.BuildInShroud ? true : null,
    };
}
