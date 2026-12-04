using System.Numerics;
using Kiln;
using KilnShaper.Props;
using Xunit;

namespace KilnShaper.Tests;

public sealed class PropsHammerTests
{
    [Fact]
    public void Cursor_exists_only_while_a_hammer_is_held_in_shaper_mode()
    {
        var host = new CursorFake();
        using var controller = new PropHammerCursor(host);
        controller.Update(false, true, 1, default, Vector3.UnitY);
        Assert.Equal(0, host.Begins);
        controller.Update(true, true, 1, new(1, 2, 3), Vector3.UnitY);
        controller.Update(true, true, 1, new(4, 5, 6), Vector3.UnitY);
        Assert.Equal(1, host.Begins);
        Assert.Equal(new WorldPosition(4, 5, 6), host.Latest!.Target);
        controller.Update(true, false, 1, default, Vector3.UnitY);
        Assert.Equal(1, host.Ends);
    }

    [Fact]
    public void Cursor_releases_on_world_change_death_menu_unload_and_native_end()
    {
        var host = new CursorFake();
        var controller = new PropHammerCursor(host);
        controller.Update(true, true, 1, default, Vector3.UnitY);
        controller.Update(true, true, 2, default, Vector3.UnitY);
        Assert.Equal(1, host.Ends);
        host.Latest!.Active = false;
        controller.Update(true, true, 2, default, Vector3.UnitY);
        Assert.Equal(3, host.Begins);
        controller.Update(false, true, 2, default, Vector3.UnitY);
        Assert.Equal(3, host.Ends);
        controller.Update(true, true, 2, default, Vector3.UnitY);
        controller.Dispose();
        Assert.Equal(4, host.Ends);
        controller.Update(true, true, 2, default, Vector3.UnitY);
        Assert.Equal(4, host.Begins);
    }

    [Fact]
    public void Refused_begin_and_invalid_target_leave_no_session()
    {
        var host = new CursorFake { Refuse = true };
        using var controller = new PropHammerCursor(host);
        controller.Update(true, true, 1, default, Vector3.UnitY);
        Assert.False(controller.Active);
        Assert.Equal(1, host.Ends);
        host.Refuse = false;
        Assert.Throws<ArgumentException>(() => controller.Update(true, true, 1, default, Vector3.Zero));
        Assert.False(controller.Active);
    }

    [Fact]
    public void Losing_the_cursor_service_releases_the_active_session()
    {
        var host = new CursorFake();
        using var controller = new PropHammerCursor(host);
        controller.Update(true, true, 1, default, Vector3.UnitY);
        host.Available = false;
        controller.Update(true, true, 1, default, Vector3.UnitY);
        Assert.False(controller.Active);
        Assert.Equal(1, host.Ends);
    }

    [Fact]
    public void Material_switch_clear_disconnect_timeout_world_stop_and_unload_release_leases()
    {
        var backend = new MaterialsFake();
        var now = DateTimeOffset.UnixEpoch;
        using var leases = new PropHammerMaterials(backend, () => now);
        Assert.True(leases.Set(new(1), 5).Ok);
        Assert.True(leases.Set(new(1), 6).Ok);
        Assert.Single(backend.Active);
        leases.Clear(new(1));
        Assert.Empty(backend.Active);
        leases.Set(new(1), 5);
        leases.Leave(new(1));
        Assert.Empty(backend.Active);
        leases.Set(new(2), 5);
        now += TimeSpan.FromSeconds(4);
        leases.Sweep();
        Assert.Empty(backend.Active);
        leases.Set(new(3), 5);
        leases.Reset();
        Assert.Empty(backend.Active);
        leases.Set(new(4), 5);
        leases.Dispose();
        Assert.Empty(backend.Active);
        Assert.False(leases.Set(new(4), 5).Ok);
    }

    [Fact]
    public void Invalid_or_undefined_materials_and_unavailable_service_are_refused()
    {
        var backend = new MaterialsFake();
        using var leases = new PropHammerMaterials(backend, () => DateTimeOffset.UnixEpoch);
        Assert.False(leases.Set(new(1), 0).Ok);
        Assert.False(leases.Set(new(1), 256).Ok);
        Assert.False(leases.Set(EntityId.None, 5).Ok);
        backend.Available = false;
        Assert.False(leases.Set(new(1), 5).Ok);
        Assert.Empty(backend.Active);
    }

    private sealed class CursorFake : IPropCursorHost
    {
        public int Begins, Ends;
        public bool Refuse;
        public CursorSession? Latest;
        public bool Available { get; set; } = true;
        public IPropCursorSession Begin() { Begins++; return Latest = new CursorSession(this) { Active = !Refuse }; }
        public sealed class CursorSession(CursorFake host) : IPropCursorSession
        {
            public bool Active { get; set; } = true;
            public WorldPosition Target;
            public bool SetTarget(WorldPosition target, Vector3 normal) { Target = target; return Active; }
            public void Dispose() { host.Ends++; Active = false; }
        }
    }

    private sealed class MaterialsFake : IPropHammerMaterialHost
    {
        public bool Available { get; set; } = true;
        public Dictionary<EntityId, int> Active = [];
        public PropActionResult Set(EntityId player, int material) { Active[player] = material; return PropActionResult.Done(); }
        public void Clear(EntityId player) => Active.Remove(player);
    }
}
