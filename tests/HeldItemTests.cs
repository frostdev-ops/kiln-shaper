using Kiln;
using KilnShaper.Protocol;
using KilnShaper.Tools;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>s6-adopt item 2: the client reads its own hand (Kiln 32.17's <c>GameInput.HeldItem</c>) for the Shaper Wand and
/// the Shaper Brush; the server's poll stays only for a client whose game input can't read it.</summary>
[Collection(HeldBrushCollection.Name)]
public sealed class HeldItemTests : IDisposable
{
    private static readonly ItemId Wand = new(42), Brush = new(77), Torch = new(5);
    private static readonly EntityId Ada = new(3), Bob = new(4);

    public HeldItemTests()
    {
        ShaperWandItem.Use(Wand);
        ShaperBrushItem.Item.Use(Brush);
    }

    public void Dispose()
    {
        ShaperWandItem.Forget();
        ShaperBrushItem.Item.Forget();
    }

    [Fact]
    public void The_hand_read_source_follows_the_held_item_at_once()
    {
        ItemId? held = Wand;
        bool inGame = true;
        using var source = new HandReadWandSource(() => held, () => inGame);
        Assert.True(source.ReadsHand);
        Assert.True(source.Held);
        Assert.False(source.BrushHeld);
        // switching on the hotbar: the very next read says so, no server round trip
        held = Brush;
        Assert.False(source.Held);
        Assert.True(source.BrushHeld);
        held = Torch;
        Assert.False(source.Held || source.BrushHeld);
        // nothing in the hand, or no fresh sample (a menu, a loading screen): neither
        held = null;
        Assert.False(source.Held || source.BrushHeld);
        held = Wand;
        inGame = false;
        Assert.False(source.Held || source.BrushHeld);
    }

    [Fact]
    public void The_client_reads_its_own_hand_where_game_input_can_and_falls_back_to_the_server_where_not()
    {
        using (var own = WandHeld.Create(gameInput: () => true, () => Wand, () => true))
        {
            Assert.True(own.ReadsHand);
            Assert.True(own.Held);
        }
        bool ready = false; // Kiln's game input is ready once there is a local player
        using var polled = WandHeld.Create(gameInput: () => ready, () => Wand, () => true);
        Assert.False(polled.ReadsHand);
        Assert.False(polled.Held); // no notice from the server yet
        ready = true;
        Assert.True(polled.ReadsHand);
        Assert.True(polled.Held);
    }

    [Fact]
    public void Hello_says_whether_the_client_reads_its_own_hand_and_an_older_hello_reads_as_no()
    {
        foreach (bool reads in new[] { false, true })
        {
            var w = new NetWriter();
            new ShaperHello(ShaperProtocol.Version, "1.0.0", reads).Encode(w);
            var r = new NetReader(w.ToArray());
            var hello = ShaperHello.Decode(ref r);
            Assert.Equal(reads, hello.ReadsHand);
            Assert.Equal("1.0.0", hello.ModVersion);
        }
        var old = new NetWriter();
        old.VarInt(ShaperProtocol.Version).String("0.2.3"); // a 0.2.x client
        var reader = new NetReader(old.ToArray());
        var older = ShaperHello.Decode(ref reader);
        Assert.False(older.ReadsHand);
        Assert.Equal(1, older.Brushes); // it knows one brush
    }

    [Fact]
    public void Hello_says_how_many_brushes_the_client_knows()
    {
        var w = new NetWriter();
        new ShaperHello(ShaperProtocol.Version, "1.9.0", true, ShaperBrushItem.Count).Encode(w);
        var r = new NetReader(w.ToArray());
        Assert.Equal(8, ShaperHello.Decode(ref r).Brushes);
    }

    [Fact]
    public void The_hand_read_source_tells_which_brush_it_is()
    {
        ShaperBrushItem.Of(2).Use(new ItemId(102));
        try
        {
            ItemId? held = Brush;
            using var source = new HandReadWandSource(() => held, () => true);
            Assert.Equal(1, source.BrushNumber);
            held = new ItemId(102);
            Assert.Equal(2, source.BrushNumber);
            Assert.True(source.BrushHeld);
            held = Wand;
            Assert.Equal(0, source.BrushNumber);
        }
        finally { ShaperBrushItem.Of(2).Forget(); }
    }

    [Fact]
    public void The_client_says_hello_again_when_its_hand_reading_changes_so_the_server_never_stops_polling_a_hand_nobody_reads()
    {
        // review: the server stops polling a player whose hello said "I read my hand". If the client's game input stops
        // reading later in the same world (the capability goes off, no local player for a moment), the client falls back to
        // the server's word, which no longer comes: the wand would stay dead until the next world.
        var said = new HandSaid();
        Assert.False(said.Changed(true)); // no hello yet: the session's first hello says it
        Assert.True(said.Say(true));
        Assert.False(said.Changed(true));
        Assert.True(said.Changed(false)); // game input stopped reading: say so
        Assert.False(said.Say(false));
        Assert.False(said.Changed(false));
        Assert.True(said.Changed(true)); // and again when it reads once more
        said.Reset(); // a new world: the next hello is the first again
        Assert.False(said.Changed(false));
    }

    [Fact]
    public void The_server_polls_only_the_players_whose_client_can_t_read_its_hand()
    {
        var readers = new HandReaders();
        Assert.True(readers.Polled(Ada)); // no hello yet: as before
        readers.Said(Ada, readsHand: true);
        readers.Said(Bob, readsHand: false);
        Assert.False(readers.Polled(Ada));
        Assert.True(readers.Polled(Bob));
        // a new hello from another client on the same entity (reconnect) says again
        readers.Said(Ada, readsHand: false);
        Assert.True(readers.Polled(Ada));
        readers.Said(Ada, readsHand: true);
        readers.Forget(Ada);
        Assert.True(readers.Polled(Ada));
        readers.Said(Bob, readsHand: true);
        readers.Clear();
        Assert.True(readers.Polled(Bob));
    }
}
