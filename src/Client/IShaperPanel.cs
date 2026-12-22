namespace KilnShaper.Client;

/// <summary>The Shaper panel as Shaper mode drives it (M3 builds it: <c>KilnShaper.Panel.ShaperPanel</c>). The client finds
/// the one class implementing this with a public constructor taking an <see cref="IShaperSession"/>, makes it when the
/// client half starts, calls <see cref="SetLibraryDirectory"/> and <see cref="Start"/> once and <see cref="Tick"/> every client tick, and disposes it at unload.
/// In Shaper mode with the window closed, Tab calls <see cref="Toggle"/> and Enter <see cref="Apply"/>; Esc peels one layer
/// per press: <see cref="StopChange"/> a running change, <see cref="Drop"/> a preview, <see cref="Disarm"/> an armed tool, close the
/// window, clear the selection; with nothing left Esc is the game's (T leaves the mode). Client main thread.</summary>
public interface IShaperPanel : IDisposable
{
    /// <summary>Whether the window is open.</summary>
    bool IsOpen { get; }

    /// <summary>Builds what the panel needs once (after the session exists).</summary>
    void Start();

    /// <summary>The player's personal schematic library folder (<c>&lt;Kiln config&gt;/kiln-shaper/schematics</c>); called
    /// before <see cref="Start"/>.</summary>
    void SetLibraryDirectory(string path);

    /// <summary>Every client tick.</summary>
    void Tick();

    /// <summary>Opens or closes the window.</summary>
    void Toggle();

    /// <summary>Applies the current operation (after its preview).</summary>
    void Apply();

    /// <summary>Drops the current preview.</summary>
    void Drop();

    /// <summary>Whether a preview is staged (Esc drops it before it puts the armed tool away).</summary>
    bool HasPreview => false;

    /// <summary>The marked area's outline goes while the panel is in front of it: not while the Area card is open, which is about it.</summary>
    bool CoversArea => IsOpen;

    /// <summary>The side of the world Move, Repeat or the area is set to go, for the arrow at the marked area; null: none picked, or no such
    /// tool chosen.</summary>
    Selections.ShaperFace? PickedSide => null;

    /// <summary>The change being made that can still be stopped, as <see cref="HandTool.Id"/>; null when there is none.</summary>
    string? Stoppable => null;

    /// <summary>Esc while a change is being made: asks the server to stop it.</summary>
    void StopChange() { }

    /// <summary>R or M turned or mirrored the clipboard on the server: a paste preview on screen (a placed blueprint, Paste,
    /// Ctrl+V) is built again at the same spot from the turned clipboard. False when no paste preview was showing.</summary>
    bool ClipboardTurned() => false;

    /// <summary>Ctrl+V: takes Paste in hand, as picking its tile does, so the copy follows the crosshair and a click shows it.
    /// False when the panel can't: the key then asks the server for a preview itself, and the server says why not.</summary>
    bool PickUpCopy() => false;

    /// <summary>The tool the panel has armed (brush, shape stamp, paste), or null on the Select tool: while armed, Shaper
    /// mode's clicks go to it instead of setting corners. Read every click and tick.</summary>
    IShaperTool? ArmedTool => null;

    /// <summary>Puts the armed tool away (Esc): back to the Select tool.</summary>
    void Disarm() { }

    /// <summary>A Tab press is awaiting its real release, even if the ring has become a card or input ownership ended.</summary>
    bool TabHeld => PickerHeld;

    /// <summary>Tab went down in Shaper mode or the panel (since panel-a: the hold-Tab tool ring). Duplicate downs of the
    /// same held press are ignored. The default opens the window, as <see cref="Toggle"/> did.</summary>
    void TabDown() { if (!IsOpen) Toggle(); }

    /// <summary>Tab came up (the press <see cref="TabDown"/> saw): releasing over a tool picks it.</summary>
    void TabUp() { }

    /// <summary>The held Tab's release will never come (the game window lost the focus): forget the press, put a held ring away.</summary>
    void TabLost() { }

    /// <summary>A wheel turn with modifiers Shaper mode doesn't use itself (Ctrl: the next or previous tool of the same
    /// kind). True when the panel used it.</summary>
    bool Wheel(int steps, Kiln.KeyMods mods) => false;

    /// <summary>Shaper mode turned on or off (the panel shows its glance card only in the mode).</summary>
    void ModeChanged(bool on) { }

    /// <summary>What the next Esc in Shaper mode will do (panel-fix), told every tick while the mode is on: the glance card
    /// shows it.</summary>
    void EscapeAhead(EscapeStep step) { }

    /// <summary>The panel's chosen tool for the marked area (Walls, Clear), or null: a tool is armed, or none is chosen.</summary>
    HandTool? AreaInHand => null;

    /// <summary>The panel's preview, or the change it is making.</summary>
    HandPreview PreviewInHand => default;

    /// <summary>What the player holds, told each time it changed: the tool strip shows it.</summary>
    void InHand(HandState hand) { }

    /// <summary>The tool picker is showing: use its hints instead of world-click hints.</summary>
    bool PickerOpen => false;

    /// <summary>Tab is still held: releasing picks. A tapped-open picker instead advertises Tab to close.</summary>
    bool PickerHeld => false;

    /// <summary>Open the current tool's settings, without holding Tab or choosing the tool again. G closes them again.</summary>
    void OpenToolSettings() { Toggle(); }

    /// <summary>Whether the panel currently holds an active material mix that terrain sampling must not silently replace.</summary>
    bool HasActiveMix => false;

    /// <summary>Fingerprint of the panel's current tool, material and mix state so stale delayed terrain samples are dropped.</summary>
    string? SampleContextToken => null;

    /// <summary>Applies a validated sampled terrain material into Paint using the existing palette selection path.</summary>
    TerrainSampleOutcome ApplyTerrainSample(TerrainSampleMatch sample) => TerrainSampleOutcome.Rejected(TerrainSampleText.NoPermission());

    /// <summary>Clears any cached terrain-sample notice and pending mix replacement (on disconnect, world change or permission/survival change).</summary>
    void ClearTerrainSample() { }

    /// <summary>level-grass: a sample just switched the tool to Paint and that Paint is still in hand, unused: the next Esc goes
    /// back to the tool from before it. False: no way back right now.</summary>
    bool CanGoBackFromSample => false;

    /// <summary>Goes back to the tool (and material) from before the sample; returns its name, or null when there is no way
    /// back any more.</summary>
    string? BackFromSample() => null;
}
