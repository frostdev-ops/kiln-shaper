using System.Security.Cryptography;
using Kiln;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Server;

namespace KilnShaper.Share;

[ServerOnly]
public sealed class ShareLibraryOperation(ShaperServices services) : ShaperOperation
{
    public const string Permission = "shaper.schematics.server";
    public override string Id => "share.library";
    public override string DisplayName => "Server saved blueprints";
    public override ShaperTabs Tab => ShaperTabs.Schematics;
    public override OperationTraits Traits => OperationTraits.Read;
    public override OperationTraits TraitsFor(ShaperRequest request) => Action(request.Args) == "list" || Action(request.Args) == "pull" && SharePullOperation.Phase(request.Args) == "list"
        ? OperationTraits.Read : OperationTraits.Free;
    public override string PermissionNode => Permission;
    public override string Usage => "share.library list|save|delete|pull <name> [confirm]";
    private static string Action(ShaperArgs args) => (args.NamedOr("action", 0) ?? "list").ToLowerInvariant();
    public override Task<OperationOutcome> RunAsync(OperationContext context)
    {
        string action = Action(context.Args);
        if (!services.Library.Available) return No(RefusalCode.Unavailable, services.Library.WhyUnavailable);
        if (action == "pull") return context.Caller.FromCommand
            ? Task.FromResult(ClientCommand.Forward(context, "Copying this server blueprint to your PC…"))
            : SharePullOperation.Run(services, context, library: true);
        if (action == "list")
        {
            int offset = Math.Max(0, context.Args.GetInt("offset")); var page = services.Library.List(offset, 12);
            return Done("Server saved blueprints.", Listing(page, offset));
        }
        if (action is not ("save" or "delete")) return No(RefusalCode.BadArguments, "Choose list, save, delete or pull for the server library.");
        if (!ShareRequestBudget.Take(context, "library.changes", 8, 2)) return No(RefusalCode.RateLimited, "Wait a moment before changing the server library again.");
        string given = context.Args.NamedOr("name", 1) ?? "", name = ShareServerLibrary.PlainName(given);
        if (!ShareServerLibrary.SafeName(name)) return No(RefusalCode.BadArguments, "Use a blueprint name with letters, numbers, dashes or underscores, not a path.");
        bool exists = services.Library is ShareServerLibrary files ? files.Contains(name) : services.Library.TryLoad(name, out _);
        // A building named "confirm" is a target, not consent. Only an unconsumed command word confirms.
        bool confirmed = context.Caller.FromCommand
            ? context.Args.Items.Any(p => p.Key.StartsWith('#') && (p.Key != "#0" || context.Args.Get("action") is not null)
                && (p.Key != "#1" || context.Args.Get("name") is not null) && p.Value.Equals("confirm", StringComparison.OrdinalIgnoreCase))
            : context.Args.GetBool("confirm");
        if ((action == "delete" || exists) && !confirmed)
        {
            string change = action == "delete" ? "Remove" : "Replace";
            return Done($"{change} {name} in the server library? Nothing has changed. " + (context.Caller.FromCommand
                ? $"Run /sh share.library {action} {name} confirm" : "Choose Confirm to continue."), new ShaperArgs().Set("confirm", true).Set("action", action).Set("name", name));
        }
        if (action == "save")
        {
            // A server copy called "My House" is typed as my_house; the library always stores the plain name.
            string? copy = services.Schematics.TryGet(context.Caller.Player, given, out _) ? given
                : services.Schematics.Names(context.Caller.Player).FirstOrDefault(n => ShareServerLibrary.PlainName(n) == name);
            if (copy is null || !services.Schematics.TryGet(context.Caller.Player, copy, out var bytes)) return No(RefusalCode.BadArguments, "Save or send this blueprint to the server first.");
            try { ShareFiles.Validate(bytes, context.Grant.MaxCells); }
            catch (InvalidDataException e) { return No(RefusalCode.BadArguments, e.Message); }
            var result = services.Library.Save(name, bytes, context.Caller.Name);
            return result.Ok ? Done(result.Text, new ShaperArgs().Set("replaced", exists)) : No(RefusalCode.BadArguments, result.Text);
        }
        var deleted = services.Library.Delete(name);
        return deleted.Ok ? Done(deleted.Text) : No(RefusalCode.BadArguments, deleted.Text);
    }
    internal static ShaperArgs Listing(SchematicPage page, int offset)
    {
        int count = Math.Min(12, page.Items.Count);
        var data = new ShaperArgs().Set("offset", offset).Set("count", count).Set("total", page.Total)
            .Set("next", count > 0 && (long)offset + count < page.Total ? offset + count : -1);
        for (int i = 0; i < count; i++)
        {
            var row = page.Items[i]; string key = "row." + i + ".";
            data.Set(key + "name", row.Name).Set(key + "author", row.Author).Set(key + "bytes", row.Bytes).Set(key + "saved", row.Saved.ToUnixTimeMilliseconds());
        }
        return data;
    }
}

/// <summary>A caller-scoped immutable pull snapshot. The last page can be replayed after a lost reply; the same token
/// resumes the existing snapshot. All access is on the server tick, including the idle expiry sweep.</summary>
public sealed class SharePullStore(Func<long>? clock = null) : IDisposable
{
    private sealed record Entry(string Token, byte[] Bytes)
    {
        public long Touched { get; set; }
        public int Offset { get; set; }
        public int LastOffset { get; set; } = -1;
        public long Window { get; set; }
        public int Sent { get; set; }
        public bool Ready { get; set; }
    }
    private readonly Dictionary<uint, Entry> entries = [];
    private long Now => clock?.Invoke() ?? Environment.TickCount64;
    public void Begin(uint player, string token, byte[] bytes, bool ready = true)
    {
        Sweep();
        if (entries.TryGetValue(player, out var old) && old.Token == token) { old.Touched = Now; return; }
        if (token.Length is < 1 or > 64 || bytes.Length is < 20 or > ShareFiles.MaxFileBytes || entries.ContainsKey(player) || entries.Count >= ShareTransferStore.MaxActive)
            throw new InvalidDataException("A blueprint download is already running. Wait or cancel it first.");
        entries.Add(player, new(token, bytes.ToArray()) { Touched = Now, Ready = ready });
    }
    internal void Validated(uint player, string token)
    {
        if (!Contains(player, token)) throw new InvalidDataException("The blueprint download ended. Try again.");
        entries[player].Ready = true;
    }
    public bool Contains(uint player, string token) { Sweep(); return entries.TryGetValue(player, out var entry) && entry.Token == token; }
    public ShaperArgs Info(uint player, string token)
    {
        Sweep();
        if (!entries.TryGetValue(player, out var entry) || entry.Token != token) throw new InvalidDataException("The blueprint download ended. Try again.");
        if (!entry.Ready) throw new InvalidDataException("The server is still checking this blueprint. Wait a moment.");
        entry.Touched = Now;
        return new ShaperArgs().Set("length", entry.Bytes.Length).Set("sha256", Convert.ToHexString(SHA256.HashData(entry.Bytes))).Set("offset", entry.Offset);
    }
    public ShaperArgs Page(uint player, string token, int offset)
    {
        Sweep();
        if (!entries.TryGetValue(player, out var entry) || entry.Token != token) throw new InvalidDataException("The blueprint download ended. Try again.");
        if (!entry.Ready) throw new InvalidDataException("The server is still checking this blueprint. Wait a moment.");
        if (offset < 0 || offset >= entry.Bytes.Length || offset != entry.Offset && offset != entry.LastOffset) throw new InvalidDataException("Download the blueprint pages in order.");
        int length = Math.Min(ShareTransferPages.PageBytes, entry.Bytes.Length - offset); long window = Now / 1000;
        if (entry.Window != window) { entry.Window = window; entry.Sent = 0; }
        if (length > ShareTransferStore.BytesPerSecond - entry.Sent) throw new InvalidDataException("The download is going too quickly. Wait a moment and try again.");
        entry.Sent += length; entry.Touched = Now; entry.LastOffset = offset; entry.Offset = offset + length;
        return ShareTransferPages.Encode(new(offset, entry.Bytes[offset..entry.Offset])).Set("next", entry.Offset == entry.Bytes.Length ? -1 : entry.Offset);
    }
    public void Sweep() { foreach (var key in entries.Where(p => Now - p.Value.Touched > ShareTransferStore.IdleMilliseconds).Select(p => p.Key).ToArray()) Drop(key); }
    public void Drop(uint player) => entries.Remove(player);
    public void Dispose() => entries.Clear();
}

internal static class ShareRequestBudget
{
    public static bool Take(OperationContext context, string name, int capacity = 128, int perSecond = 64)
    {
        string key = "m10." + name;
        if (!context.State.Extra.TryGetValue(key, out var value)) context.State.Extra[key] = value = new TokenBucket();
        var bucket = (TokenBucket)value; bucket.Configure(capacity, perSecond); return bucket.TryTake(Environment.TickCount64);
    }
}

/// <summary>Caller-owned captures only. Library starts use share.library so its permission is checked by the pipeline.
/// share.transfer action=pull phase=... is the shared paging route; share.pull remains an alias for existing callers.</summary>
[ServerOnly]
public sealed class SharePullOperation(ShaperServices services) : ShaperOperation
{
    public override string Id => "share.pull";
    public override string DisplayName => "Save a server blueprint to your PC";
    public override ShaperTabs Tab => ShaperTabs.Schematics;
    public override OperationTraits Traits => OperationTraits.Free;
    public override OperationTraits TraitsFor(ShaperRequest request) => Phase(request.Args) == "list" ? OperationTraits.Read : Traits;
    public override string Usage => "share.pull";
    internal static string Phase(ShaperArgs args) => args.GetString("action") == "pull" ? args.GetString("phase", "begin") : args.GetString("action");
    public override Task<OperationOutcome> RunAsync(OperationContext context) => Run(services, context, library: false);
    internal static async Task<OperationOutcome> Run(ShaperServices services, OperationContext context, bool library)
    {
        if (!ShareRequestBudget.Take(context, "pull.requests")) return OperationOutcome.Refused(RefusalCode.RateLimited, "Too many blueprint download requests. Wait a moment.");
        var store = ShareServerState.Pulls(services); uint player = context.Caller.Player.Value; string token = context.Args.GetString("token");
        try
        {
            string action = Phase(context.Args);
            if (action == "picture") return await BlueprintThumbnails.Read(services, context, library);
            if (action == "list")
            {
                var names = services.Schematics.Names(context.Caller.Player); int offset = Math.Max(0, context.Args.GetInt("offset"));
                var rows = names.Skip(offset).Take(12).Select(name => new SchematicListing(name, context.Caller.Name, 0, DateTimeOffset.UnixEpoch)).ToArray();
                return OperationOutcome.Done("Your server copies.", data: ShareLibraryOperation.Listing(new(rows, names.Count), offset));
            }
            if (action == "begin")
            {
                if (store.Contains(player, token)) return OperationOutcome.Done("Resuming blueprint download…", data: store.Info(player, token));
                if (!ShareRequestBudget.Take(context, "pull.starts", 2, 1)) return OperationOutcome.Refused(RefusalCode.RateLimited, "Wait a moment before downloading another blueprint.");
                string name = context.Args.NamedOr("name", 1) ?? ""; byte[] bytes;
                if (library)
                {
                    // Load and check off the tick: a library file can be 8 MiB of packed cells.
                    name = ShareServerLibrary.PlainName(name); var shelf = services.Library; bool found = false; byte[] loaded = [];
                    found = await Task.Run(() => shelf.TryLoad(name, out loaded), context.Cancel); await context.NextTick();
                    context.Cancel.ThrowIfCancellationRequested();
                    if (!found) throw new InvalidDataException(shelf is ShareServerLibrary files && files.Contains(name)
                        ? "That server blueprint is damaged and cannot be copied. Ask the server's admin to save it again."
                        : "That blueprint is not in the server library.");
                    store.Begin(player, token, loaded);
                    return OperationOutcome.Done("Downloading blueprint…", data: store.Info(player, token));
                }
                else
                {
                    if (context.Args.GetBool("library")) throw new InvalidDataException("Choose the server library to download that blueprint.");
                    if (!services.Schematics.TryGet(context.Caller.Player, name, out bytes)) throw new InvalidDataException("That blueprint is not in your server copies.");
                }
                store.Begin(player, token, bytes, ready: false);
                try
                {
                    // Reserve the bounded slot before leaving the tick; pages remain unavailable until checked.
                    await Task.Run(() => ShareFiles.Validate(bytes), context.Cancel); await context.NextTick();
                    context.Cancel.ThrowIfCancellationRequested(); store.Validated(player, token);
                    return OperationOutcome.Done("Downloading blueprint…", data: store.Info(player, token));
                }
                catch
                {
                    await context.NextTick();
                    if (store.Contains(player, token)) store.Drop(player);
                    throw;
                }
            }
            if (action == "part") return OperationOutcome.Done("Downloading blueprint…", data: store.Page(player, token, context.Args.GetInt("offset", -1)));
            if (action == "drop") { if (store.Contains(player, token)) store.Drop(player); return OperationOutcome.Done("Blueprint download ended."); }
            throw new InvalidDataException("Choose a blueprint download action.");
        }
        catch (InvalidDataException e) { return OperationOutcome.Refused(RefusalCode.BadArguments, e.Message); }
    }
}
