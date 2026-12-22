using Kiln;
using KilnShaper.Protocol;

namespace KilnShaper.Client;

/// <summary>How a Shaper-mode key acts (SPEC §5, "everything previews before it applies"):
/// <list type="bullet">
/// <item><see cref="Stage"/>: a world change (Delete clears the selection, Ctrl+X cuts, Ctrl+V pastes) is staged as a
/// preview; Enter applies it, Esc drops it.</item>
/// <item><see cref="Immediate"/>: undo and redo (each reverses the other; the result shows as a toast), copy, turning
/// and mirroring the clipboard (no world change).</item>
/// </list></summary>
public enum HotkeyKind
{
    /// <summary>Not a Shaper hotkey.</summary>
    None,
    /// <summary>Preview first; Enter applies.</summary>
    Stage,
    /// <summary>Sent at once.</summary>
    Immediate,
}

/// <summary>One hotkey's action.</summary>
/// <param name="Kind">Stage or send at once.</param>
/// <param name="Op">The operation.</param>
/// <param name="Parameters">Its parameters (M3's <c>ShaperToolIds</c> keys).</param>
/// <param name="ToastResult">Show the server's answer as a toast (undo, redo, copy).</param>
public sealed record Hotkey(HotkeyKind Kind, string Op, IReadOnlyDictionary<string, string> Parameters, bool ToastResult)
{
    /// <summary>No action.</summary>
    public static Hotkey None { get; } = new(HotkeyKind.None, "", new Dictionary<string, string>(), false);

    /// <summary>The parameters as request arguments.</summary>
    public ShaperArgs Args()
    {
        var a = new ShaperArgs();
        foreach (var (k, v) in Parameters) a.Set(k, v);
        return a;
    }
}

/// <summary>Shaper mode's hotkeys.</summary>
public static class ShaperHotkeys
{
    private static readonly IReadOnlyDictionary<string, string> NoParameters = new Dictionary<string, string>();

    /// <summary>What a key press does in Shaper mode (clicks, Tab, Enter, Esc and the wheel are handled elsewhere).</summary>
    public static Hotkey Map(uint code, KeyMods mods)
    {
        bool ctrl = (mods & KeyMods.Ctrl) != 0;
        return code switch
        {
            ShaperInput.Delete => new(HotkeyKind.Stage, "set", new Dictionary<string, string> { [Panel.ShaperToolIds.Material] = "0" }, false),
            ShaperInput.X when ctrl => new(HotkeyKind.Stage, "cut", NoParameters, false),
            ShaperInput.V when ctrl => new(HotkeyKind.Stage, "paste", NoParameters, false),
            ShaperInput.Z when ctrl => new(HotkeyKind.Immediate, "undo", NoParameters, true),
            ShaperInput.Y when ctrl => new(HotkeyKind.Immediate, "redo", NoParameters, true),
            ShaperInput.C when ctrl => new(HotkeyKind.Immediate, "copy", NoParameters, true),
            ShaperInput.R when !ctrl => new(HotkeyKind.Immediate, "rotate", new Dictionary<string, string> { ["degrees"] = "90" }, false),
            ShaperInput.M when !ctrl => new(HotkeyKind.Immediate, "flip", NoParameters, false),
            _ => Hotkey.None,
        };
    }

    /// <summary>Stages a <see cref="HotkeyKind.Stage"/> hotkey: through the panel's staging (its frozen preview, Enter
    /// applies), else through <paramref name="fallback"/>. False when neither could (nothing selected, no server).</summary>
    public static bool Stage(Hotkey key, SelectionWire? selection, bool temporary, long seed, Func<Panel.PanelDraft, bool> tryPanel,
        HotkeyStager fallback, out bool viaPanel)
    {
        viaPanel = false;
        if (key.Kind != HotkeyKind.Stage || selection is null && key.Op != "paste") return false;
        if (tryPanel(new Panel.PanelDraft(key.Op, temporary, unchecked((ulong)seed), key.Parameters)))
        {
            fallback.Drop();
            viaPanel = true;
            return true;
        }
        return fallback.Stage(key.Op, key.Args(), selection, seed);
    }
}

/// <summary>Preview, then Enter, for a hotkey when no panel can stage it: sends the preview with the selection frozen,
/// and on Enter the same operation, arguments, selection and seed without the preview flag. Client main thread.</summary>
/// <param name="send">Sends a request (op, args, flags, frozen selection, seed); returns its id, 0 when it couldn't.</param>
public sealed class HotkeyStager(Func<string, ShaperArgs, RequestFlags, SelectionWire?, long, uint> send, Action<uint>? cancel = null)
{
    private Staged? staged;

    private sealed record Staged(string Op, ShaperArgs Args, SelectionWire? Selection, long Seed, uint PreviewId)
    {
        public bool Ready { get; set; }
    }

    /// <summary>Whether a preview is staged (waiting or ready).</summary>
    public bool HasPreview => staged is not null;

    /// <summary>What the staged preview makes (<see cref="HandTool.Id"/>); null: none is staged.</summary>
    public string? Operation => staged is { } s ? HandWords.IdOf(s.Op, s.Args.Get("material"), s.Args.Get("fragments"), s.Args.Get("action")) : null;

    /// <summary>Whether the staged preview is a paste (the one R and M change).</summary>
    public bool IsPaste => staged is { Op: "paste" };

    /// <summary>Whether the staged preview came back fine (Enter applies it).</summary>
    public bool Ready => staged?.Ready == true;

    /// <summary>Asks for the preview; false when it couldn't be sent.</summary>
    public bool Stage(string op, ShaperArgs args, SelectionWire? selection, long seed)
    {
        Drop();
        uint id = send(op, args, RequestFlags.Preview, selection, seed);
        staged = id == 0 ? null : new Staged(op, args, selection, seed, id);
        return id != 0;
    }

    /// <summary>A result or refusal arrived: the staged preview is ready, or gone when it was refused.</summary>
    public void Answer(uint id, bool ok)
    {
        if (staged is null || staged.PreviewId != id) return;
        if (ok) staged.Ready = true;
        else staged = null;
    }

    /// <summary>A result with server bindings: only the frozen preview token joins the apply arguments.</summary>
    public void Answer(uint id, bool ok, ShaperArgs? data)
    {
        if (staged is null || staged.PreviewId != id) return;
        if (ok && data?.Get("preview.token") is { Length: > 0 } token)
        {
            if (staged.Args.Count >= ShaperProtocol.MaxArgs && !staged.Args.Has("preview.token"))
            {
                staged = null;
                return;
            }
            var bound = new ShaperArgs();
            foreach (var (key, value) in staged.Args.Items) bound.Set(key, value);
            bound.Set("preview.token", token);
            staged = staged with { Args = bound };
        }
        Answer(id, ok);
    }

    /// <summary>R or M turned or mirrored the clipboard: a staged paste preview shows the old clipboard, and its frozen plan
    /// would place it unturned, so the same paste is previewed again (without the old token). False when no paste is staged
    /// or the new preview couldn't be sent (then nothing stays staged).</summary>
    public bool Restage()
    {
        if (staged is not { Op: "paste" } s) return false;
        var args = new ShaperArgs();
        foreach (var (key, value) in s.Args.Items)
            if (key != "preview.token") args.Set(key, value);
        return Stage(s.Op, args, s.Selection, s.Seed);
    }

    /// <summary>Enter: sends the staged operation for real; returns its id (0: nothing ready).</summary>
    public uint Apply()
    {
        if (staged is not { Ready: true } s) return 0;
        staged = null;
        return send(s.Op, s.Args, RequestFlags.None, s.Selection, s.Seed);
    }

    /// <summary>Esc, or the selection changed: drops the staged preview, and the server stops working on one it hasn't answered.</summary>
    public bool Drop()
    {
        bool had = staged is not null;
        if (staged is { Ready: false } waits) cancel?.Invoke(waits.PreviewId);
        staged = null;
        return had;
    }
}
