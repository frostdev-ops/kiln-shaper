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
    private readonly HttpClient http;
    private readonly SharePanelActions actions;
    private readonly IDisposable registration;
    public ShareClientRuntime(ModContext context, IShaperSession session, Func<bool> modeActive)
    {
        http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(30) };
        actions = new(session, new ShareGalleryClient(http, new ShareSessions.Dynamic()), Path.Combine(Config.Directory, "kiln-shaper", "schematics"),
            Path.Combine(Config.Directory, "kiln-shaper", "exports"), new ShareDesktop());
        registration = ShaperSchematicActions.Register(actions); Kiln.Client.Tick += Tick;
    }
    private void Tick(in TickInfo tick) => actions.Tick();
    public bool TryCommand(string op, ShaperArgs args) => actions.TryCommand(op, args);
    public void Dispose() { Kiln.Client.Tick -= Tick; registration.Dispose(); actions.Dispose(); http.Dispose(); }
}
