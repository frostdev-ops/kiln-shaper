using KilnShaper.Protocol;

namespace KilnShaper.Client;

/// <summary>The client's link to the server's Shaper: what the player may do, the selection the server holds, and
/// requests with their answers. Shaper mode, the panel (M3) and every tab use it; the client never writes the world, it
/// only asks. Over the network on a joined client, in process on a hosting game. Client main thread (events too).</summary>
public interface IShaperSession
{
    /// <summary>Whether the server answered the hello (requests work).</summary>
    bool Connected { get; }

    /// <summary>What the player may do (<see cref="ShaperGrant.None"/> until the server answers).</summary>
    ShaperGrant Grant { get; }

    /// <summary>What the server makes that older ones don't.</summary>
    ServerCan ServerCan => ServerCan.All;

    /// <summary>What the server said of the ground in and round the marked area, or null while it isn't known. Asking says that
    /// it is being shown, which is what makes the client ask the server.</summary>
    AreaGroundData? GroundOfArea() => null;

    /// <summary>The number of the Shaper Brush in the player's hand, 0 for none (the card's button for the item).</summary>
    int BrushInHand => 0;

    /// <summary>The selection the server holds for the player.</summary>
    ShaperSelectionState Selection { get; }

    /// <summary>New edits are temporary (the player's Kept/Temporary switch; starts at the server's default).</summary>
    bool Temporary { get; set; }

    /// <summary>Whether the marked area shows its block grid: <see cref="ShaperClientSettings.ShowBlockGrid"/>, and what the player just
    /// chose before that is saved. Any thread.</summary>
    bool ShowBlockGrid { get => false; set { } }

    /// <summary>Whether copies and blueprints line up with the one placed last: <see cref="ShaperClientSettings.LineUpPieces"/>, and what
    /// the player just chose before that is saved. Any thread.</summary>
    bool LineUpPieces { get => false; set { } }

    /// <summary>Whether the points of the line the player marks lie in front of the ground they clicked (<see cref="ShaperToolClick.InFront"/>),
    /// so that a row along it stands on their bottom face, not on their top one. The Curve and Outline tools set it with each point; before the
    /// first one it is what the "snap to face" setting makes of a click. Any thread.</summary>
    bool LineInFront { get => false; set { } }

    /// <summary>Sends a request; returns its id (0 when it could not be sent). <see cref="RequestFlags.Temporary"/> is added
    /// when <see cref="Temporary"/> is on.</summary>
    uint Send(string op, ShaperArgs? args = null, RequestFlags flags = RequestFlags.None, SelectionWire? selection = null,
        long seed = 0);

    /// <summary>Asks the server to cancel a running request.</summary>
    void Cancel(uint id);

    /// <summary>A new tool choice replaces other features' tools (including a free hammer). Null means a panel choice;
    /// a feature passes itself to keep its tool and put the panel's away. The client marshals this to its main thread.</summary>
    void PutOtherToolsAway(IShaperClientFeature? keep = null) { }

    /// <summary>Runs <paramref name="work"/> on Kiln's tick thread, where tick-thread-only calls must run: the client
    /// settings writes (<c>ConfigFile.TrySet</c> asserts it). The client tick, Client.Post work and the panel's queue run on
    /// the game's main thread, which is not it (hotfix-101). The client half posts with <c>Scheduler.Post</c>; fakes run it
    /// at once.</summary>
    void PostToTick(Action work) => work();

    /// <summary>R or M (turn, mirror the clipboard) was sent and its answer, or the paste preview's rebuild from the turned
    /// clipboard, has not come yet: a paste preview on screen still shows the old clipboard, so the panel must not apply it.</summary>
    bool ClipboardTurnPending => false;

    /// <summary>s7-curve: the cell the player aims at now (Shaper mode, the wand or a brush in hand), null without one. The
    /// render thread writes it each frame.</summary>
    Kiln.CellPos? Aim => null;

    /// <summary>The area shape the player picked for new areas and the outline being drawn (the area shapes' client feature):
    /// the panel's guide reads it. Any thread.</summary>
    Selections.AreaView Area => Selections.AreaView.Default;

    /// <summary>The size of the player's copy, as a box at 0,0,0. Null: no copy, or a server that doesn't say. Any thread.</summary>
    Kiln.CellBox? Copy => null;

    /// <summary>The row of cells the player marked the area at: it stays when the wheel makes the area reach deeper. Null: no area. Any
    /// thread.</summary>
    int? MarkedRow => null;

    /// <summary>The server's cell grid. Any thread.</summary>
    ShaperGrid Grid => ShaperGrid.Default;

    /// <summary>Current world target snapshot from the active <see cref="IShaperTargetSource"/> (crosshair or detached
    /// plan-view cursor), or null when unavailable.</summary>
    ShaperTarget? Target => null;

    /// <summary>The grant changed (the server answered the hello, or permissions changed).</summary>
    event Action<ShaperGrant>? GrantChanged;

    /// <summary>The server's selection changed.</summary>
    event Action<ShaperSelectionState>? SelectionChanged;

    /// <summary>A job's progress.</summary>
    event Action<ShaperProgress>? Progress;

    /// <summary>A request ran.</summary>
    event Action<ShaperResult>? Result;

    /// <summary>A request was refused (plain words in <see cref="ShaperRefusal.Text"/>).</summary>
    event Action<ShaperRefusal>? Refusal;

    /// <summary>A preview finished arriving.</summary>
    event Action<ShaperPreview>? Preview;
}
