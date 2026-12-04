using KilnShaper.CommandLine;
using KilnShaper.Protocol;
using Xunit;

namespace KilnShaper.Tests;

public sealed class CommandLineTests
{
    [Fact]
    public void Sh_alone_asks_for_help()
    {
        var p = ShaperCommandLine.Parse([], null, false, out _)!;
        Assert.Equal("help", p.Op);
    }

    [Fact]
    public void Words_become_positional_arguments_after_the_action()
    {
        var p = ShaperCommandLine.Parse(["POS1", "1", "-2", "3"], null, false, out _)!;
        Assert.Equal("pos1", p.Op);
        Assert.Equal(["1", "-2", "3"], Enumerable.Range(0, p.Args.PositionalCount).Select(i => p.Args.Positional(i)));
        Assert.Equal(RequestFlags.None, p.Flags);
    }

    [Fact]
    public void The_double_slash_form_names_the_action_itself()
    {
        var p = ShaperCommandLine.Parse(["5", "up"], "/expand", false, out _)!;
        Assert.Equal(("expand", "5", "up"), (p.Op, p.Args.Positional(0), p.Args.Positional(1)));
    }

    [Fact]
    public void Named_arguments_and_switches()
    {
        var p = ShaperCommandLine.Parse(["set", "mask=stone", "-t", "-p", "granite"], null, false, out _)!;
        Assert.Equal("stone", p.Args.Get("mask"));
        Assert.Equal("granite", p.Args.Positional(0));
        Assert.Equal(RequestFlags.Temporary | RequestFlags.IncludeProtected, p.Flags);
    }

    [Theory]
    [InlineData(true, new string[0], true)]
    [InlineData(true, new[] { "-k" }, false)]
    [InlineData(false, new[] { "--temporary" }, true)]
    [InlineData(false, new string[0], false)]
    public void Kept_or_temporary_follows_the_server_default_unless_switched(bool byDefault, string[] extra, bool temporary)
    {
        var p = ShaperCommandLine.Parse(["set", .. extra], null, byDefault, out _)!;
        Assert.Equal(temporary, (p.Flags & RequestFlags.Temporary) != 0);
    }

    [Fact]
    public void A_bad_action_name_is_refused_in_words()
    {
        Assert.Null(ShaperCommandLine.Parse(["Set!"], null, false, out var error));
        Assert.Contains("isn't a Shaper action", error);
    }

    [Fact]
    public void A_value_with_an_equals_sign_but_no_key_stays_positional()
    {
        var p = ShaperCommandLine.Parse(["set", "=x", "a=b=c"], null, false, out _)!;
        Assert.Equal("=x", p.Args.Positional(0));
        Assert.Equal("b=c", p.Args.Get("a"));
    }
}
