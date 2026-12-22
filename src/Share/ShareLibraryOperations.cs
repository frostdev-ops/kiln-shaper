using System.Security.Cryptography;
using Kiln;
using KilnShaper.Core.Texts;
using KilnShaper.Operations;
using KilnShaper.Protocol;
using KilnShaper.Server;

namespace KilnShaper.Share;

[ServerOnly]
public sealed class ShareLibraryOperation(ShaperServices services) : ShaperOperation
{
    public const string Permission = "shaper.schematics.server";
    public override string Id => "share.library";
    public override string DisplayName => "Server library";
    public override ShaperTabs Tab => ShaperTabs.Schematics;
    public override OperationTraits Traits => OperationTraits.Read;
    public override OperationTraits TraitsFor(ShaperRequest request) => Action(request.Args) == "list" || Action(request.Args) == "pull" && SharePullOperation.Phase(request.Args) == "list"
        ? OperationTraits.Read : OperationTraits.Free;
    public override string PermissionNode => Permission;
    public override string Usage => "share.library list|save|delete|pull <name> [confirm]";
    private static string Action(ShaperArgs args) => (args.NamedOr("action", 0) ?? "list").ToLowerInvariant();
    public override async Task<OperationOutcome> RunAsync(OperationContext context)
    {
        string action = Action(context.Args);
        // Files are read, checked and written off the tick; a refusal's words come from what is known here.
        var library = services.Library;
        if (!library.Available) return await No(RefusalCode.Unavailable, library.WhyUnavailableIn(context.Language));
        if (action == "pull") return context.Caller.FromCommand
            ? ClientCommand.Forward(context, ShaperLocale.In(context.Language, "share.library.pulling"))
            : await SharePullOperation.Run(services, context, library: true);
        if (action == "list")
        {
            int offset = Math.Max(0, context.Args.GetInt("offset")); var page = await context.OffTick("shaper.library", _ => library.List(offset, 12));
            return await Done(ShaperLocale.In(context.Language, "share.library.listed"), Listing(page, offset));
        }
        if (action is not ("save" or "delete")) return await No(RefusalCode.BadArguments, ShaperLocale.In(context.Language, "share.library.bad_action"));
        if (!ShareRequestBudget.Take(context, "library.changes", 8, 2)) return await No(RefusalCode.RateLimited, ShaperLocale.In(context.Language, "share.library.wait"));
        string given = context.Args.NamedOr("name", 1) ?? "", name = ShareServerLibrary.PlainName(given);
        if (!ShareServerLibrary.SafeName(name)) return await No(RefusalCode.BadArguments, ShaperLocale.In(context.Language, "share.library.bad_name"));
        var own = library as ShareServerLibrary;
        bool exists = own?.Contains(name) ?? await context.OffTick("shaper.library", _ => library.TryLoad(name, out byte[] _));
        // A building named "confirm" is a target, not consent. Only an unconsumed command word confirms.
        bool confirmed = context.Caller.FromCommand
            ? context.Args.Items.Any(p => p.Key.StartsWith('#') && (p.Key != "#0" || context.Args.Get("action") is not null)
                && (p.Key != "#1" || context.Args.Get("name") is not null) && p.Value.Equals("confirm", StringComparison.OrdinalIgnoreCase))
            : context.Args.GetBool("confirm");
        if ((action == "delete" || exists) && !confirmed) return await Ask();
        Task<OperationOutcome> Ask()
        {
            string ask = action == "delete" ? ShaperLocale.In(context.Language, "share.library.confirm_remove", name)
                : ShaperLocale.In(context.Language, "share.library.confirm_replace", name);
            return Done(ask + " " + (context.Caller.FromCommand
                ? ShaperLocale.In(context.Language, "share.library.confirm_command", action, name)
                : ShaperLocale.In(context.Language, "share.library.confirm_choose")), new ShaperArgs().Set("confirm", true).Set("action", action).Set("name", name));
        }
        if (action == "save")
        {
            // A server copy called "My House" is typed as my_house; the library always stores the plain name.
            string? copy = services.Schematics.TryGet(context.Caller.Player, given, out _) ? given
                : services.Schematics.Names(context.Caller.Player).FirstOrDefault(n => ShareServerLibrary.PlainName(n) == name);
            if (copy is null || !services.Schematics.TryGet(context.Caller.Player, copy, out var bytes)) return await No(RefusalCode.BadArguments, ShaperLocale.In(context.Language, "share.library.send_first"));
            var (builder, maxCells) = (context.Caller.Name, context.Grant.MaxCells);
            var result = await context.OffTick("shaper.library", _ =>
            {
                if (own is not null) return own.Save(name, bytes, builder, maxCells, replace: confirmed);
                try { ShareFiles.Validate(bytes, maxCells); }
                catch (InvalidDataException e) { return ShareServerLibrary.Failed(e, TextRef.Of("share.library.save_failed")); }
                return library.Save(name, bytes, builder);
            });
            if (result is null) return await Ask(); // saved by someone else in the meantime
            return result.Ok ? await Done(result.TextIn(context.Language), new ShaperArgs().Set("replaced", exists)) : await No(RefusalCode.BadArguments, result.TextIn(context.Language));
        }
        var deleted = await context.OffTick("shaper.library", _ => library.Delete(name));
        return deleted.Ok ? await Done(deleted.TextIn(context.Language)) : await No(RefusalCode.BadArguments, deleted.TextIn(context.Language));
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

/// <summary>A caller-scoped immutable pull snapshot, one per player. The last page can be replayed after a lost reply; the same token
/// resumes the existing snapshot. All access is on the server tick, including the idle expiry sweep.</summary>
public sealed class SharePullStore(Func<long>? clock = null) : IDisposable
{
    private sealed record Entry(string Token, byte[] Bytes)
    {
        public long Touched { get; set; }
        public int Offset { get; set; }
        public int LastOffset { get; set; } = -1;
        public string? Hash { get; set; }
        public long Window { get; set; }
        public int Sent { get; set; }
        public bool Ready { get; set; }
    }
    private readonly Dictionary<uint, Entry> entries = [];
    private long Now => clock?.Invoke() ?? Environment.TickCount64;
    /// <param name="hash">The file's SHA-256 when it is known already.</param>
    /// <param name="own">The store may keep <paramref name="bytes"/> itself: nobody changes them (the inbox's and the library's
    /// never change).</param>
    public void Begin(uint player, string token, byte[] bytes, bool ready = true, string? hash = null, bool own = false)
    {
        Sweep();
        if (entries.TryGetValue(player, out var old) && old.Token == token) { old.Touched = Now; return; }
        if (token.Length is < 1 or > 64 || bytes.Length is < 20 or > ShareFiles.MaxFileBytes || entries.ContainsKey(player))
            throw TextErrors.InvalidData(TextRef.Of("share.pull.busy"), "A blueprint download is already running. Wait until it's done, or stop it first.");
        entries.Add(player, new(token, own ? bytes : bytes.ToArray()) { Touched = Now, Ready = ready, Hash = hash });
    }
    internal void Validated(uint player, string token, string hash)
    {
        if (!Contains(player, token)) throw TextErrors.InvalidData(TextRef.Of("share.pull.gone"), "The blueprint download ended. Try again.");
        entries[player].Ready = true; entries[player].Hash = hash;
    }
    public bool Contains(uint player, string token) { Sweep(); return entries.TryGetValue(player, out var entry) && entry.Token == token; }
    public ShaperArgs Info(uint player, string token)
    {
        Sweep();
        if (!entries.TryGetValue(player, out var entry) || entry.Token != token) throw TextErrors.InvalidData(TextRef.Of("share.pull.gone"), "The blueprint download ended. Try again.");
        if (!entry.Ready) throw TextErrors.InvalidData(TextRef.Of("share.pull.checking"), "The server is still checking this blueprint. Wait a moment.");
        entry.Touched = Now;
        return new ShaperArgs().Set("length", entry.Bytes.Length).Set("sha256", entry.Hash ??= Convert.ToHexString(SHA256.HashData(entry.Bytes))).Set("offset", entry.Offset);
    }
    public ShaperArgs Page(uint player, string token, int offset)
    {
        Sweep();
        if (!entries.TryGetValue(player, out var entry) || entry.Token != token) throw TextErrors.InvalidData(TextRef.Of("share.pull.gone"), "The blueprint download ended. Try again.");
        if (!entry.Ready) throw TextErrors.InvalidData(TextRef.Of("share.pull.checking"), "The server is still checking this blueprint. Wait a moment.");
        if (offset < 0 || offset >= entry.Bytes.Length || offset != entry.Offset && offset != entry.LastOffset) throw TextErrors.InvalidData(TextRef.Of("share.pull.order"), "Download the blueprint pages in order.");
        int length = Math.Min(ShareTransferPages.PageBytes, entry.Bytes.Length - offset); long window = Now / 1000;
        if (entry.Window != window) { entry.Window = window; entry.Sent = 0; }
        if (length > ShareTransferStore.BytesPerSecond - entry.Sent) throw TextErrors.InvalidData(TextRef.Of("share.pull.too_fast"), "The download is going too quickly. Wait a moment and try again.");
        entry.Sent += length; entry.Touched = Now; entry.LastOffset = offset; entry.Offset = offset + length;
        return ShareTransferPages.Encode(new(offset, entry.Bytes[offset..entry.Offset])).Set("next", entry.Offset == entry.Bytes.Length ? -1 : entry.Offset);
    }
    public void Sweep()
    {
        foreach (var player in entries.Where(p => Now - p.Value.Touched > ShareTransferStore.IdleMilliseconds).Select(p => p.Key).ToArray()) Drop(player);
    }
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
        if (!ShareRequestBudget.Take(context, "pull.requests")) return OperationOutcome.Refused(RefusalCode.RateLimited, ShaperLocale.In(context.Language, "share.pull.too_many"));
        var store = ShareServerState.Pulls(services); uint player = context.Caller.Player.Value; string token = context.Args.GetString("token");
        try
        {
            string action = Phase(context.Args);
            if (action == "picture") return await BlueprintThumbnails.Read(services, context, library);
            if (action == "list")
            {
                var names = services.Schematics.Names(context.Caller.Player); int offset = Math.Max(0, context.Args.GetInt("offset"));
                var rows = names.Skip(offset).Take(12).Select(name => new SchematicListing(name, context.Caller.Name, 0, DateTimeOffset.UnixEpoch)).ToArray();
                return OperationOutcome.Done(ShaperLocale.In(context.Language, "share.pull.copies"), data: ShareLibraryOperation.Listing(new(rows, names.Count), offset));
            }
            if (action == "begin")
            {
                if (store.Contains(player, token)) return OperationOutcome.Done(ShaperLocale.In(context.Language, "share.pull.resuming"), data: store.Info(player, token));
                if (!ShareRequestBudget.Take(context, "pull.starts", 2, 1)) return OperationOutcome.Refused(RefusalCode.RateLimited, ShaperLocale.In(context.Language, "share.pull.wait"));
                string name = context.Args.NamedOr("name", 1) ?? ""; byte[] bytes;
                if (library)
                {
                    // Load and check off the tick: a library file can be 8 MiB of packed cells.
                    name = ShareServerLibrary.PlainName(name); var shelf = services.Library; bool found = false; byte[] loaded = [];
                    string hash = "";
                    found = await context.OffTick("shaper.share.check", _ =>
                    {
                        if (!shelf.TryLoad(name, out loaded)) return false;
                        hash = Convert.ToHexString(SHA256.HashData(loaded));
                        return true;
                    });
                    context.Cancel.ThrowIfCancellationRequested();
                    if (!found) throw shelf is ShareServerLibrary files && files.Contains(name)
                        ? TextErrors.InvalidData(TextRef.Of("share.pull.damaged"), "That server blueprint is damaged and cannot be copied. Ask the server's admin to save it again.")
                        : TextErrors.InvalidData(TextRef.Of("share.not_in_library"), "That blueprint is not in the server library.");
                    store.Begin(player, token, loaded, hash: hash, own: true);
                    return OperationOutcome.Done(ShaperLocale.In(context.Language, "share.pull.downloading"), data: store.Info(player, token));
                }
                else
                {
                    if (context.Args.GetBool("library")) throw TextErrors.InvalidData(TextRef.Of("share.pull.choose_library"), "Choose the server library to download that blueprint.");
                    if (!services.Schematics.TryGet(context.Caller.Player, name, out bytes)) throw TextErrors.InvalidData(TextRef.Of("share.not_in_copies"), "That blueprint is not in your server copies.");
                }
                store.Begin(player, token, bytes, ready: false, own: true);
                try
                {
                    // Reserve the bounded slot before leaving the tick; pages remain unavailable until checked.
                    string hash = await context.OffTick("shaper.share.check", cancel => { ShareFiles.Validate(bytes, cancel: cancel); return Convert.ToHexString(SHA256.HashData(bytes)); });
                    context.Cancel.ThrowIfCancellationRequested(); store.Validated(player, token, hash);
                    return OperationOutcome.Done(ShaperLocale.In(context.Language, "share.pull.downloading"), data: store.Info(player, token));
                }
                catch
                {
                    if (store.Contains(player, token)) store.Drop(player);
                    throw;
                }
            }
            if (action == "part") return OperationOutcome.Done(ShaperLocale.In(context.Language, "share.pull.downloading"), data: store.Page(player, token, context.Args.GetInt("offset", -1)));
            if (action == "drop") { if (store.Contains(player, token)) store.Drop(player); return OperationOutcome.Done(ShaperLocale.In(context.Language, "share.pull.ended")); }
            throw TextErrors.InvalidData(TextRef.Of("share.pull.bad_action"), "Choose a blueprint download action.");
        }
        catch (InvalidDataException e) { return OperationOutcome.Refused(RefusalCode.BadArguments, OperationText.Error(context.Language, e)); }
    }
}
