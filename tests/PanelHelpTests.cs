using KilnShaper.Panel;
using Xunit;

namespace KilnShaper.Tests;

public sealed class PanelHelpTests
{
    [Fact]
    public void Help_is_dismissable_and_remembered_for_the_player_across_client_restarts()
    {
        string? disk = null;
        var progress = new PanelHelpProgress(() => disk, json => disk = json) { Player = 11 };
        Assert.True(progress.Visible);
        progress.Complete();
        Assert.False(progress.Visible);
        Assert.Null(disk); // Drawing does not perform disk IO.
        progress.Flush();
        var restarted = new PanelHelpProgress(() => disk, _ => { }) { Player = 11 };
        Assert.False(restarted.Visible);
        restarted.Player = 22;
        Assert.True(restarted.Visible);
        restarted.Player = 11;
        Assert.False(restarted.Visible);
    }

    [Fact]
    public void Using_the_picker_completes_help_without_requiring_a_dismissal()
    {
        var progress = new PanelHelpProgress(() => null, _ => { }) { Player = 11 };
        using var panel = new ShaperPanel(new PanelSessionTests.Session()) { HelpProgress = progress };
        panel.ObserveHelpUse();
        Assert.True(progress.Visible);
        Assert.True(panel.Choose("ground", "ground.smooth"));
        panel.ObserveHelpUse();
        Assert.False(progress.Visible);
    }

    [Fact]
    public void Failed_writes_leave_the_choice_dirty_for_a_later_retry()
    {
        int writes = 0;
        string? disk = null;
        var progress = new PanelHelpProgress(() => null, json =>
        {
            if (++writes == 1) throw new IOException("Read-only folder");
            disk = json;
        }) { Player = 11 };
        progress.Complete();
        Assert.Throws<IOException>(progress.Flush); // TickChrome catches this and waits before retrying.
        Assert.False(progress.Visible);
        progress.Flush();
        Assert.Equal("[11]", disk);
        progress.Flush();
        Assert.Equal(2, writes);
    }

    [Fact]
    public void A_bad_or_missing_progress_file_does_not_break_the_ui()
    {
        Assert.True(new PanelHelpProgress(() => "not json", _ => { }).Visible);
        Assert.True(new PanelHelpProgress(() => null, _ => { }).Visible);
    }
}
