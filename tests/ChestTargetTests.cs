using System.Numerics;
using Kiln;
using KilnShaper.Chests;
using Xunit;

namespace KilnShaper.Tests;

public sealed class ChestTargetTests
{
    private static PlacedProp Placed(string name, TemplateKind kind) =>
        new(new(13), Guid.NewGuid(), name, new(5, 2, 3), Quaternion.Identity, Vector3.One, 1001u, kind, PropFlags.Placed);

    [Theory]
    [InlineData("PLACEMENT_HELPER_T1_Animal_Farm_Goat", TemplateKind.Other, null)]
    [InlineData("Z_PLACEMENT_HELPER__Pet_Cat_01_dark", TemplateKind.Other, "")]
    [InlineData("custom_pet", TemplateKind.Other, "Animal")]
    [InlineData("custom_villager", TemplateKind.Prop, "Npc_Townsfolk")]
    [InlineData("young_goat", TemplateKind.Creature, null)]
    public void LivingTargetsAreRejectedBeforeReadingTheirInventory(string name, TemplateKind kind, string? family)
    {
        var prop = Placed(name, kind);
        int reads = 0;
        var target = KilnChestBackend.AsChest(prop, id =>
        {
            reads++;
            return new(id, true, 0, 1, 1, [], []);
        }, family == null ? null : id => id == prop.Template ? family : "");
        Assert.Null(target);
        Assert.Equal(0, reads);
    }

    [Fact]
    public void StorageStillRequiresAnInitializedNonPlayerInventoryWithRoom()
    {
        var prop = Placed("StorageChest", TemplateKind.Prop);
        var inventory = new InventoryContents(prop.Entity, true, 0, 1, 1, [], []);
        var target = KilnChestBackend.AsChest(prop, id => id == inventory.Entity ? inventory : null, _ => "None");
        Assert.Equal(new ChestTarget(prop.Entity, prop.DisplayName, prop.Position), target);
        Assert.Null(KilnChestBackend.AsChest(prop, _ => null, null));
        Assert.Null(KilnChestBackend.AsChest(prop, _ => inventory with { Initialized = false }, null));
        Assert.Null(KilnChestBackend.AsChest(prop, _ => inventory with { SetupFlags = 1 }, null));
        Assert.Null(KilnChestBackend.AsChest(prop, _ => inventory with { SetupFlags = 2 }, null));
        Assert.Null(KilnChestBackend.AsChest(prop, _ => inventory with { AvailableSlots = 0 }, null));
    }
}
