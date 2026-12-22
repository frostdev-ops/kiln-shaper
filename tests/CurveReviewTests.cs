using Kiln;
using KilnShaper.Adapters;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Selections;
using KilnShaper.Server;
using Xunit;
using CoreCurve = KilnShaper.Core.Selections.Curve;
using CoreCurveSection = KilnShaper.Core.Selections.CurveSection;
using SCellPos = KilnShaper.Core.CellPos;

namespace KilnShaper.Tests;

/// <summary>s7-curve review: the protocol bump (an old client hears "update on both sides", not a decode error), the size
/// check on a curve a client sends whole, and the rate of curve edits.</summary>
public sealed class CurveReviewTests
{
    private readonly ClipboardFixture f = new();
    private uint id = 5000;

    public CurveReviewTests() => CoreSelection.Register();

    private Task<OperationOutcome> Send(EntityId player, string op, SelectionWire? selection, ShaperArgs? args = null) =>
        f.Pipe.Submit(new ShaperCaller(player, "player"), new ShaperRequest(++id, op, selection, args ?? new ShaperArgs(), RequestFlags.None));

    // ---- protocol ----

    [Fact]
    public void The_protocol_is_bumped_for_curves_but_the_channel_stays_reachable()
    {
        // An old (version 1) client can't read a curve: the protocol number moves on. The channel's own version doesn't, so
        // an old client still reaches the server and hears why, instead of silently missing the channel.
        Assert.Equal(2, ShaperProtocol.Version);
        Assert.Equal("1", ShaperProtocol.ChannelVersion);
        Assert.Contains("on the server and", ShaperProtocol.MismatchText);
        Assert.Contains("a different version of Kiln Shaper", ShaperProtocol.MismatchText);
    }

    [Fact]
    public async Task A_client_on_another_protocol_is_refused_in_plain_words_and_gets_no_selection()
    {
        var old = new EntityId(41);
        f.Permissions.Grant(old, ShaperNodes.Admin);
        f.Pipe.StateOf(old).Protocol = 1;
        int before = f.Replies.Selections.Count;
        var r = await Send(old, "curve", null, new ShaperArgs().Set(ShaperArgs.PositionalKey(0), "add").Set("pos", "1,2,3"));
        Assert.Equal(RefusalCode.ProtocolMismatch, r.Code);
        Assert.Equal(ShaperProtocol.MismatchText, r.Text);
        Assert.Null(f.Pipe.StateOf(old).Selection);
        Assert.Equal(before, f.Replies.Selections.Count);

        // The same version, or a player who never said hello (a typed command without the mod), still works.
        f.Pipe.StateOf(old).Protocol = ShaperProtocol.Version;
        Assert.True((await Send(old, "curve", null, new ShaperArgs().Set(ShaperArgs.PositionalKey(0), "add").Set("pos", "1,2,3"))).Ok);
        var vanilla = new EntityId(42);
        f.Permissions.Grant(vanilla, ShaperNodes.Admin);
        Assert.True((await Send(vanilla, "pos1", null, new ShaperArgs().Set(ShaperArgs.PositionalKey(0), "1,2,3"))).Ok);
    }

    [Fact]
    public void A_client_told_another_protocol_shows_the_update_words()
    {
        var full = ShaperGrant.None with { CanUse = true, Text = "" };
        var mismatched = ShaperProtocol.ClientGrant(new ShaperWelcome(1, full));
        Assert.False(mismatched.CanUse);
        Assert.Equal(ShaperProtocol.MismatchText, mismatched.Text);
        Assert.Same(full, ShaperProtocol.ClientGrant(new ShaperWelcome(ShaperProtocol.Version, full)));
    }

    // ---- server authority ----

    [Fact]
    public async Task A_whole_curve_sent_by_a_client_is_size_checked_before_it_is_counted()
    {
        var builder = new EntityId(77);
        f.Permissions.Grant(builder, ShaperNodes.Use);
        f.Settings.Builder.MaxSelectionCells = 2000;
        // A thick tube far over 4 x the limit: //curve would refuse it; sent whole with sel (or any op) it must be too.
        var curve = CoreCurve.Create([new(new SCellPos(0, 0, 0)), new(new SCellPos(400, 0, 0))], CoreCurveSection.Round, radius: 20);
        Assert.True(curve.EstimatedCells > 4 * 2000);
        var wire = CoreSelection.FromCurve(curve).ToWire();
        var r = await Send(builder, "sel", wire);
        Assert.Equal(RefusalCode.TooLarge, r.Code);
        Assert.Null(f.Pipe.StateOf(builder).Selection);
        Assert.Equal(RefusalCode.TooLarge, (await Send(builder, "set", wire, new ShaperArgs().Set(ShaperArgs.PositionalKey(0), "9"))).Code);

        // A small one is fine.
        var small = CoreCurve.Create([new(new SCellPos(0, 0, 0)), new(new SCellPos(20, 0, 0))], CoreCurveSection.Round, radius: 1);
        Assert.True((await Send(builder, "sel", CoreSelection.FromCurve(small).ToWire())).Ok);
    }

    [Fact]
    public async Task A_short_thick_curve_is_size_checked_with_its_ends_counted()
    {
        // perf-mod review: one r64 point is a ball of about 1.1 million cells; the plain estimate (length + 1 times the
        // cross-section) called it 13 thousand, so a builder with a 256k limit could hold it.
        var builder = new EntityId(79);
        f.Permissions.Grant(builder, ShaperNodes.Use);
        f.Settings.Builder.MaxSelectionCells = 262_144;
        var ball = CoreCurve.Create([new(new SCellPos(0, 0, 0))], CoreCurveSection.Round, radius: 64);
        Assert.True(ball.EstimatedCells < 4 * 262_144);
        var r = await Send(builder, "sel", CoreSelection.FromCurve(ball).ToWire());
        Assert.Equal(RefusalCode.TooLarge, r.Code);
        Assert.Null(f.Pipe.StateOf(builder).Selection);
        var add = await Send(builder, "curve", null, new ShaperArgs().Set(ShaperArgs.PositionalKey(0), "add").Set("pos", "0,0,0").Set("radius", "64"));
        Assert.Equal(RefusalCode.TooLarge, add.Code);
        // A ball that fits four times over is still fine.
        var small = CoreCurve.Create([new(new SCellPos(0, 0, 0))], CoreCurveSection.Round, radius: 40);
        Assert.True((await Send(builder, "sel", CoreSelection.FromCurve(small).ToWire())).Ok);
    }

    [Fact]
    public async Task Curve_edits_use_the_stroke_rate_so_a_client_cannot_flood_curve_rebuilds()
    {
        var builder = new EntityId(78);
        f.Permissions.Grant(builder, ShaperNodes.Use);
        f.Settings.Builder.BrushStrokesPerSecond = 5;
        int limited = 0;
        for (int i = 0; i < 40; i++)
        {
            var r = await Send(builder, "curve", null, new ShaperArgs().Set(ShaperArgs.PositionalKey(0), "add").Set("pos", $"{i * 2},0,0"));
            if (r.Code == RefusalCode.RateLimited) limited++;
        }
        Assert.True(limited > 0, "40 curve edits at once were all run");
        // Corners stay free.
        for (int i = 0; i < 40; i++)
            Assert.True((await Send(builder, "pos1", null, new ShaperArgs().Set(ShaperArgs.PositionalKey(0), $"{i},0,0"))).Ok);
    }
}
