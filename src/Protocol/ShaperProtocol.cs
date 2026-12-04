using Kiln;

namespace KilnShaper.Protocol;

/// <summary>Kiln Shaper's one NetChannel: its name, version and message table. Both sides call <see cref="Open"/>, so
/// the message ids (registration order) always match.</summary>
/// <remarks>
/// Versioning: the channel's version is <see cref="Version"/>. A client on another version does not reach the channel at
/// all (Kiln's mod sync), and <see cref="ShaperHello"/> carries the same number so the server can refuse a request with
/// <see cref="RefusalCode.ProtocolMismatch"/> in plain words instead of dropping it. Append new messages at the end of
/// <see cref="Open"/>; changing a message's fields bumps <see cref="Version"/>.
/// </remarks>
public static class ShaperProtocol
{
    /// <summary>The channel name.</summary>
    public const string ChannelName = "kiln-shaper:main";

    /// <summary>The wire protocol version (the channel version and <see cref="ShaperHello.Protocol"/>).</summary>
    public const int Version = 1;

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

    /// <summary>Opens the channel and registers every message in a fixed order, with the handlers the caller gives (null
    /// handlers register the message for sending only).</summary>
    public static NetChannel Open(ShaperHandlers handlers)
    {
        ArgumentNullException.ThrowIfNull(handlers);
        return Network.Channel(ChannelName, Version.ToString(System.Globalization.CultureInfo.InvariantCulture),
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
            .Register<ShaperChunk>(handlers.Chunk, NetDirection.Both);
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
}
