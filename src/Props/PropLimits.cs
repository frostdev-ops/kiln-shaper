using KilnShaper.Operations;

namespace KilnShaper.Props;

/// <summary>The group's <c>MaxPropsPerEdit</c>: the most objects one edit may place, move or remove. 0 is no limit (the
/// admin group's default); a request without server settings gets the builder default.</summary>
internal static class PropLimits
{
    /// <summary>The limit without server settings.</summary>
    public const int DefaultMaxPerEdit = 2000;

    /// <summary>The caller's limit; 0: no limit.</summary>
    public static int MaxPerEdit(OperationContext ctx) =>
        Math.Max(0, ctx.Services?.Settings.Find(ctx.Grant.Group)?.MaxPropsPerEdit ?? DefaultMaxPerEdit);

    /// <summary>Whether <paramref name="count"/> objects are over the caller's limit.</summary>
    public static bool Over(OperationContext ctx, int count, out int limit)
    {
        limit = MaxPerEdit(ctx);
        return limit > 0 && count > limit;
    }
}
