using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using KilnShaper.Protocol;
using KilnShaper.Share;
using Xunit;

namespace KilnShaper.Tests;

public sealed class ShareClientLibraryTests
{
    private sealed class Desktop : IShareDesktop
    {
        public Task OpenUrlAsync(string url) => throw new InvalidOperationException("No website is needed for server copies.");
        public void Copy(string text) { }
    }
    private static void Pull(SharePanelActions actions, string name, bool library) => actions.Pull(name, library);
    private static async Task Drive(SharePanelActions actions, PanelSessionTests.Session session, Func<string, ShaperArgs, ShaperArgs> answer)
    {
        int seen = 0; var watch = Stopwatch.StartNew();
        while (!actions.Completion.IsCompleted && watch.Elapsed < TimeSpan.FromSeconds(5))
        {
            actions.Tick();
            while (seen < session.Sent.Count)
            {
                var request = session.Sent[seen++];
                if (request.Args.GetString("phase") != "drop") session.Answer(request.Id, data: answer(request.Op, request.Args));
            }
            await Task.Delay(1, TestContext.Current.CancellationToken);
        }
        Assert.True(actions.Completion.IsCompleted, "The client task did not finish."); await actions.Completion;
        actions.Tick();
    }
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Save_Blueprint_saves_the_selected_source_and_pulls_to_this_PC(bool selection)
    {
        string root = Path.Combine(AppContext.BaseDirectory, "save-blueprint-" + Guid.NewGuid().ToString("N"));
        try
        {
            byte[] file = ShareTests.FileBytes(8);
            var session = new PanelSessionTests.Session();
            using var http = new HttpClient(new ShareTests.FakeHttp(_ => throw new InvalidOperationException("Saving needs no website.")));
            using var actions = new SharePanelActions(session, new(http), root, Path.Combine(root, "exports"), new Desktop());
            var save = typeof(SharePanelActions).GetMethod("SaveBlueprint");
            Assert.NotNull(save);
            save.Invoke(actions, ["My Build", selection]);
            await Drive(actions, session, (op, args) =>
            {
                if (op == "copy") return new();
                if (op == "schem") { Assert.Equal("save", args.GetString("action")); Assert.Equal("my_build", args.GetString("name")); Assert.Equal(!selection, args.GetBool("clipboard")); return new ShaperArgs().Set("saved.name", "my build"); }
                if (args.GetString("phase") == "begin")
                { Assert.Equal("my build", args.GetString("name")); return new ShaperArgs().Set("length", file.Length).Set("sha256", Convert.ToHexString(SHA256.HashData(file))); }
                int offset = args.GetInt("offset"); return ShareTransferPages.Encode(new(offset, file[offset..]));
            });
            Assert.Equal(file, File.ReadAllBytes(Path.Combine(root, "my_build.kschem")));
            Assert.DoesNotContain(session.Sent, r => r.Op == "copy");
            Assert.Equal("schem", session.Sent[0].Op);
            if (selection) Assert.Equal(session.Selection.Selection, session.Sent[0].Selection);
            else Assert.Null(session.Sent[0].Selection);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Theory] [InlineData("share.library", true)] [InlineData("schem", true)] [InlineData("schem", false)]
    public async Task Forwarded_pull_commands_accept_positional_names_and_a_library_flag(string op, bool library)
    {
        var session = new PanelSessionTests.Session(); using var http = new HttpClient(new ShareTests.FakeHttp(_ => throw new InvalidOperationException()));
        using var actions = new SharePanelActions(session, new(http), AppContext.BaseDirectory, AppContext.BaseDirectory, new Desktop());
        Assert.True(actions.TryCommand(op, new ShaperArgs().Set("#0", "pull").Set("#1", "tower").Set("library", library)));
        Assert.False(actions.TryCommand("set", new ShaperArgs().Set("#0", "pull").Set("#1", "tower")));
        await Drive(actions, session, (sentOp, args) =>
        {
            Assert.Equal(op == "share.library" || library ? "share.library" : "share.transfer", sentOp);
            Assert.Equal("pull", args.GetString("action")); Assert.Equal("begin", args.GetString("phase")); Assert.Equal("tower", args.GetString("name"));
            session.Connected = false; return new ShaperArgs();
        });
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Pull_uses_the_permission_gated_library_start_and_common_paging_then_writes_a_validated_file(bool library)
    {
        string root = Path.Combine(Environment.GetEnvironmentVariable("SHAPER_TEST_TEMP") ?? AppContext.BaseDirectory, "client-library-" + Guid.NewGuid().ToString("N"));
        try
        {
            byte[] file = ShareTests.FileBytes(100000, RandomNumberGenerator.GetBytes(200000)); var session = new PanelSessionTests.Session();
            using var http = new HttpClient(new ShareTests.FakeHttp(_ => throw new InvalidOperationException("No HTTP calls are allowed.")));
            using var actions = new SharePanelActions(session, new(http), root, Path.Combine(root, "exports"), new Desktop());
            Pull(actions, "tower", library);
            await Drive(actions, session, (op, args) =>
            {
                Assert.Equal("pull", args.GetString("action"));
                if (args.GetString("phase") == "begin")
                {
                    Assert.Equal(library ? "share.library" : "share.transfer", op);
                    return new ShaperArgs().Set("length", file.Length).Set("sha256", Convert.ToHexString(SHA256.HashData(file))).Set("offset", 0);
                }
                Assert.Equal("share.transfer", op); Assert.Equal("part", args.GetString("phase"));
                int offset = args.GetInt("offset"); return ShareTransferPages.Encode(new(offset, file[offset..Math.Min(file.Length, offset + ShareTransferPages.PageBytes)]));
            });
            Assert.Equal(file, File.ReadAllBytes(Path.Combine(root, "tower.kschem")));
            Assert.Contains(session.Sent, r => r.Op == "share.transfer" && r.Args.GetString("phase") == "drop");
            Assert.Contains("saved", actions.Status, StringComparison.OrdinalIgnoreCase);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
    [Fact] public async Task Panel_delete_waits_for_its_confirm_button_and_does_not_report_a_prompt_as_success()
    {
        var session = new PanelSessionTests.Session(); using var http = new HttpClient(new ShareTests.FakeHttp(_ => throw new InvalidOperationException()));
        using var actions = new SharePanelActions(session, new(http), AppContext.BaseDirectory, AppContext.BaseDirectory, new Desktop());
        actions.ChangeServerLibrary("delete", "tower");
        await Drive(actions, session, (op, args) =>
        {
            Assert.Equal("share.library", op); Assert.False(args.GetBool("confirm"));
            return new ShaperArgs().Set("confirm", true).Set("action", "delete").Set("name", "tower");
        });
        Assert.Contains("Nothing has changed", actions.Status); Assert.DoesNotContain("removed", actions.Status);
        session.Sent.Clear(); actions.ChangeServerLibrary("delete", "tower", confirm: true);
        await Drive(actions, session, (op, args) => { Assert.Equal("share.library", op); Assert.True(args.GetBool("confirm")); return new(); });
        Assert.Contains("removed", actions.Status);
    }
    [Fact] public async Task Invalid_pull_never_touches_disk_and_a_disconnect_cancels_the_pending_work()
    {
        string root = Path.Combine(Environment.GetEnvironmentVariable("SHAPER_TEST_TEMP") ?? AppContext.BaseDirectory, "client-invalid-" + Guid.NewGuid().ToString("N"));
        try
        {
            var session = new PanelSessionTests.Session();
            using var http = new HttpClient(new ShareTests.FakeHttp(_ => throw new InvalidOperationException()));
            using var actions = new SharePanelActions(session, new(http), root, Path.Combine(root, "exports"), new Desktop());
            byte[] file = [.. ShareTests.FileBytes(), 0];
            Pull(actions, "tower", false);
            await Drive(actions, session, (_, args) => args.GetString("phase") == "begin"
                ? new ShaperArgs().Set("length", file.Length).Set("sha256", Convert.ToHexString(SHA256.HashData(file)))
                : ShareTransferPages.Encode(new(0, file)));
            Assert.False(Directory.Exists(root));
            session.Sent.Clear(); Pull(actions, "tower", false); session.Connected = false;
            await Drive(actions, session, (_, _) => throw new InvalidOperationException("No request should be sent after disconnect."));
            Assert.Contains("canceled", actions.Status, StringComparison.OrdinalIgnoreCase);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
