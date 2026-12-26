using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Kiln;

namespace KilnShaper.Props;

/// <summary>One size of Shaper's invisible wall, which is its floor and its roof too: the two sides in metres, the longer first. Its own
/// point is its middle; its local X is the long side, Y the short side, Z its thickness. <paramref name="Water"/>: it holds water back
/// (1.14.0). <paramref name="Name"/> and <paramref name="Id"/> are written into players' saves: they may never change.</summary>
internal sealed record InvisiblePiece(int Long, int Short, bool Water, string Name, Guid Id, uint Hash)
{
    /// <summary>Half its box, along its own axes.</summary>
    public Vector3 Half => new(Long / 2f, Short / 2f, InvisiblePieces.Thickness / 2);

    /// <summary>The cells it takes from the water when it holds it back, along its own axes.</summary>
    public WaterCells Cells => new((uint)Long * 2, (uint)Short * 2, 1);

    /// <summary>It as the placement tool and the server's lists know a kind of object.</summary>
    public PropTemplate Template { get; } = new(Id, Name, FormattableString.Invariant($"Invisible wall {Long} × {Short} m{(Water ? ", holds water" : "")}"), InvisiblePieces.Category);
}

/// <summary>A number of half-metre cells each way, as the game keeps it in a <c>BlockWater</c> part.</summary>
internal readonly record struct WaterCells(uint X, uint Y, uint Z);

/// <summary>Shaper's own invisible walls and floors in the sizes a player picks (1.13.0): copies of the game's invisible wall, each with a
/// box of its own. Each size is there twice: water runs through the first ones, as they were released, and the others hold it back (1.14.0),
/// so what stands in a world stays what it was. A save names an object's template by its GUID and drops the objects of one it can't find, so every size is defined
/// at load, on the server and on every client, whether or not anyone uses it.</summary>
internal static class InvisiblePieces
{
    public const float Thickness = 0.5f;
    /// <summary>The Props list's category of every invisible wall, the game's too.</summary>
    public const string Category = "Invisible walls";
    /// <summary>The game's copies need this of Kiln.</summary>
    public const string Capability = "gamedata.template_clones";
    private const string Prefix = "KilnShaper_Invisible_";
    private const string WaterPrefix = Prefix + "Water_";
    // The game's part that keeps water out of the cells its box covers: its doors and the barriers of its water temples have it.
    private const string WaterPart = "BlockWater";
    private const string Base = "Collider_OpenWorld_Blocking";
    private const float BallRadius = 0.1f;

    private static readonly int[] sides = [1, 2, 3, 4, 6, 8, 12, 16, 24, 32];

    /// <summary>The sides a player can pick, in metres.</summary>
    public static IReadOnlyList<int> Sides { get; } = Array.AsReadOnly(sides);

    /// <summary>Every piece there is: one for each pair of sides, then the same again for those that hold water.</summary>
    public static IReadOnlyList<InvisiblePiece> All { get; } = Array.AsReadOnly(
        new[] { false, true }.SelectMany(water => sides.SelectMany(a => sides.Where(b => b <= a).Select(b => Make(a, b, water)))).ToArray());

    private static readonly Dictionary<Guid, InvisiblePiece> byId = All.ToDictionary(p => p.Id);
    private static readonly Dictionary<string, InvisiblePiece> byName = All.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);

    /// <summary>The two pictures of the Props list, each standing for every size: no templates of the game's, so nothing is ever placed
    /// as one of them.</summary>
    public static PropTemplate WallTile { get; } = Tile("Wall", "Invisible wall");
    public static PropTemplate FloorTile { get; } = Tile("Floor", "Invisible floor");

    public static bool IsTile(PropTemplate? template) => template is not null && (template.Id == WallTile.Id || template.Id == FloorTile.Id);

    /// <summary>One of Shaper's pieces or its two pictures, by the template's name.</summary>
    public static bool IsPieceName(string name) => name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>The size with these two sides, in either order; null when one of them isn't a side a player can pick.</summary>
    /// <param name="water">The one that holds water.</param>
    public static InvisiblePiece? Of(int one, int other, bool water = false) =>
        byName.GetValueOrDefault(NameOf(Math.Max(one, other), Math.Min(one, other), water));

    public static InvisiblePiece? Find(Guid id) => byId.GetValueOrDefault(id);
    public static InvisiblePiece? Find(string? name) => name is null ? null : byName.GetValueOrDefault(name);

    /// <summary>Which of <see cref="Sides"/> this side is; -1: none of them.</summary>
    public static int IndexOf(int side) => Array.IndexOf(sides, side);

    /// <summary>The side <paramref name="by"/> steps up or down from <paramref name="side"/>; the ends stay.</summary>
    public static int Step(int side, int by)
    {
        int at = 0;
        while (at < sides.Length - 1 && sides[at] < side) at++;
        return sides[(int)Math.Clamp((long)at + by, 0, sides.Length - 1)];
    }

    /// <summary>What a piece blocks, from its size alone: the game data of a copy may still show the box it was copied from.</summary>
    public static PropBody Body(InvisiblePiece piece) => PropBody.Box(piece.Half);

    public static PropModelBox ModelBox(InvisiblePiece piece) => new(-piece.Half, piece.Half, 1);

    private static readonly HashSet<Guid> taken = [];

    /// <summary>Kiln took at least one size at load. Whether the game then knows it is told once a world has loaded (<see cref="With"/>).</summary>
    public static bool Defined => taken.Count > 0;

    /// <summary>Tests: what defines a copy, in Kiln's place.</summary>
    internal static Action<GameDataClone>? DefineOverride { get; set; }

    /// <summary>Tests: as before <see cref="Define"/>.</summary>
    internal static void Forget()
    {
        taken.Clear();
        DefineOverride = null;
    }

    /// <summary>Defines every size (both halves, at load), always: a save may hold any of them, and the game drops the objects of one it
    /// doesn't know. So no question whether this Kiln can comes first, and one that fails doesn't stop the others.</summary>
    /// <param name="warn">The mod's log: one line when some or all couldn't be defined.</param>
    /// <returns>Whether Kiln took every size.</returns>
    public static bool Define(Action<string> warn)
    {
        taken.Clear();
        var define = DefineOverride ?? InKiln;
        string why = "";
        foreach (var piece in All)
        {
            try
            {
                define(Clone(piece));
                taken.Add(piece.Id);
            }
            catch (Exception e) when (e is not OutOfMemoryException) { why = e.Message; }
        }
        if (taken.Count < All.Count) warn(Missing(All.Count - taken.Count, why));
        return taken.Count == All.Count;
    }

    // No check first, on purpose: Kiln keeps a definition until a world loads and says itself when it can't.
#pragma warning disable KILN121
    private static void InKiln(GameDataClone clone) => Content.Templates.Define(clone);
#pragma warning restore KILN121

    /// <summary>The server's log line about sizes that aren't there: what that means for a world that holds them.</summary>
    internal static string Missing(int count, string why) =>
        $"Kiln Shaper: {count} of the {All.Count} invisible walls and floors aren't there ({why}). They aren't offered, and " +
        "any that stand in a world loaded now are missing from it and from its next save.";

    /// <summary>The copy of the game's invisible wall that is <paramref name="piece"/>.</summary>
    internal static GameDataClone Clone(InvisiblePiece piece)
    {
        const string group = "ColliderResourceComponent.colliders[0]";
        var clone = new GameDataClone { Guid = piece.Id, Name = piece.Name, Base = Base, AddComponents = piece.Water ? [WaterPart] : [] };
        void Set(string path, double value) => clone.Fields[$"{group}.{path}"] = JsonValue.Create(value);
        var half = piece.Half;
        // The box: all there is to it, around its own point.
        Set("dataArray[0].offset.x", 0);
        Set("dataArray[0].offset.y", 0);
        Set("dataArray[0].offset.z", 0);
        Set("dataArray[0].shape.halfSize.x", half.X);
        Set("dataArray[0].shape.halfSize.y", half.Y);
        Set("dataArray[0].shape.halfSize.z", half.Z);
        // The game's wall has a ball at its foot as well: small here, and inside the box.
        Set("dataArray[1].offset.x", 0);
        Set("dataArray[1].offset.y", 0);
        Set("dataArray[1].offset.z", 0);
        Set("dataArray[1].shape.radius", BallRadius);
        // The physics engine keeps shapes by this number.
        Set("joltObjects[0].hash", piece.Hash);
        if (!piece.Water) return clone;
        // The same box once more, in cells of half a metre from its own point: the water's own idea of what is in its way.
        void Water(string path, JsonNode value) => clone.Fields[$"{WaterPart}.{path}"] = value;
        Water("customColliderOffset.x", (double)-piece.Long);
        Water("customColliderOffset.y", (double)-piece.Short);
        Water("customColliderOffset.z", -(double)Thickness);
        Water("customColliderSize.x", piece.Cells.X);
        Water("customColliderSize.y", piece.Cells.Y);
        Water("customColliderSize.z", piece.Cells.Z);
        Water("isEnabled", true);
        return clone;
    }

    /// <summary>The server's template list with the pieces in it: Kiln's own gains a copy only once it reads the game's templates
    /// again. A size the game couldn't take is left out, and only that one.</summary>
    /// <param name="refused">Those sizes (<see cref="Refused"/>).</param>
    public static IReadOnlyList<TemplateInfo> With(IReadOnlyList<TemplateInfo> templates, IReadOnlyCollection<Guid>? refused = null) =>
        !Defined || templates.Count == 0 ? templates
            : [.. templates.Where(t => Find(t.Id) is null), .. Listed().Where(t => taken.Contains(t.Id) && refused?.Contains(t.Id) != true)];

    /// <summary>The sizes that didn't get into the game when its world loaded (its room for objects was full, say), and why.</summary>
    public static IReadOnlyDictionary<Guid, string> Refused(IEnumerable<GameDataDefinition> definitions) =>
        definitions.Where(d => d.Section == GameDataSection.Templates && d.State == "error" && Find(d.Guid) is not null)
            .GroupBy(d => d.Guid).ToDictionary(g => g.Key, g => g.First().Error ?? "no reason given");

    internal static IEnumerable<TemplateInfo> Listed() => All.Select(p =>
        new TemplateInfo(p.Id, p.Name, p.Template.DisplayName, TemplateKind.Other, false, false, false));

    private static string NameOf(int longer, int shorter, bool water) =>
        FormattableString.Invariant($"{(water ? WaterPrefix : Prefix)}{longer}x{shorter}");

    private static InvisiblePiece Make(int longer, int shorter, bool water)
    {
        string name = NameOf(longer, shorter, water);
        return new(longer, shorter, water, name, IdOf(name),
            // the name and the shape: a changed shape is another number
            Fnv(FormattableString.Invariant($"{name} box {longer / 2f} {shorter / 2f} {Thickness / 2} ball {BallRadius}")));
    }

    private static PropTemplate Tile(string kind, string words) => new(IdOf(Prefix + kind), Prefix + kind, words, Category);

    // The same GUID for a name on every machine, for ever.
    private static Guid IdOf(string name)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes("Kiln Shaper invisible piece " + name));
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x80); // a version 8 (made by rule) GUID
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes.AsSpan(0, 16), bigEndian: true);
    }

    private static uint Fnv(string text)
    {
        uint hash = 2166136261;
        foreach (byte b in Encoding.UTF8.GetBytes(text)) hash = unchecked((hash ^ b) * 16777619);
        return hash;
    }
}
