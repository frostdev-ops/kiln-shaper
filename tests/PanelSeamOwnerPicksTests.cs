using Kiln;
using Kiln.TestKit;
using KilnShaper.CommandLine;
using KilnShaper.Core.Schematics;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Server;
using KilnShaper.Share;
using Xunit;

namespace KilnShaper.Tests;

public sealed class PanelSeamOwnerPicksTests
{
    [Fact]
    public void Refund_capability_reaches_a_non_admin_client_in_the_welcome()
    {
        var f = new ClipboardFixture();
        f.Permissions.Nodes[ClipboardFixture.Player.Value].Remove(ShaperNodes.Admin);
        f.Permissions.Grant(ClipboardFixture.Player, ShaperNodes.Use, ShaperNodes.Props, ShaperNodes.PropsRefund);
        var property = typeof(ShaperGrant).GetProperty("PropsRefund");
        Assert.NotNull(property);
        var grant = f.Pipe.Grant(ClipboardFixture.Player);
        Assert.False(grant.Admin);
        Assert.Equal(true, property.GetValue(grant));
        var writer = new NetWriter(); new ShaperWelcome(ShaperProtocol.Version, grant).Encode(writer);
        var reader = new NetReader(writer.ToArray());
        Assert.Equal(true, property.GetValue(ShaperWelcome.Decode(ref reader).Grant));
        f.Permissions.Nodes[ClipboardFixture.Player.Value].Remove(ShaperNodes.PropsRefund);
        Assert.Equal(false, property.GetValue(f.Pipe.Grant(ClipboardFixture.Player)));
    }

    [Fact]
    public void Held_brush_dabs_apply_immediately_at_the_grant_rate_with_new_seeds()
    {
        var session = new PanelSessionTests.Session();
        session.Grant = session.Grant with { StrokesPerSecond = 25 };
        var type = typeof(SchemOperation).Assembly.GetType("KilnShaper.Ops.BrushDabTool");
        Assert.NotNull(type);
        var draft = new KilnShaper.Panel.PanelDraft("brush", Parameters: new Dictionary<string, string>
            { ["kind"] = "paint", ["radius"] = "2.5", ["strength"] = "0.4", ["pattern"] = "9" });
        var tool = Assert.IsAssignableFrom<KilnShaper.Client.IShaperTool>(Activator.CreateInstance(type, session, draft, null));
        Assert.Equal(25, tool.RepeatPerSecond);
        var click = new KilnShaper.Client.ShaperToolClick(new(3, 4, 5), false, KeyMods.None, false);
        tool.Primary(click); tool.Primary(click with { Repeat = true });
        Assert.Equal(2, session.Sent.Count);
        Assert.All(session.Sent, r => Assert.False(r.Flags.HasFlag(RequestFlags.Preview)));
        Assert.Equal("3,4,5", session.Sent[0].Args.Get("at"));
        Assert.NotEqual(session.Sent[0].Seed, session.Sent[1].Seed);
        Assert.True(tool.TryWheel(1, KeyMods.Shift, false));
        tool.Primary(click);
        Assert.Equal(4, session.Sent[^1].Args.GetInt("radius"));
    }
}
