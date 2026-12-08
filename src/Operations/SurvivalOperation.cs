using Kiln;
using KilnShaper.Protocol;
using KilnShaper.Server;

namespace KilnShaper.Operations;

/// <summary><c>/sh survival [status|on|off|admins-free|admins-pay]</c>: shows whether survival material costs are active
/// for this world, or lets an admin switch <see cref="ShaperServerSettings.RequireMaterials"/> /
/// <see cref="ShaperServerSettings.AdminsBuildFree"/> in the server settings file.</summary>
public sealed class SurvivalOperation : ShaperOperation
{
    private const string NotReady = "\u0001not-ready";
    private readonly Func<string, object, string?> save;

    public SurvivalOperation() : this(Save) { }

    internal SurvivalOperation(Func<string, object, string?> save) => this.save = save;

    /// <inheritdoc/>
    public override string Id => "survival";

    /// <inheritdoc/>
    public override string DisplayName => "Survival materials";

    /// <inheritdoc/>
    public override ShaperTabs Tab => ShaperTabs.Settings;

    /// <inheritdoc/>
    public override OperationTraits Traits => OperationTraits.Free;

    /// <inheritdoc/>
    public override string Usage => "survival [status|on|off|admins-free|admins-pay]";

    /// <inheritdoc/>
    public override Task<OperationOutcome> RunAsync(OperationContext ctx)
    {
        var settings = ctx.Services?.Settings ?? new ShaperServerSettings();
        string action = (ctx.Args.NamedOr("mode", 0) ?? "status").Trim().ToLowerInvariant();
        if (action is "" or "status")
        {
            string text = StatusText(ctx, settings);
            return Done(text, new ShaperArgs()
                .Set("requireMaterials", settings.RequireMaterials)
                .Set("adminsBuildFree", settings.AdminsBuildFree)
                .Set("active", MaterialCostGate.IsActive(ctx)));
        }

        string? path;
        object? value;
        switch (action)
        {
            case "on" or "true" or "1":
                path = "requireMaterials";
                value = true;
                break;
            case "off" or "false" or "0":
                path = "requireMaterials";
                value = false;
                break;
            case "admins-free" or "admin-free":
                path = "adminsBuildFree";
                value = true;
                break;
            case "admins-pay" or "admin-pay":
                path = "adminsBuildFree";
                value = false;
                break;
            default:
                return No(RefusalCode.BadArguments, ShaperLocale.In(ctx.Language, "ops.survival.usage_hint", OperationText.Usage(this, ctx.Language)));
        }

        if (!ctx.Grant.Admin)
            return No(RefusalCode.NoPermission, ShaperLocale.In(ctx.Language, "ops.survival.admin_only"));

        string? error = save(path, value);
        if (error is not null)
            return No(RefusalCode.Failed, ShaperLocale.In(ctx.Language, "ops.survival.not_saved",
                error == NotReady ? ShaperLocale.In(ctx.Language, "tuning.ops.settings_not_ready") : error));

        ctx.Services?.NotifyGrantsChanged?.Invoke();
        var updated = ctx.Services?.Settings ?? settings;
        return Done(StatusText(ctx, updated), new ShaperArgs()
            .Set("requireMaterials", updated.RequireMaterials)
            .Set("adminsBuildFree", updated.AdminsBuildFree)
            .Set("active", MaterialCostGate.IsActive(ctx)));
    }

    private static string StatusText(OperationContext ctx, ShaperServerSettings settings)
    {
        if (!settings.RequireMaterials)
            return ShaperLocale.In(ctx.Language, "ops.survival.status_off");
        string adminNote = settings.AdminsBuildFree
            ? ShaperLocale.In(ctx.Language, "ops.survival.admins_free")
            : ShaperLocale.In(ctx.Language, "ops.survival.admins_pay");
        string yours = !MaterialCostGate.IsActive(ctx)
            ? " " + ShaperLocale.In(ctx.Language, "ops.survival.free_for_you")
            : "";
        return ShaperLocale.In(ctx.Language, "ops.survival.status_on", adminNote) + yours;
    }

    private static string? Save(string path, object value)
    {
        var file = Config.All.FirstOrDefault(f => f.ModId == "kiln-shaper" && f.Kind == ConfigKind.Server);
        if (file is null) return NotReady;
        return file.TrySet(path, value, out var error) ? null : error;
    }
}
