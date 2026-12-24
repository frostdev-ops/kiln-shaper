using Kiln;

namespace KilnShaper.Protocol;

/// <summary>Why the server refused a request. The <see cref="ShaperRefusal.Text"/> says it in plain words for the
/// player; the code is for the client's logic (which panel to open, whether to retry).</summary>
public enum RefusalCode : byte
{
    /// <summary>Not a refusal.</summary>
    None = 0,
    /// <summary>The client speaks another protocol version.</summary>
    ProtocolMismatch = 1,
    /// <summary>World editing is not available here now (no world, or Kiln.Build is off on this build).</summary>
    Unavailable = 2,
    /// <summary>No operation has that id.</summary>
    UnknownOperation = 3,
    /// <summary>The operation exists but is not built yet.</summary>
    NotReady = 4,
    /// <summary>The player lacks a permission node.</summary>
    NoPermission = 5,
    /// <summary>The player's group may not use this panel tab.</summary>
    TabNotAllowed = 6,
    /// <summary>The operation needs a selection and there is none.</summary>
    NoSelection = 7,
    /// <summary>Over the group's selection size.</summary>
    TooLarge = 8,
    /// <summary>Over the group's operations per minute or brush strokes per second.</summary>
    RateLimited = 9,
    /// <summary>A job of this player still runs.</summary>
    Busy = 10,
    /// <summary>The edit touches a base the player may not edit.</summary>
    Base = 11,
    /// <summary>The group may edit only inside its own bases, and the edit reaches outside them.</summary>
    OutsideOwnBases = 12,
    /// <summary>The edit would destroy a protected object (a Flame Altar, a chest with items).</summary>
    Protected = 13,
    /// <summary>The group may not place or change props.</summary>
    NoProps = 14,
    /// <summary>The group may not import schematics.</summary>
    NoImport = 15,
    /// <summary>The request's arguments are missing or wrong.</summary>
    BadArguments = 16,
    /// <summary>The world refused the edit (Kiln.Build's refusal).</summary>
    WorldRefused = 17,
    /// <summary>The operation failed.</summary>
    Failed = 18,
    /// <summary>Nothing to do (an empty history, an empty clipboard).</summary>
    Nothing = 19,
    /// <summary>A preview was asked of an operation that has none (it never ran).</summary>
    NoPreview = 20,
    /// <summary>Survival mode: the player lacks the required terrain or building block items, or the material has no item.</summary>
    InsufficientMaterials = 21,
}

/// <summary>Switches a request carries.</summary>
[Flags]
public enum RequestFlags : byte
{
    /// <summary>None.</summary>
    None = 0,
    /// <summary>A temporary edit (<c>BuildFlags.Transient</c>): gone at the next restart. Without it the edit is kept.</summary>
    Temporary = 1,
    /// <summary>An admin's "include protected" for this edit: destructive operations may touch altars and occupied chests.</summary>
    IncludeProtected = 2,
    /// <summary>Compute and send the preview only; change nothing.</summary>
    Preview = 4,
    /// <summary>Props placed by this edit give their item back when dismantled (admins, <c>shaper.props.refund</c>).</summary>
    Refund = 8,
}

/// <summary>The panel's tabs, also the areas a group's limits allow.</summary>
[Flags]
public enum ShaperTabs : ushort
{
    /// <summary>None.</summary>
    None = 0,
    /// <summary>Selections.</summary>
    Select = 1 << 0,
    /// <summary>Fills and shapes.</summary>
    Shape = 1 << 1,
    /// <summary>Brushes.</summary>
    Brush = 1 << 2,
    /// <summary>Copy, cut, paste.</summary>
    Clipboard = 1 << 3,
    /// <summary>The schematic library.</summary>
    Schematics = 1 << 4,
    /// <summary>Props.</summary>
    Props = 1 << 5,
    /// <summary>Loot chests.</summary>
    Chests = 1 << 6,
    /// <summary>Architect zones.</summary>
    Zones = 1 << 7,
    /// <summary>Tool and block tuning.</summary>
    Tuning = 1 << 8,
    /// <summary>Undo, redo, the history list.</summary>
    History = 1 << 9,
    /// <summary>Kept areas, the switches.</summary>
    Settings = 1 << 10,
    /// <summary>The builder tabs: everything but chests, zones and tuning.</summary>
    Builder = Select | Shape | Brush | Clipboard | Schematics | Props | History | Settings,
    /// <summary>Every tab.</summary>
    All = Builder | Chests | Zones | Tuning,
}

/// <summary>A job's state in <see cref="ShaperProgress"/>.</summary>
public enum ShaperJobState : byte
{
    /// <summary>Waiting for its turn or its tiles.</summary>
    Queued = 0,
    /// <summary>Writing.</summary>
    Running = 1,
    /// <summary>Canceled: putting back what it wrote.</summary>
    RollingBack = 2,
    /// <summary>Done (a <see cref="ShaperResult"/> follows).</summary>
    Done = 3,
}

/// <summary>Client to server, once the channel reaches the server: the client's protocol version.</summary>
/// <param name="Protocol">The client's <see cref="ShaperProtocol.Version"/>.</param>
/// <param name="ModVersion">The client's Kiln Shaper version, for the server's log.</param>
/// <param name="ReadsHand">The client reads its own held item (Kiln 32.17's <c>GameInput.HeldItem</c>), so the server need not
/// poll this player's hand for the Shaper Wand and Brush (s6-adopt). A trailing byte: an older server leaves it unread and an
/// older client sends none (read as false), so the protocol version stays.</param>
/// <param name="Brushes">How many numbered Shaper Brushes the client knows; the server never gives or picks a number above
/// it. A second trailing field: an older client sends none (read as 1).</param>
public sealed record ShaperHello(int Protocol, string ModVersion, bool ReadsHand = false, int Brushes = 1) : INetMessage<ShaperHello>
{
    /// <inheritdoc />
    public void Encode(NetWriter w) => w.VarInt(Protocol).String(ModVersion).Bool(ReadsHand).VarInt(Brushes);

    /// <inheritdoc />
    public static ShaperHello Decode(ref NetReader r)
    {
        int protocol = (int)r.VarInt();
        string version = r.String(64);
        bool readsHand = r.Remaining > 0 && r.Bool();
        return new(protocol, version, readsHand, r.Remaining > 0 ? (int)Math.Clamp(r.VarInt(), 1, int.MaxValue) : 1);
    }
}

/// <summary>What a server makes that older ones don't, where the client has to know before it asks.</summary>
[Flags]
public enum ServerCan : uint
{
    /// <summary>Up to 1.7.2: an arch always stands across X and leaves what is under it, a line runs between corners of its box.</summary>
    None = 0,
    /// <summary>An arch faces any side with a depth of its own, and a line runs between the two cells it is given.</summary>
    AimedShapes = 1,
    /// <summary>Raise, Lower and Level take an area taller than the marked one and change only the ground at the marked heights
    /// (<see cref="Panel.ShaperToolIds.Marked"/>).</summary>
    FollowsGround = 2,
    /// <summary>It keeps a setup for each numbered Shaper Brush (<see cref="Ops.BrushPreset.NumberKey"/>).</summary>
    NumberedBrushes = 4,
    /// <summary>It says where the ground meets a marked area (<see cref="AreaGroundData.Op"/>).</summary>
    AreaGround = 8,
    /// <summary>All this version makes.</summary>
    All = AimedShapes | FollowsGround | NumberedBrushes | AreaGround,
}

/// <summary>Server to client: what this player may do. Sent after <see cref="ShaperHello"/> and whenever the
/// permissions or the server's settings change.</summary>
/// <param name="Protocol">The server's <see cref="ShaperProtocol.Version"/>.</param>
/// <param name="Grant">The player's rights and limits.</param>
/// <param name="CellSize">The server grid's cell size in metres (0 when the world is not running).</param>
/// <param name="Origin">The server grid's origin (cell (0,0,0)'s low corner).</param>
public sealed record ShaperWelcome(int Protocol, ShaperGrant Grant, double CellSize = 0, WorldPosition Origin = default)
    : INetMessage<ShaperWelcome>
{
    /// <summary>What this server makes. A trailing field: an older server sends none (read as <see cref="ServerCan.None"/>) and an
    /// older client leaves it unread, so the protocol version stays.</summary>
    public ServerCan Can { get; init; } = ServerCan.All;

    /// <inheritdoc />
    public void Encode(NetWriter w)
    {
        w.VarInt(Protocol);
        Grant.Encode(w);
        w.Double(CellSize).Position(Origin).Bool(Grant.PropsRefund).Bool(Grant.RequireMaterials).VarUInt((uint)Can);
    }

    /// <inheritdoc />
    public static ShaperWelcome Decode(ref NetReader r)
    {
        int protocol = (int)r.VarInt();
        var grant = ShaperGrant.Decode(ref r);
        double cell = r.Double();
        if (!double.IsFinite(cell) || cell < 0 || cell > 64) throw new InvalidDataException("grid cell size");
        var origin = r.Position3();
        bool propsRefund = r.Remaining > 0 && r.Bool();
        bool requireMaterials = r.Remaining > 0 && r.Bool();
        grant = grant with { PropsRefund = propsRefund, RequireMaterials = requireMaterials };
        var can = r.Remaining > 0 ? (ServerCan)unchecked((uint)r.VarUInt()) : ServerCan.None;
        return new(protocol, grant, cell, origin) { Can = can };
    }
}

/// <summary>A player's rights and limits, as the server decided them (permission nodes and the group's limits in
/// <c>kiln-shaper-server.json</c>).</summary>
/// <param name="CanUse">The player may use Shaper at all (<c>shaper.use</c>).</param>
/// <param name="Admin">The player has <c>shaper.admin</c>: any base, "include protected", every tab.</param>
/// <param name="Group">The limits group that applies (its name in <c>kiln-shaper-server.json</c>).</param>
/// <param name="Tabs">The tabs the player may use.</param>
/// <param name="MaxCells">The largest selection in cells.</param>
/// <param name="OpsPerMinute">Operations per minute (0: no limit).</param>
/// <param name="StrokesPerSecond">Brush strokes per second (0: no limit).</param>
/// <param name="OwnBasesOnly">Edits must stay inside bases the player may build in.</param>
/// <param name="Bases">The player may edit inside bases (<c>shaper.bases</c>, or admin).</param>
/// <param name="Props">The player may place and change props.</param>
/// <param name="Import">The player may import schematics.</param>
/// <param name="Share">The player may share schematics (<c>shaper.share</c>).</param>
/// <param name="TemporaryDefault">The server's default for the Temporary switch.</param>
/// <param name="HistoryEntries">How many undo steps the server keeps per player.</param>
/// <param name="Text">A plain sentence for the panel ("You can use Shaper in your own bases.").</param>
public sealed record ShaperGrant(
    bool CanUse, bool Admin, string Group, ShaperTabs Tabs, long MaxCells, int OpsPerMinute, int StrokesPerSecond,
    bool OwnBasesOnly, bool Bases, bool Props, bool Import, bool Share, bool TemporaryDefault, int HistoryEntries,
    string Text)
{
    /// <summary>May enable item refunds for props; the server still checks the node for each request.</summary>
    public bool PropsRefund { get; init; }

    /// <summary>Survival mode material costs are active for this player on this server (Creative mode still overrides to free).</summary>
    public bool RequireMaterials { get; init; }

    /// <summary>No rights: what a client assumes before the server answers.</summary>
    public static ShaperGrant None { get; } = new(false, false, "", ShaperTabs.None, 0, 0, 0, true, false, false, false,
        false, false, 0, "");

    /// <summary>Writes the grant.</summary>
    public void Encode(NetWriter w)
    {
        byte bits = (byte)((CanUse ? 1 : 0) | (Admin ? 2 : 0) | (OwnBasesOnly ? 4 : 0) | (Bases ? 8 : 0) | (Props ? 16 : 0) |
                           (Import ? 32 : 0) | (Share ? 64 : 0) | (TemporaryDefault ? 128 : 0));
        w.Byte(bits).String(Group).UInt16((ushort)Tabs).VarInt(MaxCells).VarInt(OpsPerMinute).VarInt(StrokesPerSecond)
            .VarInt(HistoryEntries).String(Text);
    }

    /// <summary>Reads a grant.</summary>
    public static ShaperGrant Decode(ref NetReader r)
    {
        byte bits = r.Byte();
        string group = r.String(ShaperProtocol.MaxText);
        var tabs = (ShaperTabs)r.UInt16();
        long maxCells = r.VarInt();
        int ops = (int)r.VarInt(), strokes = (int)r.VarInt(), history = (int)r.VarInt();
        string text = r.String(ShaperProtocol.MaxText);
        return new((bits & 1) != 0, (bits & 2) != 0, group, tabs, maxCells, ops, strokes, (bits & 4) != 0, (bits & 8) != 0,
            (bits & 16) != 0, (bits & 32) != 0, (bits & 64) != 0, (bits & 128) != 0, history, text);
    }
}

/// <summary>Client to server: run an operation. Panel buttons, keys and chat commands all end as one of these (commands
/// are built on the server from the typed line and go through the same pipeline).</summary>
/// <param name="Id">The client's request id (echoed by every answer).</param>
/// <param name="Op">The operation id (<c>set</c>, <c>pos1</c>, <c>undo</c>; see the operation registry).</param>
/// <param name="Selection">A selection to use instead of the one the server holds, or null for the held one.</param>
/// <param name="Args">The operation's arguments.</param>
/// <param name="Flags">Temporary, include protected, preview only.</param>
/// <param name="Seed">The seed of random patterns, so the preview and the result are the same cells.</param>
/// <param name="Payload">The id of a payload sent before in <see cref="ShaperChunk"/>s (a schematic), or 0.</param>
public sealed record ShaperRequest(uint Id, string Op, SelectionWire? Selection, ShaperArgs Args, RequestFlags Flags,
    long Seed = 0, uint Payload = 0) : INetMessage<ShaperRequest>
{
    /// <inheritdoc />
    public void Encode(NetWriter w)
    {
        w.VarUInt(Id).String(Op).Byte((byte)Flags).VarInt(Seed).VarUInt(Payload);
        SelectionWire.EncodeOptional(w, Selection);
        Args.Encode(w);
    }

    /// <inheritdoc />
    public static ShaperRequest Decode(ref NetReader r)
    {
        uint id = (uint)r.VarUInt();
        string op = r.String(ShaperProtocol.MaxText);
        var flags = (RequestFlags)r.Byte();
        long seed = r.VarInt();
        uint payload = (uint)r.VarUInt();
        var selection = SelectionWire.DecodeOptional(ref r);
        var args = ShaperArgs.Decode(ref r);
        return new(id, op, selection, args, flags, seed, payload);
    }
}

/// <summary>Server to client: a running job's progress (about twice a second while it runs).</summary>
/// <param name="Id">The request id.</param>
/// <param name="State">Where the job is.</param>
/// <param name="Done">Cells processed.</param>
/// <param name="Total">Cells in all.</param>
/// <param name="Text">What it does, in plain words.</param>
public sealed record ShaperProgress(uint Id, ShaperJobState State, long Done, long Total, string Text)
    : INetMessage<ShaperProgress>
{
    /// <inheritdoc />
    public void Encode(NetWriter w) => w.VarUInt(Id).Byte((byte)State).VarInt(Done).VarInt(Total).String(Text);

    /// <inheritdoc />
    public static ShaperProgress Decode(ref NetReader r) =>
        new((uint)r.VarUInt(), (ShaperJobState)r.Byte(), r.VarInt(), r.VarInt(), r.String(ShaperProtocol.MaxText));
}

/// <summary>Server to client: what a request did.</summary>
/// <param name="Id">The request id.</param>
/// <param name="Op">The operation id.</param>
/// <param name="Ok">It ran (a canceled job is Ok false with the reason in <paramref name="Text"/>).</param>
/// <param name="CellsChanged">Cells it changed.</param>
/// <param name="JournalId">Its undo entry (Kiln.Build's journal id), or 0.</param>
/// <param name="Text">What happened, in plain words ("Filled 4,096 cells with Rough Stone.").</param>
/// <param name="Data">Values for the panel (the operation's own keys).</param>
/// <param name="Names">The items its sentences name, or null (<see cref="AnswerNames"/>; trailing, so the protocol version
/// stays).</param>
public sealed record ShaperResult(uint Id, string Op, bool Ok, long CellsChanged, long JournalId, string Text,
    ShaperArgs Data, IReadOnlyList<AnswerName>? Names = null) : INetMessage<ShaperResult>
{
    /// <inheritdoc />
    public void Encode(NetWriter w)
    {
        w.VarUInt(Id).String(Op).Bool(Ok).VarInt(CellsChanged).VarInt(JournalId).String(Text);
        Data.Encode(w);
        AnswerNames.Encode(w, Names);
    }

    /// <inheritdoc />
    public static ShaperResult Decode(ref NetReader r) =>
        new((uint)r.VarUInt(), r.String(ShaperProtocol.MaxText), r.Bool(), r.VarInt(), r.VarInt(),
            r.String(ShaperProtocol.MaxText), ShaperArgs.Decode(ref r), AnswerNames.Decode(ref r));
}

/// <summary>Server to client: a request the server would not run.</summary>
/// <param name="Id">The request id.</param>
/// <param name="Op">The operation id.</param>
/// <param name="Code">Why, for the client's logic.</param>
/// <param name="Text">Why, in plain words for the player.</param>
/// <param name="Names">The items its sentences name, or null (<see cref="AnswerNames"/>, trailing).</param>
/// <param name="Data">Values for the panel, as in <see cref="ShaperResult"/>, or null. Trailing too, after the names.</param>
public sealed record ShaperRefusal(uint Id, string Op, RefusalCode Code, string Text, IReadOnlyList<AnswerName>? Names = null, ShaperArgs? Data = null)
    : INetMessage<ShaperRefusal>
{
    /// <inheritdoc />
    public void Encode(NetWriter w)
    {
        w.VarUInt(Id).String(Op).Byte((byte)Code).String(Text);
        AnswerNames.Encode(w, Names);
        if (Data is not { Count: > 0 }) return;
        if (Names is not { Count: > 0 }) w.VarUInt(0); // no names, so that the values aren't read as some
        Data.Encode(w);
    }

    /// <inheritdoc />
    public static ShaperRefusal Decode(ref NetReader r) =>
        new((uint)r.VarUInt(), r.String(ShaperProtocol.MaxText), (RefusalCode)r.Byte(), r.String(ShaperProtocol.MaxText), AnswerNames.Decode(ref r),
            r.Remaining > 0 ? ShaperArgs.Decode(ref r) : null);
}

/// <summary>Client to server: cancel the job of a request (what it wrote is put back).</summary>
/// <param name="Id">The request id.</param>
public sealed record ShaperCancel(uint Id) : INetMessage<ShaperCancel>
{
    /// <inheritdoc />
    public void Encode(NetWriter w) => w.VarUInt(Id);

    /// <inheritdoc />
    public static ShaperCancel Decode(ref NetReader r) => new((uint)r.VarUInt());
}

/// <summary>Server to client: the player's selection as the server holds it, after every change.</summary>
/// <param name="Revision">Grows with every change (the client drops an older one).</param>
/// <param name="Selection">The selection, or null.</param>
/// <param name="Pos1">Corner 1, or null.</param>
/// <param name="Pos2">Corner 2, or null.</param>
/// <param name="Cells">Cells in the selection.</param>
public sealed record ShaperSelectionState(uint Revision, SelectionWire? Selection, CellPos? Pos1, CellPos? Pos2, long Cells)
    : INetMessage<ShaperSelectionState>
{
    /// <inheritdoc />
    public void Encode(NetWriter w)
    {
        w.VarUInt(Revision).VarInt(Cells);
        SelectionWire.EncodeOptional(w, Selection);
        WireCells.WriteOptional(w, Pos1);
        WireCells.WriteOptional(w, Pos2);
    }

    /// <inheritdoc />
    public static ShaperSelectionState Decode(ref NetReader r)
    {
        uint revision = (uint)r.VarUInt();
        long cells = r.VarInt();
        var selection = SelectionWire.DecodeOptional(ref r);
        var pos1 = WireCells.ReadOptional(ref r);
        var pos2 = WireCells.ReadOptional(ref r);
        return new(revision, selection, pos1, pos2, cells);
    }
}

/// <summary>Server to client: one page of a preview's exposed faces (Kiln.Build's compact surface page, decoded with
/// <c>BuildSurfacePage.Decode</c>), with the server's grid so a joined client can place the cells.</summary>
/// <param name="Id">The request id the preview answers.</param>
/// <param name="Page">This page's index, from 0.</param>
/// <param name="Pages">Pages in all.</param>
/// <param name="CellSize">The server grid's cell size in metres.</param>
/// <param name="Origin">The server grid's origin (cell (0,0,0)'s low corner).</param>
/// <param name="Kind">What the faces show (added, removed, repainted, touched by a paste).</param>
/// <param name="Data">The page's bytes.</param>
public sealed record ShaperPreviewPage(uint Id, int Page, int Pages, double CellSize, WorldPosition Origin, PreviewKind Kind,
    byte[] Data) : INetMessage<ShaperPreviewPage>
{
    /// <inheritdoc />
    public void Encode(NetWriter w) =>
        w.VarUInt(Id).VarInt(Page).VarInt(Pages).Double(CellSize).Position(Origin).Byte((byte)Kind).Bytes(Data);

    /// <inheritdoc />
    public static ShaperPreviewPage Decode(ref NetReader r) =>
        new((uint)r.VarUInt(), (int)r.VarInt(), (int)r.VarInt(), r.Double(), r.Position3(), (PreviewKind)r.Byte(),
            r.Bytes(ShaperProtocol.PreviewPageBytes + 1024));
}

/// <summary>What a preview's faces show; the client picks the colour (green, red, blue, yellow).</summary>
public enum PreviewKind : byte
{
    /// <summary>Cells the operation adds.</summary>
    Added = 0,
    /// <summary>Cells the operation removes.</summary>
    Removed = 1,
    /// <summary>Cells the operation repaints.</summary>
    Repainted = 2,
    /// <summary>Existing cells a paste touches.</summary>
    Touched = 3,
}

/// <summary>Either side: one part of a payload too large for one message (a schematic upload, a clipboard). The parts of
/// one <see cref="Id"/> arrive in order; the receiver joins them once <see cref="Index"/> + 1 == <see cref="Count"/>.</summary>
/// <param name="Id">The payload id (a request's <see cref="ShaperRequest.Payload"/>).</param>
/// <param name="Index">This part's index, from 0.</param>
/// <param name="Count">Parts in all.</param>
/// <param name="TotalBytes">The joined payload's size.</param>
/// <param name="Data">This part's bytes.</param>
public sealed record ShaperChunk(uint Id, int Index, int Count, int TotalBytes, byte[] Data) : INetMessage<ShaperChunk>
{
    /// <inheritdoc />
    public void Encode(NetWriter w) => w.VarUInt(Id).VarInt(Index).VarInt(Count).VarInt(TotalBytes).Bytes(Data);

    /// <inheritdoc />
    public static ShaperChunk Decode(ref NetReader r) =>
        new((uint)r.VarUInt(), (int)r.VarInt(), (int)r.VarInt(), (int)r.VarInt(), r.Bytes(ShaperProtocol.ChunkBytes + 1024));
}

/// <summary>Cell positions on the wire.</summary>
public static class WireCells
{
    /// <summary>Writes a cell.</summary>
    public static void Write(NetWriter w, CellPos p) => w.VarInt(p.X).VarInt(p.Y).VarInt(p.Z);

    /// <summary>Reads a cell.</summary>
    public static CellPos Read(ref NetReader r) => new(checked((int)r.VarInt()), checked((int)r.VarInt()), checked((int)r.VarInt()));

    /// <summary>Writes a cell or nothing.</summary>
    public static void WriteOptional(NetWriter w, CellPos? p)
    {
        w.Bool(p.HasValue);
        if (p is { } v) Write(w, v);
    }

    /// <summary>Reads a cell or nothing.</summary>
    public static CellPos? ReadOptional(ref NetReader r) => r.Bool() ? Read(ref r) : null;

    /// <summary>Writes a box.</summary>
    public static void Write(NetWriter w, CellBox b) =>
        w.VarInt(b.X).VarInt(b.Y).VarInt(b.Z).VarInt(b.SizeX).VarInt(b.SizeY).VarInt(b.SizeZ);

    /// <summary>Reads a box.</summary>
    public static CellBox ReadBox(ref NetReader r) =>
        new(checked((int)r.VarInt()), checked((int)r.VarInt()), checked((int)r.VarInt()), checked((int)r.VarInt()),
            checked((int)r.VarInt()), checked((int)r.VarInt()));
}

/// <summary>Client to server: the game language the player reads (<see cref="Game.Language"/> on the client: "ko-kr",
/// "de-de"), so the server answers them in it (a dedicated server's own <see cref="Game.Language"/> is always "en-us").
/// Sent before <see cref="ShaperHello"/> and again when the player changes the game's language.</summary>
/// <remarks>Added after protocol version 2 without changing it (<see cref="ShaperProtocol"/>'s remarks): registered last, so
/// its id is new. A server without it drops the message (Kiln ignores an id a channel has no type for); a client without it
/// never sends one, and the server reads that player's texts in English.</remarks>
/// <param name="Language">The language tag (at most <see cref="MaxBytes"/> UTF-8 bytes).</param>
public sealed record ShaperLanguage(string Language) : INetMessage<ShaperLanguage>
{
    /// <summary>The longest tag the decoder accepts, in UTF-8 bytes.</summary>
    public const int MaxBytes = 32;

    private static readonly System.Text.RegularExpressions.Regex Tag =
        new("^[a-z]{2,3}(-[a-z0-9]{2,8})*$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <inheritdoc />
    public void Encode(NetWriter w) => w.String(Language);

    /// <inheritdoc />
    public static ShaperLanguage Decode(ref NetReader r) => new(r.String(MaxBytes));

    /// <summary>The language as Kiln's lookup reads it (<see cref="ModLocale.Normalize"/>: "ko_KR" is "ko-kr"), or null when
    /// it is empty or not a language tag (letters, then dash-separated letters and digits; at most <see cref="MaxBytes"/>).</summary>
    public static string? TryNormalize(string? language)
    {
        if (string.IsNullOrWhiteSpace(language)) return null;
        var tag = ModLocale.Normalize(language);
        return tag.Length <= MaxBytes && Tag.IsMatch(tag) ? tag : null;
    }
}
