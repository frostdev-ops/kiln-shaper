using System.Numerics;
using KilnShaper.Core.Texts;

namespace KilnShaper.Props;

/// <summary>What players call Shaper's invisible walls and floors and the game's own, everywhere a name is shown: their templates'
/// names say nothing a player knows.</summary>
internal static class PropNames
{
    /// <summary>A kind's name in the game's language (the Props list, the tool).</summary>
    public static string Of(PropTemplate template) => Shown(template.Name, template.DisplayName, null, null);

    /// <summary>The name under a picture: the game's three walls in fewer words, as their full names are cut off there.</summary>
    public static string Tile(PropTemplate template)
    {
        if (Is("Collider_OpenWorld_Blocking")) return ShaperLocale.Resolve(TextRef.Of("props.pieces.game_wall_tile", 8, 12));
        if (Is("Collider_OpenWorld_Blocking_Wide")) return ShaperLocale.Resolve(TextRef.Of("props.pieces.game_wall_tile", 32, 12));
        if (Is("Collider_OpenWorld_Blocking_mini")) return ShaperLocale.Resolve(TextRef.Of("props.pieces.game_block_tile", 2));
        return Of(template);

        bool Is(string other) => template.Name.Equals(other, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>What the player calls the piece in the hand: its two sides as the card has them, a floor where it lies flat. Null: no
    /// piece is in the hand.</summary>
    public static string? InHand(PropsToolSettings tool, PropHeld? held)
    {
        if (tool.Piece is null) return null;
        var sides = tool.Sides;
        return ShaperLocale.Resolve(Sized(PiecePlacing.Flat(PiecePlacing.Turn(tool, held)), sides, tool.HoldsWater));
    }

    private static TextRef Sized(bool flat, PieceSides sides, bool water) => (flat, water) switch
    {
        (true, true) => TextRef.Of("props.pieces.floor_size_water", sides.Width, sides.Second),
        (true, false) => TextRef.Of("props.pieces.floor_size", sides.Width, sides.Second),
        (false, true) => TextRef.Of("props.pieces.wall_size_water", sides.Width, sides.Second),
        _ => TextRef.Of("props.pieces.wall_size", sides.Width, sides.Second),
    };

    /// <summary>The name of an object or a kind of object by its template's name; <paramref name="fallback"/> for every other.</summary>
    /// <param name="turn">How it is turned: a piece that lies flat is a floor, and the turn tells which side is which.</param>
    /// <param name="language">The player's, on the server; null: the game's, on the client.</param>
    public static string Shown(string name, string fallback, Quaternion? turn, string? language)
    {
        string Say(TextRef text) => language is null ? ShaperLocale.Resolve(text) : ShaperLocale.ResolveIn(language, text);
        if (Is(InvisiblePieces.WallTile.Name)) return Say(TextRef.Of("props.pieces.wall"));
        if (Is(InvisiblePieces.FloorTile.Name)) return Say(TextRef.Of("props.pieces.floor"));
        if (InvisiblePieces.Find(name) is { } piece)
        {
            var (flat, sides) = (false, new PieceSides(piece.Long, piece.Short));
            if (turn is { } t) (flat, sides, _) = PiecePlacing.Read(t, piece);
            return Say(Sized(flat, sides, piece.Water));
        }
        if (Is("Collider_OpenWorld_Blocking")) return Say(TextRef.Of("props.pieces.game_wall", 8, 12));
        if (Is("Collider_OpenWorld_Blocking_Wide")) return Say(TextRef.Of("props.pieces.game_wall", 32, 12));
        if (Is("Collider_OpenWorld_Blocking_mini")) return Say(TextRef.Of("props.pieces.game_block", 2));
        return fallback;

        bool Is(string other) => name.Equals(other, StringComparison.OrdinalIgnoreCase);
    }
}
