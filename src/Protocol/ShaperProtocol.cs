using Kiln;

namespace KilnShaper.Protocol;

/// <summary>Kiln Shaper's one NetChannel: its name, version and message table. Both sides call <see cref="Open"/>, so
/// the message ids (registration order) always match.</summary>
/// <remarks>
/// Versioning: <see cref="ShaperHello"/> carries <see cref="Version"/>. A server that hears another number answers with a
/// grant that can't use Shaper and <see cref="MismatchText"/>, and refuses that player's requests with
/// <see cref="RefusalCode.ProtocolMismatch"/>, so nothing it can't read (a curve selection, since version 2) is ever sent to
/// it; the client shows the same words (<see cref="ClientGrant"/>). The channel's own version is <see cref="ChannelVersion"/>
/// and never changes: a client on another channel version would not reach the channel at all and would hear nothing. So
/// <see cref="ShaperHello"/>, <see cref="ShaperWelcome"/> and <see cref="ShaperRefusal"/> keep their layout and ids for
/// good. Append new messages at the end of <see cref="Open"/>; changing a message's fields bumps <see cref="Version"/>. What
/// a peer can do without may trail a message with no bump (<see cref="AnswerNames"/>): an older peer leaves it unread. A
/// message a peer may lack and do without (<see cref="ShaperLanguage"/>) is appended with no bump: Kiln drops a message
/// whose id the receiving channel has no type for, so an older peer ignores it.
/// </remarks>
public static class ShaperProtocol
{
    /// <summary>The channel name.</summary>
    public const string ChannelName = "kiln-shaper:main";

    /// <summary>The wire protocol version (the channel version and <see cref="ShaperHello.Protocol"/>).</summary>
    /// <remarks>2 (s7-curve): selections may be curves (<see cref="CurveWire"/>), which a version 1 client can't read.</remarks>
    public const int Version = 2;

    /// <summary>The channel's own version, fixed at "1" so a client on another <see cref="Version"/> still reaches the
    /// server and is told to update (see the remarks above).</summary>
    public const string ChannelVersion = "1";

    /// <summary>What a player hears when the client and the server speak different protocol versions, in English
    /// (<c>errors.protocol_mismatch</c>; the server says it in the player's language with <see cref="MismatchIn"/>, a client
    /// in its own in <see cref="ClientGrant"/>).</summary>
    public static string MismatchText => MismatchIn(ShaperLocale.English);

    /// <summary><see cref="MismatchText"/> in <paramref name="language"/> (a player's, on the server).</summary>
    public static string MismatchIn(string? language) => ShaperLocale.In(language, "errors.protocol_mismatch");

    /// <summary>The grant a client works with after <paramref name="welcome"/>: the server's, or none with
    /// <see cref="MismatchText"/> when the server speaks another protocol version (an older server says it in its own words,
    /// or not at all).</summary>
    public static ShaperGrant ClientGrant(ShaperWelcome welcome)
    {
        ArgumentNullException.ThrowIfNull(welcome);
        return welcome.Protocol == Version ? welcome.Grant : ShaperGrant.None with { Text = ShaperLocale.Get("errors.protocol_mismatch") };
    }

    /// <summary>The largest message either side sends (Kiln's default channel limit).</summary>
    public const int MaxMessageBytes = 256 * 1024;

    /// <summary>The byte budget of one preview page (Kiln.Build's <c>BuildSurface.Pages</c>): below
    /// <see cref="MaxMessageBytes"/>, leaving room for <see cref="ShaperPreviewPage"/>'s own fields.</summary>
    public const int PreviewPageBytes = 60_000;

    /// <summary>The byte budget of one <see cref="ShaperChunk"/>'s data.</summary>
    public const int ChunkBytes = 60_000;

    /// <summary>The longest op id, argument key or text field the decoders accept, in UTF-8 bytes.</summary>
    public const int MaxText = 4096;

    /// <summary>The most arguments one request carries.</summary>
    public const int MaxArgs = 64;

    /// <summary>The most polygon corners a selection carries.</summary>
    public const int MaxPolygon = 256;

    /// <summary>The most points a curve selection carries (core's <c>Curve.MaxPoints</c>).</summary>
    public const int MaxCurvePoints = KilnShaper.Core.Selections.Curve.MaxPoints;

    /// <summary>In any answer's data, once after the player's copy changed its size: "x,y,z" cells, or "none" for no copy. The ghost of
    /// Paste is as big. A client that doesn't know the key leaves it.</summary>
    public const string CopySizeKey = "clipboard.size";

    /// <summary>In the answer to an admin whose change something protected stopped, when that very change goes through with
    /// <see cref="RequestFlags.IncludeProtected"/>. For an undo or a redo it is the change that was stopped (its history id), for
    /// an object tool 1. A server that can't do it never sends it, so the panel offers only what works.</summary>
    public const string AnywayKey = "anyway";

    /// <summary>With <see cref="AnywayKey"/>, for an undo or a redo: only what is protected, without what to do about it.</summary>
    public const string AnywayWhyKey = "anyway.why";

    /// <summary>With <see cref="AnywayKey"/>, for an undo or a redo: the sentence of the answer that says what to type. A client that
    /// has a button for it says where that is instead (<see cref="AnywayWords"/>).</summary>
    public const string AnywayTypedKey = "anyway.typed";

    /// <summary>In the answer of a change that found nothing in the area while what it looks for lies right under it: the sentence
    /// of the answer that says how to lower the area with the game's default keys. A client puts the player's own in its place
    /// (<see cref="Ops.UnderArea.Local"/>); one that doesn't know it shows the sentence as it is.</summary>
    public const string UnderHowKey = "under.how";

    /// <summary>With <see cref="UnderHowKey"/>: how many cells down it lies.</summary>
    public const string UnderDepthKey = "under.depth";

    /// <summary>Opens the channel and registers every message in a fixed order, with the handlers the caller gives (null
    /// handlers register the message for sending only).</summary>
    public static NetChannel Open(ShaperHandlers handlers)
    {
        ArgumentNullException.ThrowIfNull(handlers);
        return Network.Channel(ChannelName, ChannelVersion,
                required: true, maxMessageBytes: MaxMessageBytes)
            .Register<ShaperHello>(handlers.Hello, NetDirection.ToServer)
            .Register<ShaperWelcome>(handlers.Welcome, NetDirection.ToClient)
            .Register<ShaperRequest>(handlers.Request, NetDirection.ToServer)
            .Register<ShaperProgress>(handlers.Progress, NetDirection.ToClient)
            .Register<ShaperResult>(handlers.Result, NetDirection.ToClient)
            .Register<ShaperRefusal>(handlers.Refusal, NetDirection.ToClient)
            .Register<ShaperCancel>(handlers.Cancel, NetDirection.ToServer)
            .Register<ShaperSelectionState>(handlers.Selection, NetDirection.ToClient)
            .Register<ShaperPreviewPage>(handlers.Preview, NetDirection.ToClient)
            .Register<ShaperChunk>(handlers.Chunk, NetDirection.Both)
            // Appended without a version bump (ShaperLanguage's remarks): an older peer has no type for this id and drops it.
            .Register<ShaperLanguage>(handlers.Language, NetDirection.ToServer);
    }
}

/// <summary>The handlers <see cref="ShaperProtocol.Open"/> registers; a side leaves the other side's handlers null.</summary>
public sealed class ShaperHandlers
{
    /// <summary>Server: a client said hello.</summary>
    public Action<ShaperHello, NetContext>? Hello { get; init; }

    /// <summary>Client: what the server lets this player do.</summary>
    public Action<ShaperWelcome, NetContext>? Welcome { get; init; }

    /// <summary>Server: an operation request.</summary>
    public Action<ShaperRequest, NetContext>? Request { get; init; }

    /// <summary>Client: a running job's progress.</summary>
    public Action<ShaperProgress, NetContext>? Progress { get; init; }

    /// <summary>Client: a request's result.</summary>
    public Action<ShaperResult, NetContext>? Result { get; init; }

    /// <summary>Client: a request the server refused, with the reason.</summary>
    public Action<ShaperRefusal, NetContext>? Refusal { get; init; }

    /// <summary>Server: cancel a running job.</summary>
    public Action<ShaperCancel, NetContext>? Cancel { get; init; }

    /// <summary>Client: the player's selection as the server holds it.</summary>
    public Action<ShaperSelectionState, NetContext>? Selection { get; init; }

    /// <summary>Client: one page of a preview's surface faces.</summary>
    public Action<ShaperPreviewPage, NetContext>? Preview { get; init; }

    /// <summary>Either side: one part of a large payload (an uploaded schematic, a clipboard).</summary>
    public Action<ShaperChunk, NetContext>? Chunk { get; init; }

    /// <summary>Server: the game language a client's player reads.</summary>
    public Action<ShaperLanguage, NetContext>? Language { get; init; }
}
