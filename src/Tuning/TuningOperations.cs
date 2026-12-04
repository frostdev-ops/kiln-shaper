using System.Globalization;
using Kiln;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Server;

namespace KilnShaper.Tuning;

public sealed class TuningGetOperation : ShaperOperation
{
    public override string Id => "tuning.get";
    public override string DisplayName => "Tool settings";
    public override ShaperTabs Tab => ShaperTabs.Tuning;
    public override OperationTraits Traits => OperationTraits.Read;
    public override string PermissionNode => ShaperNodes.Tuning;
    public override string Usage => "tuning.get [tier=server|admin|trusted|builder|limited]";
    public override Task<OperationOutcome> RunAsync(OperationContext context)
    {
        string tier = context.Args.GetString("tier", "server");
        if (!TuningFields.Tiers.Contains(tier)) return No(RefusalCode.BadArguments, "Choose a group from the buttons.");
        var settings = context.Services?.Settings.Tuning ?? new();
        double max = Rules.Policy.MaxToolRadius;
        var values = TuningPolicy.Resolve(settings, tier, max);
        var data = new ShaperArgs().Set("tier", tier).Set("max", max)
            .Set("mineAllowed", Rules.Policy.AllowMineAnyMaterial).Set("shroudAllowed", Rules.Policy.AllowBuildInShroud);
        var overrides = settings.Find(tier);
        foreach (var field in TuningFields.All)
        {
            var value = TuningFields.Value(tier == "server" ? settings.Server : values, field);
            bool enabled = false;
            if (overrides is not null) (enabled, value) = TuningFields.Override(overrides, field);
            data.Set(field, Convert.ToString(value, CultureInfo.InvariantCulture)!).Set(field + ".override", enabled);
            data.Set(field + ".effective", Convert.ToString(TuningFields.Value(values, field), CultureInfo.InvariantCulture)!);
        }
        return Done("Tool settings ready. Kiln's server rules still set the upper limits.", data);
    }
}

public sealed class TuningSetOperation : ShaperOperation
{
    private readonly Func<string, object, string?> save;
    public TuningSetOperation() : this(Save) { }
    public TuningSetOperation(Func<string, object, string?> save) => this.save = save;
    public override string Id => "tuning";
    public override string DisplayName => "Change tool settings";
    public override ShaperTabs Tab => ShaperTabs.Tuning;
    public override OperationTraits Traits => OperationTraits.None;
    public override string PermissionNode => ShaperNodes.Tuning;
    public override string Usage => "tuning tier=<group> field=<setting> [part=value|override] value=<value> [confirm]";
    public override bool SupportsPreview => true;
    public override Task<OperationOutcome> RunAsync(OperationContext context)
    {
        string tier = context.Args.GetString("tier"), field = context.Args.GetString("field"), part = context.Args.GetString("part", "value");
        if (!TuningFields.Tiers.Contains(tier) || !TuningFields.All.Contains(field) || part is not ("value" or "override") || tier == "server" && part == "override")
            return No(RefusalCode.BadArguments, "Choose a group and a setting from the panel.");
        object value;
        bool isSwitch = part == "override" || field is "mineAnyMaterial" or "buildInShroud";
        string text = context.Args.GetString("value");
        if (isSwitch)
        {
            if (text is not ("1" or "0" or "true" or "false" or "True" or "False")) return No(RefusalCode.BadArguments, "Choose on or off.");
            value = text is "1" or "true" or "True";
        }
        else
        {
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) || !double.IsFinite(n) || n is < 1 or > 4)
                return No(RefusalCode.BadArguments, "Choose a size from one to four.");
            value = n;
        }
        string path = "tuning." + tier + "." + field + (tier == "server" ? "" : "." + part);
        if (context.PreviewOnly)
        {
            var position = context.Services?.Players.TryGetPosition(context.Caller.Player, out var p) == true ? p : default;
            return Done("Ready to change " + tier + " tool settings. This change has no undo.",
                new ShaperArgs().Set("preview", "point").Set("x", position.X).Set("y", position.Y).Set("z", position.Z).Set("name", "Tool settings"));
        }
        bool confirmed = context.Args.GetBool("confirm") || context.Args.Items.Any(p => p.Key.StartsWith('#') && p.Value == "confirm");
        if (!confirmed)
            return Done($"This changes {tier} tool settings and has no undo. To apply, run /sh tuning tier={tier} field={field} part={part} value={text} confirm");
        string? error = save(path, value);
        return error is null ? Done("Tool settings saved. Players receive them within a second.")
            : No(RefusalCode.Failed, "Tool settings could not be saved: " + error);
    }
    private static string? Save(string path, object value)
    {
        var file = Config.All.FirstOrDefault(f => f.ModId == "kiln-shaper" && f.Kind == ConfigKind.Server);
        if (file is null) return "The server settings are not ready yet.";
        return file.TrySet(path, value, out var error) ? null : error;
    }
}

public static class TuningFields
{
    public static IReadOnlyList<string> Tiers { get; } = ["server", "admin", "trusted", "builder", "limited"];
    public static IReadOnlyList<string> All { get; } = ["digRadius", "rakeRadius", "overgrowthRadius", "decayRadius", "mineAnyMaterial", "buildInShroud"];
    public static object Value(TuningValues v, string field) => field switch
    {
        "digRadius" => v.DigRadius, "rakeRadius" => v.RakeRadius, "overgrowthRadius" => v.OvergrowthRadius,
        "decayRadius" => v.DecayRadius, "mineAnyMaterial" => v.MineAnyMaterial, "buildInShroud" => v.BuildInShroud,
        _ => throw new ArgumentException("Unknown tuning field.", nameof(field)),
    };
    public static (bool Enabled, object Value) Override(TuningOverrides o, string field) => field switch
    {
        "digRadius" => (o.DigRadius.Override, o.DigRadius.Value), "rakeRadius" => (o.RakeRadius.Override, o.RakeRadius.Value),
        "overgrowthRadius" => (o.OvergrowthRadius.Override, o.OvergrowthRadius.Value), "decayRadius" => (o.DecayRadius.Override, o.DecayRadius.Value),
        "mineAnyMaterial" => (o.MineAnyMaterial.Override, o.MineAnyMaterial.Value), "buildInShroud" => (o.BuildInShroud.Override, o.BuildInShroud.Value),
        _ => throw new ArgumentException("Unknown tuning field.", nameof(field)),
    };
}
