namespace KilnShaper.Operations;

/// <summary>Plain words for what an undo or redo did not do with placed objects (Kiln.Build's prop history reasons, joined
/// with "; " when an entry has several).</summary>
public static class UndoObjectWords
{
    /// <summary>A sentence for one part of Kiln's reason in <paramref name="language"/> (a player's); null for any other
    /// reason. Kiln's reasons are its own English: matched here, never shown. A reason that has a "; " of its own (what a
    /// container holds could not be read) is known by its first part.</summary>
    public static string? SentenceIn(string? language, string reason)
    {
        string r = reason.Trim();
        return r switch
        {
            "a placed prop changed since and was left alone" => ShaperLocale.In(language, "ops.history_step.objects_changed"),
            "a placed prop that undo or redo put back could not be checked and was left alone" => ShaperLocale.In(language, "ops.history_step.objects_unchecked"),
            "a placed prop could not be removed" => ShaperLocale.In(language, "ops.history_step.objects_not_removed"),
            "a removed prop could not be put back" => ShaperLocale.In(language, "ops.history_step.objects_not_back"),
            "a container's items changed since and it was left alone" => ShaperLocale.In(language, "ops.history_step.containers_kept"),
            "a container whose items could not be checked was left alone" => ShaperLocale.In(language, "ops.history_step.containers_unchecked"),
            _ when r.StartsWith("what ", StringComparison.Ordinal) && r.Contains(" holds could not be read (", StringComparison.Ordinal) =>
                ShaperLocale.In(language, "ops.history_step.containers_unchecked"),
            _ when r.Contains(" holds items (", StringComparison.Ordinal) => ShaperLocale.In(language, "ops.history_step.containers_kept"),
            _ when r.StartsWith("a removed prop (", StringComparison.Ordinal) && r.Contains(" was put back at its template's own scale", StringComparison.Ordinal) =>
                ShaperLocale.In(language, "ops.history_step.objects_own_size"),
            _ => null,
        };
    }

    /// <summary><paramref name="part"/> is the rest of a reason that had a "; " of its own: <see cref="SentenceIn"/> said it
    /// with the first part.</summary>
    public static bool IsRest(string part) =>
        part.Contains("so it was left where it is (", StringComparison.Ordinal) && SentenceIn(null, part) is null;
}
