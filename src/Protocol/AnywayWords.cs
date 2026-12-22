namespace KilnShaper.Protocol;

/// <summary>What an admin reads when something protected stopped a change whose way past it is the panel's own: the button on the
/// History card for an undo or a redo, the switch on an object tool's card. The server doesn't know which of them a client has, so
/// the client puts these words in its place (<see cref="ShaperProtocol.AnywayKey"/>).</summary>
internal static class AnywayWords
{
    /// <summary>Where a sentence made for <see cref="Named"/> has its name.</summary>
    internal const string Gap = "\u0001";

    /// <summary>What a refusal made from errors.protected.in_the_way_admin (or a brush's) in <paramref name="language"/> names, or null
    /// for other words.</summary>
    internal static string? Named(string text, string? language) => Between(text, ShaperLocale.In(language, "errors.protected.in_the_way_admin", Gap))
        ?? Between(text, ShaperLocale.In(language, "errors.protected.in_the_way_admin_brush", Gap));

    /// <summary>What a refusal of a change without a card of its own (a kept area's release) says is protected, or null for other words.</summary>
    internal static string? Protected(string text) => Between(text, ShaperLocale.Get("errors.protected.in_the_way_admin_typed", Gap))
        ?? Between(text, ShaperLocale.Get("errors.protected.in_the_way", Gap));

    internal static string? Between(string text, string sentence)
    {
        int at = sentence.IndexOf(Gap, StringComparison.Ordinal);
        if (at < 0) return null;
        string before = sentence[..at], after = sentence[(at + Gap.Length)..];
        return text.Length > before.Length + after.Length && text.StartsWith(before, StringComparison.Ordinal) && text.EndsWith(after, StringComparison.Ordinal)
            ? text[before.Length..^after.Length] : null;
    }

    /// <summary>An undo or a redo stopped partway: its answer says how far it came, then why it ended.</summary>
    public static ShaperResult Local(ShaperResult result) => Step(result.Op, result.Text, result.Data) is { } own ? result with { Text = own } : result;

    /// <summary>A refusal in this panel's words.</summary>
    public static ShaperRefusal Local(ShaperRefusal refusal) =>
        (Step(refusal.Op, refusal.Text, refusal.Data) ?? ObjectTool(refusal)) is { } own ? refusal with { Text = own } : refusal;

    /// <summary>The button for one stopped step, as the History card names it.</summary>
    internal static string ButtonOf(string op) => op == "redo" ? ShaperLocale.Get("panel.history.redo_anyway") : ShaperLocale.Get("panel.history.undo_anyway");

    private static string? Step(string op, string text, ShaperArgs? data) =>
        op is "undo" or "redo" && data?.Get(ShaperProtocol.AnywayTypedKey) is { Length: > 0 } typed && text.Contains(typed, StringComparison.Ordinal)
            ? text.Replace(typed, ShaperLocale.Get("panel.history.anyway_where", ButtonOf(op)), StringComparison.Ordinal) : null;

    /// <summary>Only the reason of an object tool's refusal in this panel's words (<see cref="Local(ShaperRefusal)"/>), or null for others.</summary>
    internal static string? Why(ShaperRefusal r) => r.Data?.Has(ShaperProtocol.AnywayKey) == true ? ShaperLocale.Get("props.refusals.area_protected")
        : Between(r.Text, ShaperLocale.Get("errors.protected.in_the_way_admin_card", Gap)) is { } what ? ShaperLocale.Get("ops.history_step.protected", what) : null;

    // Their cards have no "More options", which the server's words about a protected object name.
    private static string? ObjectTool(ShaperRefusal r) => !r.Op.StartsWith("prop-", StringComparison.Ordinal) ? null
        : r.Data?.Has(ShaperProtocol.AnywayKey) == true ? ShaperLocale.Get("props.refusals.area_protected_admin_card")
        : r.Code == RefusalCode.Protected && Between(r.Text, ShaperLocale.Get("errors.protected.in_the_way_admin", Gap)) is { } what
            ? ShaperLocale.Get("errors.protected.in_the_way_admin_card", what) : null;
}
