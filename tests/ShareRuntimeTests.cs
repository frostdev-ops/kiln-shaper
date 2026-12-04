using System.Reflection;
using Kiln;
using KilnShaper.Operations;
using KilnShaper.Server;
using KilnShaper.Share;
using KilnShaper.Tests.Fakes;
using Xunit;

namespace KilnShaper.Tests;

public sealed class ShareRuntimeTests
{
    [Fact] public void Server_feature_installs_persistent_library_and_expires_idle_uploads_and_pulls_on_the_tick()
    {
        string root = Path.Combine(Environment.GetEnvironmentVariable("SHAPER_TEST_TEMP") ?? AppContext.BaseDirectory, "runtime-" + Guid.NewGuid().ToString("N"));
        try
        {
            var context = (ModContext)Activator.CreateInstance(typeof(ModContext), BindingFlags.Instance | BindingFlags.NonPublic,
                null, [new ModInfo("kiln-shaper", "Shaper", "1", root), null, root], null)!;
            var services = new ShaperServices(new FakeWorld(), new FakeGuard(), new FakeLocator(), () => new(), new());
            long now = 0;
            var uploads = ShareServerState.For(services, () => now); var pulls = ShareServerState.Pulls(services, () => now);
            using var runtime = new ShareServerRuntime(context, services);
            Assert.IsType<ShareServerLibrary>(services.Library);
            Assert.True(services.Library.Save("tower", ShareTests.FileBytes(), "builder").Ok);
            Assert.True(File.Exists(Path.Combine(root, "schematics", "tower.kschem")));
            var bytes = ShareTests.FileBytes(); var prefix = ShareFiles.Prefix(bytes);
            var active = uploads.Begin(1, "upload", bytes.Length, prefix.Length, new string('0', 64), 0);
            pulls.Begin(1, "pull", bytes);
            now = ShareTransferStore.IdleMilliseconds + 1;
            typeof(TickEvents).GetMethod("RaisePre", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(context.Tick, [default(TickInfo)]);
            // No request/sweep call should be needed to free either buffer.
            Assert.Throws<ObjectDisposedException>(() => active.AddHeader(0, prefix));
            var field = typeof(SharePullStore).GetField("entries", BindingFlags.Instance | BindingFlags.NonPublic)!;
            Assert.Empty((System.Collections.IDictionary)field.GetValue(pulls)!);
            active = uploads.Begin(1, "next", bytes.Length, prefix.Length, new string('0', 64), 0); pulls.Begin(1, "next", bytes);
            runtime.Dispose();
            Assert.Throws<ObjectDisposedException>(() => active.AddHeader(0, prefix)); Assert.False(pulls.Contains(1, "next"));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
