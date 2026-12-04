using KilnShaper.Protocol;

namespace KilnShaper.Operations;

/// <summary>Commands the player's own game has to run, such as <c>/sh schem load &lt;share code&gt;</c>, where the client
/// fetches the code over HTTPS. Kiln has no client-side chat command hook, so a typed command reaches the server first.
/// The server operation answers <see cref="Forward"/>, and the server sends that result to the player's client half
/// (also for a chat command). The client half then offers it to <c>IShaperClientFeature.TryCommand</c>, and the
/// feature does the client's part (fetch, then upload into <see cref="IServerSchematicInbox"/>). The panel can call its
/// feature directly instead.</summary>
public static class ClientCommand
{
    /// <summary>Result data key: the operation the client should run (its arguments are the rest of the data).</summary>
    public const string Key = "client.run";

    /// <summary>A result that hands the request (op and arguments) to the player's client.</summary>
    public static OperationOutcome Forward(OperationContext ctx, string text)
    {
        var data = new ShaperArgs();
        foreach (var (k, v) in ctx.Args.Items)
        {
            if (data.Count >= ShaperProtocol.MaxArgs - 1) break;
            if (k != Key) data.Set(k, v);
        }
        data.Set(Key, ctx.Request.Op);
        return OperationOutcome.Done(text, data: data);
    }

    /// <summary>Whether a result hands a command to the client: <paramref name="op"/> and <paramref name="args"/> (without the
    /// marker).</summary>
    public static bool IsForward(ShaperArgs? data, out string op, out ShaperArgs args)
    {
        op = data?.Get(Key) ?? "";
        args = new ShaperArgs();
        if (op.Length == 0) return false;
        foreach (var (k, v) in data!.Items)
            if (k != Key) args.Set(k, v);
        return true;
    }
}
