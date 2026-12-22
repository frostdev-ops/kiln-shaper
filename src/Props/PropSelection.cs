using Kiln;
using KilnShaper.Server;

namespace KilnShaper.Props;

/// <summary>The props a player chose with "Select props in area" or "Select aimed prop", kept with their session. An edit
/// keeps it in step: a moved or turned prop is the new one from then on, a removed one is gone. The answer says how many
/// are left (<see cref="CountKey"/>), so the tab never counts props that aren't there any more.</summary>
internal static class PropSelection
{
    private const string StateKey = "props.selection";

    /// <summary>The key in a prop edit's answer: how many props are chosen now.</summary>
    public const string CountKey = "selected";

    public static PlacedProp[]? Get(PlayerShaperState state) => state.Extra.GetValueOrDefault(StateKey) as PlacedProp[];

    public static void Set(PlayerShaperState state, PlacedProp[] props) => state.Extra[StateKey] = props;

    /// <summary>Follows an edit: each changed prop is what it became (null: removed). Returns how many are chosen now, or
    /// null when nothing was ever chosen.</summary>
    public static int? Follow(PlayerShaperState state, IReadOnlyDictionary<EntityId, PlacedProp?> became)
    {
        if (Get(state) is not { } chosen) return null;
        if (became.Count > 0 && chosen.Any(p => became.ContainsKey(p.Entity)))
        {
            chosen = [.. chosen.Select(p => became.TryGetValue(p.Entity, out var now) ? now : p).OfType<PlacedProp>()];
            Set(state, chosen);
        }
        return chosen.Length;
    }
}
