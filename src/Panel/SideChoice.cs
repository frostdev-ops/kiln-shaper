using KilnShaper.Selections;

namespace KilnShaper.Panel;

/// <summary>The direction picker of Move, Repeat and the area: left, right, away, towards, up and down as the player sees them when they
/// pick. The pick is a side of the world from then on: turning round doesn't move it. Pure, for the host tests.</summary>
internal static class SideChoice
{
    /// <summary>The picker's sides in its order; <see cref="All"/> is every side, for growing and shrinking only.</summary>
    public static readonly string[] Ids = ["left", "right", "away", "towards", "up", "down"];
    public const string All = "all";

    /// <summary>The side of the world <paramref name="id"/> means to a player with <paramref name="toViewer"/> on their side
    /// (null: they look north).</summary>
    public static ShaperFace Side(string id, ShaperFace? toViewer)
    {
        var towards = toViewer ?? ShaperFace.South;
        return id switch
        {
            "up" => ShaperFace.Up,
            "down" => ShaperFace.Down,
            "towards" => towards,
            "right" => RightOf(towards.Opposite()),
            "left" => RightOf(towards.Opposite()).Opposite(),
            _ => towards.Opposite(),
        };
    }

    /// <summary>What <paramref name="side"/> is to the player now: the picker's lit button.</summary>
    public static string Id(ShaperFace side, ShaperFace? toViewer)
    {
        foreach (string id in Ids) if (Side(id, toViewer) == side) return id;
        return "away";
    }

    /// <summary>A way in the world (east and north are more) as the player sees it: to their right, and away from them.</summary>
    public static (float Right, float Away) Seen(float east, float north, ShaperFace? toViewer)
    {
        var (right, away) = (Side("right", toViewer).Step(), Side("away", toViewer).Step());
        return (east * right.X + north * right.Z + 0f, east * away.X + north * away.Z + 0f); // + 0: never "-0.0"
    }

    /// <summary>The way back from <see cref="Seen"/>.</summary>
    public static (float East, float North) InWorld(float toRight, float toAway, ShaperFace? toViewer)
    {
        var (right, away) = (Side("right", toViewer).Step(), Side("away", toViewer).Step());
        return (toRight * right.X + toAway * away.X + 0f, toRight * right.Z + toAway * away.Z + 0f);
    }

    private static ShaperFace RightOf(ShaperFace look) => look switch
    {
        ShaperFace.North => ShaperFace.East,
        ShaperFace.East => ShaperFace.South,
        ShaperFace.South => ShaperFace.West,
        _ => ShaperFace.North,
    };
}
