using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Core.Schematics;
using KilnShaper.Panel;
using KilnShaper.Protocol;

namespace KilnShaper.Share;

public interface IShareDesktop
{
    Task OpenUrlAsync(string url);
    void Copy(string text);
}
internal sealed class ShareDesktop : IShareDesktop
{
    public async Task OpenUrlAsync(string url) => _ = await Kiln.Client.OpenUrl(url);
    public void Copy(string text) => _ = Kiln.Client.CopyToClipboard(text);
}

/// <summary>Render-thread actions only schedule work. IO/HTTP runs on workers; Tick is the only caller of the session.
/// Snapshots cross back into rendering, and no PanelTabContainer or UiDraw is retained.</summary>
public sealed partial class SharePanelActions : ISchematicPanelActions, IDisposable
{
    private readonly object gate = new();
    private readonly IShaperSession session;
    private readonly ShareGalleryClient gallery;
    private readonly string personalDirectory, exportDirectory;
    private readonly IShareDesktop desktop;
    private readonly CancellationTokenSource lifetime = new();
    private CancellationTokenSource? working;
    private readonly ConcurrentQueue<Action> tickQueue = new();
    private readonly ConcurrentQueue<object> answers = new();
    private readonly Dictionary<uint, TaskCompletionSource<ShaperArgs>> pending = [];
    private readonly Dictionary<string, UiImage?> images = [];
    private Dictionary<string, byte[]> pictures = [];
    private ShareGalleryPage page = new([], null, []);
    private string status = "Choose a saved blueprint, browse the gallery, or enter a share code.";
    private bool disposed, wasConnected;
    private Task completion = Task.CompletedTask;
    public Task Completion { get { lock (gate) return completion; } }
    public bool Available => !Volatile.Read(ref disposed);
    /// <summary>The gallery client, for the panel's Blueprints view (one HttpClient for the whole mod).</summary>
    internal ShareGalleryClient GalleryClient => gallery;
    private int loadsDone;
    /// <summary>How many loads finished with the blueprint in the player's clipboard on the server (the panel's Place it
    /// arms Paste when this moves past the count it saw when it asked).</summary>
    internal int LoadsDone => Volatile.Read(ref loadsDone);
    public string Status { get { lock (gate) return status; } }
    private bool Busy { get { lock (gate) return !completion.IsCompleted; } }
    public SharePanelActions(IShaperSession session, ShareGalleryClient gallery, string personalDirectory, string exportDirectory, IShareDesktop desktop)
    {
        this.session = session; this.gallery = gallery; this.personalDirectory = Path.GetFullPath(personalDirectory);
        this.exportDirectory = Path.GetFullPath(exportDirectory); this.desktop = desktop; wasConnected = session.Connected;
        session.Result += Result; session.Refusal += Refusal;
    }
    private void Result(ShaperResult result) => answers.Enqueue(result);
    private void Refusal(ShaperRefusal refusal) => answers.Enqueue(refusal);
    private void Say(string text) { lock (gate) if (!disposed) status = text; }
    private void Run(Func<CancellationToken, Task> action)
    {
        lock (gate)
        {
            if (disposed) return;
            if (!completion.IsCompleted) { status = "Wait for the current blueprint task to finish."; return; }
            working?.Dispose(); working = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token); var token = working.Token;
            completion = Task.Run(async () =>
            {
                try { await action(token).ConfigureAwait(false); }
                catch (OperationCanceledException) { Say("Blueprint task canceled. Nothing was placed."); }
                catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ShareGalleryException or HttpRequestException or JsonException or ArgumentException or InvalidOperationException or KeyNotFoundException or FormatException)
                {
                    Say(e is InvalidDataException or ShareGalleryException ? e.Message : "The blueprint task could not finish. Try again.");
                }
            }, CancellationToken.None);
        }
    }
    public void Tick()
    {
        if (disposed) return;
        if (wasConnected && !session.Connected)
        {
            working?.Cancel(); foreach (var request in pending.Values) request.TrySetCanceled(); pending.Clear();
            while (tickQueue.TryDequeue(out _)) { }
        }
        wasConnected = session.Connected;
        while (tickQueue.TryDequeue(out var action)) action();
        while (answers.TryDequeue(out var answer))
        {
            if (answer is ShaperResult r && pending.Remove(r.Id, out var request))
            {
                if (r.Ok) request.TrySetResult(r.Data); else request.TrySetException(new ShareGalleryException(r.Text));
            }
            else if (answer is ShaperRefusal f && pending.Remove(f.Id, out var refused)) refused.TrySetException(new ShareGalleryException(f.Text));
        }
        EnsureToolsScreen();
    }
    private async Task<ShaperArgs> SendAsync(string op, ShaperArgs args, CancellationToken cancel)
    {
        var source = new TaskCompletionSource<ShaperArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        uint id = 0;
        tickQueue.Enqueue(() =>
        {
            if (cancel.IsCancellationRequested || !session.Connected || disposed) { source.TrySetCanceled(); return; }
            id = session.Send(op, args);
            if (id == 0) source.TrySetException(new ShareGalleryException("The server is not ready. Try again in a moment."));
            else pending.Add(id, source);
        });
        try { return await source.Task.WaitAsync(TimeSpan.FromSeconds(30), cancel).ConfigureAwait(false); }
        catch (TimeoutException) { throw new ShareGalleryException("The server took too long to answer. Try again."); }
        finally { tickQueue.Enqueue(() => { if (id != 0) pending.Remove(id); }); }
    }
    public void Load(SchematicLibraryEntry entry)
    {
        if (!session.Grant.Import) { Say("Your group cannot bring saved blueprints into this server."); return; }
        long max = session.Grant.MaxCells;
        Run(async cancel =>
        {
            Say("Checking blueprint…"); byte[] bytes = ReadPersonal(entry); ShareFiles.Validate(bytes, max);
            string name = "personal-" + Convert.ToHexString(SHA256.HashData(bytes))[..16].ToLowerInvariant();
            await UploadAsync(name, bytes, cancel).ConfigureAwait(false);
            await SendAsync("schem", new ShaperArgs().Set("action", "load").Set("name", name).Set("#0", "load").Set("#1", name), cancel).ConfigureAwait(false);
            Interlocked.Increment(ref loadsDone);
            Say("Blueprint ready. Choose where to place it, then see its preview.");
        });
    }
    private byte[] ReadPersonal(SchematicLibraryEntry entry)
    {
        string path = Path.GetFullPath(entry.Path);
        if (!string.Equals(Path.GetDirectoryName(path), personalDirectory, StringComparison.Ordinal) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Choose a blueprint from your personal library.");
        return ShareFiles.Read(path);
    }
    private async Task UploadAsync(string name, byte[] bytes, CancellationToken cancel)
    {
        string token = Guid.NewGuid().ToString("N"); var prefix = ShareFiles.Prefix(bytes); bool began = false;
        try
        {
            await SendAsync("share.transfer", new ShaperArgs().Set("action", "begin").Set("token", token).Set("length", bytes.Length).Set("header", prefix.Length).Set("sha256", Convert.ToHexString(SHA256.HashData(bytes))), cancel).ConfigureAwait(false);
            began = true;
            foreach (var (kind, data) in new[] { ("header", prefix), ("file", bytes) })
                foreach (var part in ShareTransferPages.Split(data))
                {
                    Say($"Sending blueprint… {part.Offset:N0} of {data.Length:N0} bytes");
                    await SendAsync("share.transfer", ShareTransferPages.Encode(part).Set("action", kind).Set("token", token), cancel).ConfigureAwait(false);
                }
            await SendAsync("share.transfer", new ShaperArgs().Set("action", "finish").Set("name", name).Set("token", token), cancel).ConfigureAwait(false);
            began = false;
        }
        finally
        {
            if (began) tickQueue.Enqueue(() => { if (session.Connected && !disposed) session.Send("share.transfer", new ShaperArgs().Set("action", "drop").Set("token", token)); });
        }
    }
    public void ImportCode(string canonicalCode)
    {
        string code;
        try { code = ShareGalleryClient.Code(canonicalCode); } catch (InvalidDataException e) { Say(e.Message); return; }
        Run(async cancel =>
        {
            Say("Fetching blueprint…"); byte[] bytes = await gallery.FetchAsync(code, cancel).ConfigureAwait(false);
            bool replaced = File.Exists(Path.Combine(personalDirectory, code + ".kschem"));
            SharePersonalFiles.Save(personalDirectory, code, bytes, cancel);
            Say(replaced ? $"Saved {code}, replacing the copy with the same name. Refresh your blueprints to use it."
                : $"Saved {code} to your library. Refresh your blueprints to use it.");
        });
    }
    public bool TryCommand(string op, ShaperArgs args)
    {
        string action = args.NamedOr("action", 0) ?? "", name = args.NamedOr("name", 1) ?? "";
        if (action == "pull" && op is "share.library" or "schem")
        {
            if (string.IsNullOrWhiteSpace(name)) { Say("Choose a saved blueprint to copy to your PC."); return true; }
            Pull(name, op == "share.library" || args.GetBool("library")); return true;
        }
        if (op != "schem" || action != "load") return false;
        if (!SchematicShareCodes.TryNormalize(name, out var canonical)) return false;
        ImportCode(canonical); return true;
    }
    public void Share(SchematicLibraryEntry entry)
    {
        if (!session.Grant.Share) { Say("You cannot share blueprints on this server."); return; }
        Run(async cancel =>
        {
            byte[] bytes = ReadPersonal(entry);
            if (!await gallery.CanShareAsync(cancel).ConfigureAwait(false))
            {
                byte[] thumbnail = SharePersonalFiles.Thumbnail(bytes);
                string folder = Path.Combine(exportDirectory, "share-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
                string picture = Path.Combine(folder, "preview.png"); File.WriteAllBytes(picture, thumbnail);
                string text = "Upload it on frostdev.io to get a share code. Blueprint file: " + entry.Path + ". Picture: " + picture;
                lock (gate) { uploadPath = entry.Path; thumbnailPath = picture; toolsWanted = true; toolMode = "share"; }
                Say(text); await desktop.OpenUrlAsync(ShareGalleryClient.UploadPage + "#share").WaitAsync(cancel).ConfigureAwait(false); return;
            }
            var tags = entry.Tags.Where(ShareGalleryClient.AllowedTags.Contains).Distinct().Take(8).ToArray();
            var receipt = await gallery.ShareAsync(bytes, entry.Name, tags, SharePersonalFiles.Thumbnail(bytes), cancel).ConfigureAwait(false);
            lock (gate) { sharedCode = receipt.Code; toolsWanted = true; toolMode = "receipt"; }
            Say(receipt.Code + " · " + receipt.Message);
        });
    }
    public void Export(SchematicLibraryEntry entry)
    {
        lock (gate) { if (disposed) return; exportEntry = entry; toolsWanted = true; toolMode = "export"; }
    }
    public void Browse(string search, string? tag = null, int offset = 0, bool own = false)
    {
        Run(async cancel =>
        {
            Say(own ? "Finding your uploads…" : "Finding shared blueprints…");
            var found = own ? await gallery.OwnAsync(cancel).ConfigureAwait(false) : await gallery.BrowseAsync(search, tag, offset, cancel).ConfigureAwait(false);
            lock (gate) { page = found; pictures = []; }
            Say(found.Items.Count == 0 ? "No shared blueprints found." : "Choose a blueprint to save it in your library.");
            if (own) return; // Pending owner uploads deliberately have no public thumbnail/file route.
            using var slots = new SemaphoreSlim(4);
            await Task.WhenAll(found.Items.Select(async entry =>
            {
                await slots.WaitAsync(cancel).ConfigureAwait(false);
                try
                {
                    var picture = await gallery.ThumbnailAsync(entry.Code, cancel).ConfigureAwait(false);
                    lock (gate) if (!disposed && ReferenceEquals(page, found)) pictures[entry.Code] = picture;
                }
                catch (Exception e) when (e is ShareGalleryException or HttpRequestException or InvalidDataException) { }
                finally { slots.Release(); }
            })).ConfigureAwait(false);
        });
    }
    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return; disposed = true; lifetime.Cancel(); working?.Cancel();
            session.Result -= Result; session.Refusal -= Refusal;
            foreach (var request in pending.Values) request.TrySetCanceled(); pending.Clear();
            while (tickQueue.TryDequeue(out _)) { }
            foreach (var image in images.Values) image?.Dispose(); images.Clear();
            toolsScreen?.Dispose(); toolsScreen = null;
        }
    }
}
