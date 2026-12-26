using System.Numerics;
using Kiln;
using KilnShaper.Props;
using Xunit;
using PropGeometry = KilnShaper.Props.PropGeometry;

namespace KilnShaper.Tests;

/// <summary>Shaper's invisible walls and floors: what never changes about them, how they are turned and where they go.</summary>
public sealed class InvisiblePiecesTests
{
    // A save names an object's template by its GUID and loses the object when no template has it: these may never change.
    private static readonly (string Name, string Id)[] Released =
    [
        ("KilnShaper_Invisible_1x1", "e7d00a67-c77b-8ebd-a035-c83a43c6bfb6"),
        ("KilnShaper_Invisible_2x1", "b774c6b0-d706-85f9-b053-abdc7ea984da"),
        ("KilnShaper_Invisible_2x2", "96b15cdc-6eb5-8700-9298-0c97560c12aa"),
        ("KilnShaper_Invisible_3x1", "fc453737-a56f-81c2-8f22-b29877f9b9b7"),
        ("KilnShaper_Invisible_3x2", "bba0a1a9-aa32-8a18-bffe-fcacfbc4477c"),
        ("KilnShaper_Invisible_3x3", "bd7504f2-66cc-89a4-a16d-95c56815ef23"),
        ("KilnShaper_Invisible_4x1", "515c6f6c-ee10-88ca-9aac-38a494a3dcb6"),
        ("KilnShaper_Invisible_4x2", "ca8e536c-0626-88d7-92a2-5b5a1ffaf6ad"),
        ("KilnShaper_Invisible_4x3", "1ee8eb54-694f-8e4f-953d-f1ba4ce9ecc8"),
        ("KilnShaper_Invisible_4x4", "d5a99a29-6b42-8b81-9f96-ba191877d543"),
        ("KilnShaper_Invisible_6x1", "bf918abf-70c0-81d6-add8-2101b232de92"),
        ("KilnShaper_Invisible_6x2", "85b3f849-04a6-8075-9249-8149c0d3765a"),
        ("KilnShaper_Invisible_6x3", "92919f2f-8a1d-8ab6-941e-951b1eb5ba8b"),
        ("KilnShaper_Invisible_6x4", "e55be498-c14c-84b4-8437-1246581b6bb7"),
        ("KilnShaper_Invisible_6x6", "d9b92922-0560-845a-96cf-f79597249eab"),
        ("KilnShaper_Invisible_8x1", "9eb5ea6f-f9d4-830a-b09d-767c85c9892d"),
        ("KilnShaper_Invisible_8x2", "593c8231-0cca-88c3-a550-745c5c883730"),
        ("KilnShaper_Invisible_8x3", "0ec93315-5dea-84a6-b1d6-c0cb3f4a0462"),
        ("KilnShaper_Invisible_8x4", "0482f1a6-565d-82c8-bb52-9401e0e1ff53"),
        ("KilnShaper_Invisible_8x6", "95e696f0-5afb-83aa-8a94-9ab8ae538f4c"),
        ("KilnShaper_Invisible_8x8", "170f2353-3e64-8087-b8b1-ffa412927951"),
        ("KilnShaper_Invisible_12x1", "fd9f1e16-5734-86cf-9598-47aa5aa3e253"),
        ("KilnShaper_Invisible_12x2", "25db4bc1-a94c-8587-b748-b2c6ba2e0e1b"),
        ("KilnShaper_Invisible_12x3", "9b926908-cac4-86a8-8df7-ed7890398370"),
        ("KilnShaper_Invisible_12x4", "22c85607-c550-890e-af3f-a5a602d77735"),
        ("KilnShaper_Invisible_12x6", "97ee020d-0aba-8e33-a3db-912398da058f"),
        ("KilnShaper_Invisible_12x8", "5d7b280d-dbb0-80f2-9b95-6fa5826d1f55"),
        ("KilnShaper_Invisible_12x12", "7dad5be4-82db-8a00-ac70-c8409eb98b6a"),
        ("KilnShaper_Invisible_16x1", "d0492d07-b5a2-8fd7-afd6-39c9c403d3be"),
        ("KilnShaper_Invisible_16x2", "880c7070-adba-8d8f-9acb-446455f16993"),
        ("KilnShaper_Invisible_16x3", "1b6c44e7-f4a7-807e-8d35-bb074f945e99"),
        ("KilnShaper_Invisible_16x4", "eb99e47e-49ba-8487-b3b3-ee85ead201df"),
        ("KilnShaper_Invisible_16x6", "8ed54b28-cdd5-809b-81bc-040fe724fb32"),
        ("KilnShaper_Invisible_16x8", "1f3c8bba-66a8-8166-8017-889f221bec6b"),
        ("KilnShaper_Invisible_16x12", "ff4b8f3a-1473-8b0d-b667-c5b5d39deaec"),
        ("KilnShaper_Invisible_16x16", "b43e5688-1bfb-87cb-ad8f-a1a42a48864a"),
        ("KilnShaper_Invisible_24x1", "bc4965fe-350d-8914-a2d1-a96ade6a5cc0"),
        ("KilnShaper_Invisible_24x2", "04123966-5693-862b-9145-262c31168cf9"),
        ("KilnShaper_Invisible_24x3", "6b1e28ce-a04d-86b6-9523-1b6a19fa5728"),
        ("KilnShaper_Invisible_24x4", "f2b3fe5c-3160-874d-8eed-6ddebf30cc87"),
        ("KilnShaper_Invisible_24x6", "4735b1a1-af7c-8bc1-a622-274ed2e6fe08"),
        ("KilnShaper_Invisible_24x8", "0a23c2c2-67d3-8965-8247-0d5691554eb2"),
        ("KilnShaper_Invisible_24x12", "df5a933f-ffc1-8e6c-bb65-738bc2ddf8cc"),
        ("KilnShaper_Invisible_24x16", "edcf0135-6071-8255-ae85-98a036ca2067"),
        ("KilnShaper_Invisible_24x24", "85957d89-a776-8b44-8b92-ac7d465200d3"),
        ("KilnShaper_Invisible_32x1", "131f12ed-7df5-808d-b3c3-27930372480b"),
        ("KilnShaper_Invisible_32x2", "c17cb4ab-5efd-891a-ac1c-02c613ea243c"),
        ("KilnShaper_Invisible_32x3", "0b3bf57e-0d44-8a3f-a172-b5bb60f5431b"),
        ("KilnShaper_Invisible_32x4", "65a44c06-86b5-84bd-a85d-153bd0547b3c"),
        ("KilnShaper_Invisible_32x6", "5225e149-c2eb-8f69-aebe-1d9e533663d9"),
        ("KilnShaper_Invisible_32x8", "e696eb9e-38c0-8d66-b3b1-29877be07412"),
        ("KilnShaper_Invisible_32x12", "f6e9e4c7-48f8-8e90-9eae-6a0145e47381"),
        ("KilnShaper_Invisible_32x16", "4c847f2c-2fc7-85bc-8425-58becc03a18d"),
        ("KilnShaper_Invisible_32x24", "63c036af-8f02-8dc1-92fe-bb5a7b7903a0"),
        ("KilnShaper_Invisible_32x32", "d46bf3ba-d712-8410-946f-99837dbab2e1"),
        // 1.14.0: those that hold water
        ("KilnShaper_Invisible_Water_1x1", "bf9792fc-bb19-8c72-82fc-5ab920878a19"),
        ("KilnShaper_Invisible_Water_2x1", "f696bd7e-d16f-817a-ada6-0bb6813fe9c1"),
        ("KilnShaper_Invisible_Water_2x2", "8f196029-1fee-8092-9019-bbf88c0ab969"),
        ("KilnShaper_Invisible_Water_3x1", "f4a663c3-93af-8cae-858a-a7188cf68219"),
        ("KilnShaper_Invisible_Water_3x2", "9d65841b-08a0-8d60-bf68-572b19ce7dc4"),
        ("KilnShaper_Invisible_Water_3x3", "cdec0662-9802-8b01-92b2-c25e06410abd"),
        ("KilnShaper_Invisible_Water_4x1", "b57b0a03-1f5e-8c8e-b99c-f2709cc8dcdb"),
        ("KilnShaper_Invisible_Water_4x2", "66fcf476-4cc8-8d5e-a86b-68c67be390c5"),
        ("KilnShaper_Invisible_Water_4x3", "d06c78a7-e2bb-8a72-88d5-d93891da16b0"),
        ("KilnShaper_Invisible_Water_4x4", "954492cf-6894-899a-b831-1e96e93b365f"),
        ("KilnShaper_Invisible_Water_6x1", "71fe946b-623f-811f-9da8-cd000b7156fc"),
        ("KilnShaper_Invisible_Water_6x2", "6eaaaa23-b2ce-857b-990d-a9e8592aa933"),
        ("KilnShaper_Invisible_Water_6x3", "85cdfe33-2095-80ae-b2cd-96eba45bd9c4"),
        ("KilnShaper_Invisible_Water_6x4", "8a28359d-ad38-8440-b856-42c8259121cc"),
        ("KilnShaper_Invisible_Water_6x6", "ca8c38f6-0520-8ace-9eca-b966c7f2ac0f"),
        ("KilnShaper_Invisible_Water_8x1", "de09b134-3ccd-86c9-9bb4-e1f540fa1eef"),
        ("KilnShaper_Invisible_Water_8x2", "833e4846-6b79-8e6b-bb32-f28abc6f94f1"),
        ("KilnShaper_Invisible_Water_8x3", "711b7690-5115-8745-8e14-28ec16ff9dc7"),
        ("KilnShaper_Invisible_Water_8x4", "c2edb6fb-4b06-8a78-be9f-4e438591e3e5"),
        ("KilnShaper_Invisible_Water_8x6", "e867637a-656d-8274-b41c-eb198ecac873"),
        ("KilnShaper_Invisible_Water_8x8", "5bb46117-85ac-84b5-a102-994ca5466ae6"),
        ("KilnShaper_Invisible_Water_12x1", "7b6dbd0e-dab8-8c97-95b0-8eb6bd3103ee"),
        ("KilnShaper_Invisible_Water_12x2", "a75254d7-3e41-8014-b433-30c35e178116"),
        ("KilnShaper_Invisible_Water_12x3", "d69b05d6-56d2-800f-8bfb-a7f97e13f8fd"),
        ("KilnShaper_Invisible_Water_12x4", "087f74ad-6e71-8b55-a7b2-91fb63b6ab05"),
        ("KilnShaper_Invisible_Water_12x6", "031d95a9-9bb8-8b72-8c99-06b0de14c121"),
        ("KilnShaper_Invisible_Water_12x8", "0a2a3085-834f-8ffb-8791-1d8fde2c6dc4"),
        ("KilnShaper_Invisible_Water_12x12", "01b4b128-b1c8-80f1-959f-ec16c6cc9150"),
        ("KilnShaper_Invisible_Water_16x1", "11d22c0f-9d7a-8db4-b156-bfed7b8e26be"),
        ("KilnShaper_Invisible_Water_16x2", "fc45126b-bdab-8f17-964e-70f9310408aa"),
        ("KilnShaper_Invisible_Water_16x3", "e8b34fb9-92ee-83d5-852a-e321e9ae7f75"),
        ("KilnShaper_Invisible_Water_16x4", "83f8dfe9-cd38-8b95-9ff0-e674fa885c97"),
        ("KilnShaper_Invisible_Water_16x6", "e1b815fd-a0f9-8873-a301-68474a28558b"),
        ("KilnShaper_Invisible_Water_16x8", "f789d361-65f7-80c4-b969-458ffffeafca"),
        ("KilnShaper_Invisible_Water_16x12", "076fc738-0ca9-8eec-9b5e-4abe30097c86"),
        ("KilnShaper_Invisible_Water_16x16", "ed23b7fe-1a8d-82d8-98e9-a6aa35043171"),
        ("KilnShaper_Invisible_Water_24x1", "b3449b45-e40f-86b5-bbc4-5e797583ad5c"),
        ("KilnShaper_Invisible_Water_24x2", "3ab2ba51-bd44-889f-9606-1c4144c16d8c"),
        ("KilnShaper_Invisible_Water_24x3", "f9543dbd-bd57-8718-b76b-e5215562a533"),
        ("KilnShaper_Invisible_Water_24x4", "44fbe209-b7d8-8908-98a1-5cea169099dd"),
        ("KilnShaper_Invisible_Water_24x6", "fa114bb0-529d-83a3-8c65-68ec8e01c0ed"),
        ("KilnShaper_Invisible_Water_24x8", "fb5d948f-c879-8507-be30-c8e464cb2145"),
        ("KilnShaper_Invisible_Water_24x12", "72dabd50-529c-8a17-927f-f000a370437d"),
        ("KilnShaper_Invisible_Water_24x16", "78679d26-5451-8400-b019-db30e4801405"),
        ("KilnShaper_Invisible_Water_24x24", "8f6a5ba8-ece1-801f-ab58-e184ade09ed1"),
        ("KilnShaper_Invisible_Water_32x1", "f46a2cc8-f6a2-8529-b97e-40ccc23fa97f"),
        ("KilnShaper_Invisible_Water_32x2", "61294a93-1a28-8222-8a04-7208e7b9a2fd"),
        ("KilnShaper_Invisible_Water_32x3", "d101c8f7-6025-87b3-825c-7c7841c88b77"),
        ("KilnShaper_Invisible_Water_32x4", "04551361-0ddd-87c5-a75a-44037f0948ac"),
        ("KilnShaper_Invisible_Water_32x6", "d177a859-f805-8511-8901-8ad81c2d6c44"),
        ("KilnShaper_Invisible_Water_32x8", "2f0eba0b-f0d7-8c32-82c5-f1d8c00cea55"),
        ("KilnShaper_Invisible_Water_32x12", "4e4610a7-04bb-8b44-a075-c70d9825e1fb"),
        ("KilnShaper_Invisible_Water_32x16", "5119d24e-4527-84a1-8da1-e5af0763e186"),
        ("KilnShaper_Invisible_Water_32x24", "ec45e9e0-338c-87b6-b196-c9f049614269"),
        ("KilnShaper_Invisible_Water_32x32", "8f7f1dbf-7489-80bd-a399-654142895ec1"),
    ];

    [Fact]
    public void The_names_and_guids_never_change()
    {
        Assert.Equal(Released.Select(r => (r.Name, Guid.Parse(r.Id))).OrderBy(r => r.Name, StringComparer.Ordinal),
            InvisiblePieces.All.Select(p => (p.Name, p.Id)).OrderBy(r => r.Name, StringComparer.Ordinal));
    }

    [Fact]
    public void There_is_a_piece_for_every_pair_of_sides_and_one_that_holds_water_and_each_has_its_own_number_for_the_physics()
    {
        Assert.Equal([1, 2, 3, 4, 6, 8, 12, 16, 24, 32], InvisiblePieces.Sides);
        Assert.Equal(110, InvisiblePieces.All.Count);
        Assert.All(InvisiblePieces.All, p => Assert.True(p.Long >= p.Short));
        Assert.Equal(110, InvisiblePieces.All.Select(p => p.Hash).Distinct().Count());
        // the physics engine keeps a shape by its number: a released size keeps both
        Assert.Equal(InvisiblePieces.Of(4, 3)!.Hash, InvisiblePieces.Of(3, 4)!.Hash);
        Assert.Equal(new Vector3(2, 1.5f, .25f), InvisiblePieces.Of(3, 4)!.Half);
    }

    [Fact]
    public void Sides_are_picked_in_either_order_and_step_through_the_ones_there_are()
    {
        var piece = InvisiblePieces.Of(3, 4)!;
        Assert.Same(piece, InvisiblePieces.Of(4, 3));
        Assert.Same(piece, InvisiblePieces.Find(piece.Id));
        Assert.Same(piece, InvisiblePieces.Find("kilnshaper_invisible_4X3"));
        Assert.Null(InvisiblePieces.Of(5, 1));
        var water = InvisiblePieces.Of(3, 4, water: true)!;
        Assert.Equal((4, 3, true, "KilnShaper_Invisible_Water_4x3"), (water.Long, water.Short, water.Water, water.Name));
        Assert.Same(water, InvisiblePieces.Find(water.Id));
        Assert.False(piece.Water);
        Assert.True(PropCatalogue.IsWall(water.Name));
        Assert.Null(InvisiblePieces.Find("Collider_OpenWorld_Blocking"));
        Assert.Null(InvisiblePieces.Find(InvisiblePieces.WallTile.Id)); // a picture is no template
        Assert.Equal(6, InvisiblePieces.Step(4, 1));
        Assert.Equal(1, InvisiblePieces.Step(1, -1));
        Assert.Equal(32, InvisiblePieces.Step(32, 3));
        Assert.Equal(8, InvisiblePieces.Step(3, 3));
        Assert.True(PropCatalogue.IsWall(piece.Name));
        Assert.True(PropCatalogue.IsWall(InvisiblePieces.FloorTile.Name));
    }

    [Fact]
    public void A_piece_is_the_game_s_invisible_wall_with_its_own_box()
    {
        var piece = InvisiblePieces.Of(8, 2)!;
        var clone = InvisiblePieces.Clone(piece);
        Assert.Equal((piece.Id, "KilnShaper_Invisible_8x2", "Collider_OpenWorld_Blocking"), (clone.Guid, clone.Name, clone.Base));
        const string group = "ColliderResourceComponent.colliders[0]";
        double At(string path) => clone.Fields[$"{group}.{path}"]!.GetValue<double>();
        foreach (var axis in new[] { "x", "y", "z" })
        {
            Assert.Equal(0, At($"dataArray[0].offset.{axis}"));
            Assert.Equal(0, At($"dataArray[1].offset.{axis}"));
        }
        Assert.Equal((4, 1, .25), (At("dataArray[0].shape.halfSize.x"), At("dataArray[0].shape.halfSize.y"), At("dataArray[0].shape.halfSize.z")));
        Assert.Equal(.1, At("dataArray[1].shape.radius"), 5);
        Assert.Equal(piece.Hash, At("joltObjects[0].hash"));
        // as it was released: water runs through what stands in a world
        Assert.Empty(clone.AddComponents);
        Assert.DoesNotContain(clone.Fields, f => f.Key.Contains("Water", StringComparison.Ordinal));
    }

    [Fact]
    public void One_that_holds_water_is_the_same_wall_with_the_game_s_part_for_that_over_the_same_box()
    {
        var piece = InvisiblePieces.Of(8, 2, water: true)!;
        var (clone, plain) = (InvisiblePieces.Clone(piece), InvisiblePieces.Clone(InvisiblePieces.Of(8, 2)!));
        Assert.Equal((piece.Id, "KilnShaper_Invisible_Water_8x2", "Collider_OpenWorld_Blocking"), (clone.Guid, clone.Name, clone.Base));
        Assert.Equal(["BlockWater"], clone.AddComponents);
        foreach (var (path, value) in plain.Fields.Where(f => !f.Key.EndsWith(".hash", StringComparison.Ordinal))) Assert.Equal(value!.ToJsonString(), clone.Fields[path]!.ToJsonString());
        string At(string path) => clone.Fields["BlockWater." + path]!.ToJsonString();
        // cells of half a metre, from the piece's middle
        Assert.Equal(("-8", "-2", "-0.5"), (At("customColliderOffset.x"), At("customColliderOffset.y"), At("customColliderOffset.z")));
        Assert.Equal(("16", "4", "1"), (At("customColliderSize.x"), At("customColliderSize.y"), At("customColliderSize.z")));
        Assert.Equal("true", At("isEnabled"));
    }

    [Fact]
    public void Every_size_is_defined_and_one_that_fails_leaves_only_itself_out()
    {
        try
        {
            var made = new List<string>();
            var warned = new List<string>();
            InvisiblePieces.DefineOverride = clone => made.Add(clone.Name);
            Assert.True(InvisiblePieces.Define(warned.Add));
            Assert.True(InvisiblePieces.Defined);
            Assert.Equal(110, made.Count);
            Assert.Empty(warned);

            made.Clear();
            InvisiblePieces.DefineOverride = clone =>
            {
                if (clone.Name == "KilnShaper_Invisible_8x2") throw new InvalidOperationException("no room");
                made.Add(clone.Name);
            };
            Assert.False(InvisiblePieces.Define(warned.Add));
            Assert.True(InvisiblePieces.Defined);
            Assert.Equal(109, made.Count); // a save may hold any of them
            string line = Assert.Single(warned);
            Assert.Contains("1 of the 110", line);
            Assert.Contains("no room", line);
            var listed = InvisiblePieces.With([Theirs]);
            Assert.Equal(110, listed.Count); // the chair and the other 109
            Assert.DoesNotContain(listed, t => t.Id == InvisiblePieces.Of(8, 2)!.Id);
        }
        finally { InvisiblePieces.Forget(); }
    }

    private static readonly TemplateInfo Theirs = new(PropsCatalogueTests.ChairId, "Prop_Chair", "Chair", TemplateKind.Prop, true, true);

    private static GameDataDefinition Told(Guid id, string state, string? error = null) =>
        new(GameDataSection.Templates, id, 0, "", "", state, "KilnShaper", null, false, error, [], "{}");

    /// <summary>Kiln tells only once a world has loaded that the game had no room for one.</summary>
    [Fact]
    public void A_size_the_game_had_no_room_for_is_left_out_and_no_other()
    {
        try
        {
            InvisiblePieces.DefineOverride = _ => { };
            InvisiblePieces.Define(_ => { });
            Guid full = InvisiblePieces.Of(32, 32)!.Id, fine = InvisiblePieces.Of(1, 1)!.Id;
            var refused = InvisiblePieces.Refused([Told(full, "error", "the table is full"), Told(fine, "registered"),
                Told(InvisiblePieces.Of(2, 1)!.Id, "pending"), Told(Guid.NewGuid(), "error", "another mod's")]);
            Assert.Equal((full, "the table is full"), (Assert.Single(refused).Key, refused[full]));
            var listed = InvisiblePieces.With([Theirs], [.. refused.Keys]);
            Assert.Equal(110, listed.Count);
            Assert.DoesNotContain(listed, t => t.Id == full);
            Assert.Contains(listed, t => t.Id == fine);
        }
        finally { InvisiblePieces.Forget(); }
    }

    [Fact]
    public void Where_Kiln_can_t_copy_templates_nothing_is_offered_and_one_line_says_so()
    {
        InvisiblePieces.Forget();
        var warned = new List<string>();
        Assert.False(InvisiblePieces.Define(warned.Add));
        Assert.False(InvisiblePieces.Defined);
        Assert.Contains("110 of the 110", Assert.Single(warned));
        IReadOnlyList<TemplateInfo> theirs = [new(PropsCatalogueTests.ChairId, "Prop_Chair", "Chair", TemplateKind.Prop, true, true)];
        Assert.Same(theirs, InvisiblePieces.With(theirs));
    }

    [Fact]
    public void The_server_s_template_list_has_every_size_once()
    {
        try
        {
            InvisiblePieces.DefineOverride = _ => { };
            InvisiblePieces.Define(_ => { });
            var one = InvisiblePieces.Of(4, 3)!;
            // Kiln's list, once it has read the game's templates again, names a copy too
            TemplateInfo chair = new(PropsCatalogueTests.ChairId, "Prop_Chair", "Chair", TemplateKind.Prop, true, true);
            var all = InvisiblePieces.With([chair, new(one.Id, one.Name, "made up", TemplateKind.Other, false, false)]);
            Assert.Equal(111, all.Count);
            Assert.Equal("Invisible wall 4 × 3 m", Assert.Single(all, t => t.Id == one.Id).DisplayName);
            Assert.Empty(InvisiblePieces.With([])); // still loading
        }
        finally { InvisiblePieces.Forget(); }
    }

    // ---- how a piece is turned and where it goes ----

    private static readonly InvisiblePiece Four = InvisiblePieces.Of(4, 2)!;
    private static readonly PieceSides Wide = new(4, 2), Tall = new(2, 4);

    private static Quaternion Player(double yaw, double pitch = 0, double roll = 0) => PropGeometry.Rotation(yaw, pitch, roll, false);

    private static void Same(Vector3 expected, Vector3 actual) =>
        Assert.True((expected - actual).Length() < 1e-4f, $"expected {expected}, got {actual}");

    [Fact]
    public void The_longer_second_side_is_a_quarter_turn_about_the_piece_s_own_thickness()
    {
        // standing, facing the player's yaw: the long side (its X) stands up
        var turned = PiecePlacing.Turned(Player(90), 1);
        Same(Vector3.UnitY, Vector3.Transform(Vector3.UnitX, turned));
        Same(Vector3.Transform(Vector3.UnitZ, Player(90)), Vector3.Transform(Vector3.UnitZ, turned));
        // lying flat: the long side runs along Z
        turned = PiecePlacing.Turned(Player(0, 90), 1);
        Same(Vector3.UnitZ, Vector3.Abs(Vector3.Transform(Vector3.UnitX, turned)));
        Assert.True(PiecePlacing.Flat(turned));
        Assert.False(PiecePlacing.Flat(Player(45, 0, 30)));
        Assert.Equal(Player(15), PiecePlacing.Turned(Player(15), 0));
    }

    [Theory]
    [InlineData(0, 0, 0, false, 4, 2, 0)]
    [InlineData(90, 0, 0, false, 4, 2, 0)]
    [InlineData(0, 90, 0, true, 4, 2, 0)]
    [InlineData(30, 0, 0, false, 4, 2, 0)]
    public void A_turned_piece_s_width_and_height_are_read_back(double yaw, double pitch, double roll, bool flat, int width, int second, int quarters)
    {
        var read = PiecePlacing.Read(Player(yaw, pitch, roll), Four);
        Assert.Equal((flat, new PieceSides(width, second), quarters), read);
    }

    [Fact]
    public void A_piece_on_its_short_side_reads_as_tall_or_long()
    {
        Assert.Equal((false, Tall, 1), PiecePlacing.Read(PiecePlacing.Turned(Player(45), 1), Four));
        Assert.Equal((true, Tall, 1), PiecePlacing.Read(PiecePlacing.Turned(Player(0, 90), 1), Four));
        // a square has no second way
        Assert.Equal(0, PiecePlacing.Read(PiecePlacing.Turned(Player(0), 1), InvisiblePieces.Of(4, 4)!).Quarters);
        Assert.Equal(Wide, PiecePlacing.Read(Player(180), Four).Sides);
    }

    private static readonly WorldPosition Spot = new(10.1, 20.2, 30.3);

    private static WorldPosition Middle(Vector3? normal, Quaternion turn, double lift = 0, bool grid = false) =>
        PiecePlacing.Middle(new(Spot, normal), turn, Four.Half, lift, grid ? new WorldPosition(0, 0, 0) : null, .5);

    private static void At(double x, double y, double z, WorldPosition got)
    {
        Assert.Equal(x, got.X, 3);
        Assert.Equal(y, got.Y, 3);
        Assert.Equal(z, got.Z, 3);
    }

    [Fact]
    public void A_piece_stands_on_the_ground_hangs_under_a_ceiling_and_touches_a_wall()
    {
        // a wall 4 wide and 2 high, half a metre thick
        At(10.1, 21.2, 30.3, Middle(Vector3.UnitY, Player(0)));
        At(10.1, 21.2, 30.3, Middle(null, Player(0))); // in the air: its lowest point at the spot
        At(10.1, 19.2, 30.3, Middle(-Vector3.UnitY, Player(0)));
        At(10.1, 21.2, 30.55, Middle(Vector3.UnitZ, Player(0))); // flat against a face
        At(8.1, 21.2, 30.3, Middle(-Vector3.UnitX, Player(0))); // its end against a face
        // lifted by the tool's height, wherever it is
        At(10.1, 22.7, 30.3, Middle(Vector3.UnitY, Player(0), lift: 1.5));
        // laid flat: a floor on the ground and under a ceiling
        At(10.1, 20.45, 30.3, Middle(Vector3.UnitY, Player(0, 90)));
        At(10.1, 19.95, 30.3, Middle(-Vector3.UnitY, Player(0, 90)));
    }

    [Fact]
    public void On_the_grid_a_straight_piece_s_faces_lie_on_the_cells_and_a_turned_one_s_spot_does()
    {
        // lowest corner 8.1, 20.2, 30.05 goes to 8, 20, 30
        At(10, 21, 30.25, Middle(Vector3.UnitY, Player(0), grid: true));
        At(10.25, 21, 30.5, Middle(Vector3.UnitY, Player(90), grid: true));
        At(10, 22, 30.25, Middle(Vector3.UnitY, Player(0), lift: 1, grid: true));
        // turned by 45 degrees there are no faces to put on the grid: the spot goes on it, as any prop's
        At(10, 21, 30.5, Middle(Vector3.UnitY, Player(45), grid: true));
    }
}
