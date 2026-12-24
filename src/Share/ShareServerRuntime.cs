using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Kiln;
using KilnShaper.Core.Texts;
using KilnShaper.Operations;
using KilnShaper.Ops;
using KilnShaper.Protocol;
using KilnShaper.Server;

namespace KilnShaper.Share;

/// <summary>One store per server services instance, not per operation or static player identity.</summary>
internal static class ShareServerState
{
    private static readonly ConditionalWeakTable<ShaperServices, ShareTransferStore> Stores = new();
    private static readonly ConditionalWeakTable<ShaperServices, SharePullStore> PullStores = new();
    public static ShareTransferStore For(ShaperServices services, Func<long>? clock = null) => Stores.GetValue(services, _ => new(clock));
    public static SharePullStore Pulls(ShaperServices services, Func<long>? clock = null) => PullStores.GetValue(services, _ => new(clock));
}

[ServerOnly]
public sealed class ShareServerRuntime : IShaperServerFeature
{
    private readonly ShareTransferStore store;
    private readonly SharePullStore pulls;
    private readonly ClipboardMemory memory;
    private long nextMemory;
    private readonly ModContext context;
    private readonly IDisposable left, stopping;
    public ShareServerRuntime(ModContext context, ShaperServices services)
    {
        this.context = context;
        services.Library = new ShareServerLibrary(Path.Combine(context.DataDirectory, "schematics"));
        Permissions.Register(ShareLibraryOperation.Permission, PermissionLevel.Admin, ShaperLocale.Get("share.permission"));
        store = ShareServerState.For(services); pulls = ShareServerState.Pulls(services); memory = ClipboardMemory.For(services);
        left = Events.On<PlayerLeftEvent>(e => { store.Drop(e.Player.Entity.Value); pulls.Drop(e.Player.Entity.Value); });
        stopping = Events.On<ServerStoppingEvent>(_ => { store.Dispose(); pulls.Dispose(); });
        context.Tick.Pre += Tick;
    }
    private void Tick(in TickInfo tick)
    {
        store.Sweep(); pulls.Sweep();
        long now = Environment.TickCount64;
        if (now < nextMemory) return;
        nextMemory = now + 1000;
        memory.Sweep(now);
    }
    public void Dispose() { context.Tick.Pre -= Tick; left.Dispose(); stopping.Dispose(); store.Dispose(); pulls.Dispose(); }
}

/// <summary>Only stages a personal schematic in M1's caller-scoped inbox. It never pastes or changes the world.</summary>
[ServerOnly]
public sealed class ShareTransferOperation(ShaperServices services) : ShaperOperation
{
    public override string Id => "share.transfer";
    public override string DisplayName => "Send a saved blueprint";
    public override ShaperTabs Tab => ShaperTabs.Schematics;
    public override OperationTraits Traits => OperationTraits.Free | OperationTraits.Import;
    public override string Usage => "share.transfer";
    public override OperationTraits TraitsFor(ShaperRequest request) => request.Args.GetString("action") == "pull"
        ? SharePullOperation.Phase(request.Args) == "list" ? OperationTraits.Read : OperationTraits.Free
        : request.Args.GetString("action") == ForgetAction ? OperationTraits.Free : Traits;
    /// <summary>The player drops a copy of theirs: <c>name</c>, or every one that is the file with this <c>sha256</c> and
    /// <c>length</c> (they deleted it on their PC). Unknown to servers before 1.11.3, which refuse it.</summary>
    internal const string ForgetAction = "forget";
    public override async Task<OperationOutcome> RunAsync(OperationContext context)
    {
        if (context.Args.GetString("action") == "pull") return await SharePullOperation.Run(services, context, library: false);
        if (context.Args.GetString("action") == ForgetAction) return await Forget(context);
        var store = ShareServerState.For(services); uint player = context.Caller.Player.Value;
        var args = context.Args; string token = args.GetString("token"), action = args.GetString("action");
        try
        {
            if (action == "begin")
            {
                // Said before the player sends all of it, not after.
                if (services.Schematics is MemorySchematicInbox inbox && args.GetInt("length") > inbox.MaxBytesTotal) throw TextErrors.InvalidData(TextRef.Of("share.transfer.cannot_keep"), "The server cannot keep this blueprint. Try a smaller one.");
                store.Begin(player, token, args.GetInt("length"), args.GetInt("header"), args.GetString("sha256"), context.Grant.MaxCells);
            }
            else
            {
                var transfer = store.Get(player, token);
                if (action == "drop") { store.Drop(player); return OperationOutcome.Done(ShaperLocale.In(context.Language, "share.transfer.canceled")); }
                if (action is "header" or "file")
                {
                    var page = ShareTransferPages.Decode(args); store.Charge(player, token, page.Bytes.Length);
                    if (action == "file") transfer.AddFile(page.Offset, page.Bytes);
                    else if (transfer.AppendHeader(page.Offset, page.Bytes))
                    {
                        await context.OffTick("shaper.share.check", cancel => { transfer.CheckHeader(cancel); return true; });
                        StillRunning(); transfer.AcceptHeader();
                    }
                }
                else if (action == "finish")
                {
                    string name = args.GetString("name");
                    if (!MemorySchematicInbox.ValidName(name)) throw TextErrors.InvalidData(TextRef.Of("share.transfer.short_name"), "Choose a shorter blueprint name without control characters.");
                    if (!transfer.TryFinish()) return OperationOutcome.Refused(RefusalCode.Busy, ShaperLocale.In(context.Language, "share.pull.checking"));
                    byte[] bytes = await context.OffTick("shaper.share.check", cancel => transfer.Finish(cancel));
                    StillRunning();
                    bool replaced = services.Schematics.TryGet(context.Caller.Player, name, out _);
                    if (!services.Schematics.Accept(context.Caller.Player, name, bytes)) throw TextErrors.InvalidData(TextRef.Of("share.transfer.cannot_keep"), "The server cannot keep this blueprint. Try a smaller one.");
                    store.Drop(player);
                    return OperationOutcome.Done(replaced ? ShaperLocale.In(context.Language, "share.transfer.sent_replaced")
                        : ShaperLocale.In(context.Language, "share.transfer.sent"), data: new ShaperArgs().Set("name", name).Set("replaced", replaced));
                }
                else throw TextErrors.InvalidData(TextRef.Of("share.transfer.bad_action"), "Choose a blueprint transfer action.");

                // A disconnect, world stop, timeout or newer transfer invalidates a check that ran off the tick.
                void StillRunning()
                {
                    if (!ReferenceEquals(store.Get(player, token), transfer)) throw TextErrors.InvalidData(TextRef.Of("share.transfer.ended"), "The blueprint transfer ended. Try again.");
                    context.Cancel.ThrowIfCancellationRequested();
                }
            }
            var active = store.Get(player, token);
            return OperationOutcome.Done(ShaperLocale.In(context.Language, "share.transfer.sending"), data: new ShaperArgs().Set("header.offset", active.HeaderOffset).Set("file.offset", active.FileOffset).Set("header.ready", active.HeaderReady));
        }
        catch (Exception e) when (e is InvalidDataException or ArgumentException or ObjectDisposedException)
        {
            // A stale token must not cancel a newer transfer owned by the same player.
            try { store.Get(player, token); store.Drop(player); } catch (InvalidDataException) { }
            return OperationOutcome.Refused(RefusalCode.BadArguments, OperationText.Error(context.Language, e));
        }
    }

    private async Task<OperationOutcome> Forget(OperationContext context)
    {
        if (!ShareRequestBudget.Take(context, "forget", 4, 2)) return OperationOutcome.Refused(RefusalCode.RateLimited, ShaperLocale.In(context.Language, "share.pull.wait"));
        var (inbox, player, args) = (services.Schematics, context.Caller.Player, context.Args);
        int gone = 0;
        if (args.GetString("sha256") is { Length: 64 } hash)
        {
            // By content: a copy of the same name can be another build.
            int length = args.GetInt("length");
            var copies = new List<(string Name, byte[] Bytes)>();
            foreach (string name in inbox.Names(player))
                if (inbox.TryGet(player, name, out var bytes) && bytes.Length == length) copies.Add((name, bytes));
            var same = copies.Count == 0 ? [] : await context.OffTick("shaper.share.check", cancel => copies.Where(c =>
            {
                cancel.ThrowIfCancellationRequested();
                return Convert.ToHexString(SHA256.HashData(c.Bytes)).Equals(hash, StringComparison.OrdinalIgnoreCase);
            }).ToArray());
            foreach (var (name, bytes) in same) // one replaced meanwhile is another build
                if (inbox.TryGet(player, name, out var now) && ReferenceEquals(now, bytes) && inbox.Remove(player, name)) gone++;
        }
        else if (args.GetString("name") is { Length: > 0 } name && inbox.Remove(player, name)) gone = 1;
        return OperationOutcome.Done(gone > 0 ? ShaperLocale.In(context.Language, "share.transfer.forgot") : ShaperLocale.In(context.Language, "share.transfer.nothing_to_forget"),
            data: new ShaperArgs().Set("gone", gone));
    }
}
