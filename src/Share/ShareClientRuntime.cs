using Kiln;
using KilnShaper.Client;
using KilnShaper.Panel;
using KilnShaper.Protocol;

namespace KilnShaper.Share;

/// <summary>Optional client-only session bridge registration for the later launcher API. No credential-file fallback.</summary>
public static class ShareSessions
{
    private static IShareSessionProvider? provider;
    public static IShareSessionProvider Current => Volatile.Read(ref provider) ?? new UnavailableShareSessionProvider();
    public static IDisposable Register(IShareSessionProvider value)
    {
        ArgumentNullException.ThrowIfNull(value); Interlocked.Exchange(ref provider, value); return new Lease(value);
    }
    private sealed class Lease(IShareSessionProvider value) : IDisposable
    {
        public void Dispose() => Interlocked.CompareExchange(ref provider, null, value);
    }
    internal sealed class Dynamic : IShareSessionProvider
    {
        public ValueTask<string?> GetSessionAsync(CancellationToken cancel) => Current.GetSessionAsync(cancel);
    }
}

public sealed class ShareClientRuntime : IShaperClientFeature
{
    /// <summary>The HttpClient's own limit: longer than the longest upload deadline (<see cref="ShareGalleryClient.UploadTimeout"/>).</summary>
    public static readonly TimeSpan HttpTimeout = TimeSpan.FromMinutes(10);
    private readonly HttpClient http;
    private readonly SharePanelActions actions;
    private readonly IDisposable registration;
    private readonly TickGuard tickGuard;
    public ShareClientRuntime(ModContext context, IShaperSession session, Func<bool> modeActive)
    {
        tickGuard = TickGuard.For(context);
        // each request has its own deadline (ShareGalleryClient: reads 30 s, uploads by size); this only backs them up
        http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = HttpTimeout };
        // signed-out shares keep their Crucible owner keys here, so the player can take a share back later
        var keys = new FileShareOwnerKeys(Path.Combine(Config.Directory, "kiln-shaper", "crucible-keys.json"));
        actions = new(session, new ShareGalleryClient(http, new ShareSessions.Dynamic(), keys), Path.Combine(Config.Directory, "kiln-shaper", "schematics"),
            Path.Combine(Config.Directory, "kiln-shaper", "exports"), new ShareDesktop());
        registration = ShaperSchematicActions.Register(actions); Kiln.Client.Tick += Tick;
    }
    // hotfix-101: a failure is logged once and never makes Kiln drop the handler.
    private void Tick(in TickInfo tick) => tickGuard.Run("sharing", () => actions.Tick());
    public bool TryCommand(string op, ShaperArgs args) => actions.TryCommand(op, args);
    public void Dispose() { Kiln.Client.Tick -= Tick; registration.Dispose(); actions.Dispose(); http.Dispose(); }
}
