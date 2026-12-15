using Kiln;

namespace KilnShaper.PlanView;

/// <summary>Actions owned by Plan View on Kiln's Keys page.</summary>
public enum PlanViewAction
{
    Toggle = 0,
    PanForward = 1,
    PanBack = 2,
    PanLeft = 3,
    PanRight = 4,
    TurnLeft = 5,
    TurnRight = 6,
    Focus = 7,
    ZoomIn = 8,
    ZoomOut = 9,
}

/// <summary>Registers Plan View's rebindable bindings on Kiln's Keys page. Every binding stays disabled and unconsumed
/// globally (matching #20 <see cref="Client.ShaperShortcuts"/>) so Plan View never steals keys outside Shaper mode,
/// in chat, or while editing numbers.</summary>
internal sealed class PlanViewBindings : IDisposable
{
    internal sealed record Definition(PlanViewAction Action, string Id, string Default, Func<string> Description)
    {
        public KeyChord Original { get; } = KeyChord.Parse(Default);
    }

    internal static readonly Definition[] Definitions =
    [
        new(PlanViewAction.Toggle, "kiln-shaper.plan.toggle", "F6", PlanViewText.KeyToggle),
        new(PlanViewAction.PanForward, "kiln-shaper.plan.pan_forward", "W", PlanViewText.KeyPanForward),
        new(PlanViewAction.PanBack, "kiln-shaper.plan.pan_back", "S", PlanViewText.KeyPanBack),
        new(PlanViewAction.PanLeft, "kiln-shaper.plan.pan_left", "A", PlanViewText.KeyPanLeft),
        new(PlanViewAction.PanRight, "kiln-shaper.plan.pan_right", "D", PlanViewText.KeyPanRight),
        new(PlanViewAction.TurnLeft, "kiln-shaper.plan.turn_left", "Left", PlanViewText.KeyTurnLeft),
        new(PlanViewAction.TurnRight, "kiln-shaper.plan.turn_right", "Right", PlanViewText.KeyTurnRight),
        new(PlanViewAction.Focus, "kiln-shaper.plan.focus", "Home", PlanViewText.KeyFocus),
        new(PlanViewAction.ZoomIn, "kiln-shaper.plan.zoom_in", "WheelUp", PlanViewText.KeyZoomIn),
        new(PlanViewAction.ZoomOut, "kiln-shaper.plan.zoom_out", "WheelDown", PlanViewText.KeyZoomOut),
    ];

    private static volatile PlanViewBindings? active;
    public static PlanViewBindingMap Display => active?.Current ?? PlanViewBindingMap.Default;

    private readonly List<KeyBinding> registered = [];
    private volatile PlanViewBindingMap current = PlanViewBindingMap.Default;

    /// <summary>Current immutable binding snapshot.</summary>
    public PlanViewBindingMap Current => current;

    /// <summary>Registers all Plan View keybindings under the "Kiln Shaper" Keys category.</summary>
    public void Register()
    {
        if (registered.Count > 0) return;
        foreach (var def in Definitions)
        {
            var binding = KeyBindings.Register(def.Id, def.Default, null, def.Description(), "Kiln Shaper");
            binding.Enabled = binding.Consume = false;
            registered.Add(binding);
        }
        Refresh();
        active = this;
    }

    /// <summary>Refreshes the immutable snapshot when any player rebind changed on the Keys page.</summary>
    public void Refresh()
    {
        if (registered.Count != Definitions.Length || current.Matches(registered)) return;
        current = new PlanViewBindingMap(registered.Select(b => b.Key).ToArray());
    }

    /// <summary>Replaces the current snapshot directly (for offline unit tests without Kiln's Keys registry).</summary>
    internal void SetForTest(PlanViewBindingMap map) => current = map;

    public void Dispose()
    {
        if (ReferenceEquals(active, this)) active = null;
        foreach (var binding in registered) binding.Dispose();
        registered.Clear();
    }
}

/// <summary>Immutable binding snapshot for Plan View actions, safe to read from both tick and render threads.</summary>
public sealed class PlanViewBindingMap
{
    private static readonly PlanViewBindings.Definition[] Rows = PlanViewBindings.Definitions;

    /// <summary>Default Plan View bindings chosen to have zero collisions with Shaper #20 defaults.</summary>
    public static readonly PlanViewBindingMap Default = new(Rows.Select(r => r.Original).ToArray());

    private readonly KeyChord[] keys;

    internal PlanViewBindingMap(KeyChord[] keys)
    {
        if (keys.Length != Rows.Length) throw new ArgumentException($"Expected {Rows.Length} Plan View bindings.", nameof(keys));
        this.keys = keys;
    }

    /// <summary>Returns the currently bound chord for <paramref name="action"/>.</summary>
    public KeyChord this[PlanViewAction action] => keys[(int)action];

    /// <summary>Creates a copy with one binding replaced (for rebinding tests).</summary>
    public PlanViewBindingMap With(PlanViewAction action, KeyChord chord)
    {
        var copy = (KeyChord[])keys.Clone();
        copy[(int)action] = chord;
        return new PlanViewBindingMap(copy);
    }

    /// <summary>Creates a copy with one binding parsed from a key string (e.g. "F7", "Ctrl+P", "None").</summary>
    public PlanViewBindingMap With(PlanViewAction action, string chord) => With(action, KeyChord.Parse(chord));

    /// <summary>Whether <paramref name="action"/> differs from its default chord.</summary>
    public bool Changed(PlanViewAction action) => keys[(int)action] != Rows[(int)action].Original;

    /// <summary>Display label for an action, or empty when unbound (<c>None</c>).</summary>
    public string Label(PlanViewAction action)
    {
        var chord = keys[(int)action];
        return chord.IsNone ? "" : chord.ToString();
    }

    /// <summary>Compact pan hint text ("WASD" for defaults, otherwise the bound keys).</summary>
    public string PanLabel()
    {
        if (!Changed(PlanViewAction.PanForward) && !Changed(PlanViewAction.PanLeft) &&
            !Changed(PlanViewAction.PanBack) && !Changed(PlanViewAction.PanRight))
            return "WASD";
        var parts = new[]
        {
            Label(PlanViewAction.PanForward),
            Label(PlanViewAction.PanLeft),
            Label(PlanViewAction.PanBack),
            Label(PlanViewAction.PanRight),
        }.Where(s => s.Length > 0);
        return string.Join("/", parts);
    }

    /// <summary>Compact turn hint text ("Left / Right" or rebound pair).</summary>
    public string TurnLabel()
    {
        var l = Label(PlanViewAction.TurnLeft);
        var r = Label(PlanViewAction.TurnRight);
        if (l.Length > 0 && r.Length > 0) return $"{l}/{r}";
        return l.Length > 0 ? l : r;
    }

    /// <summary>True when zoom is still bound to wheel notches (default WheelUp / WheelDown).</summary>
    public bool UsesWheelZoom =>
        IsWheel(keys[(int)PlanViewAction.ZoomIn]) || IsWheel(keys[(int)PlanViewAction.ZoomOut]);

    /// <summary>Matches a physical chord against Plan View actions, returning the first matching action or null.</summary>
    public PlanViewAction? Match(KeyChord chord)
    {
        if (chord.IsNone) return null;
        for (int i = 0; i < keys.Length; i++)
            if (!keys[i].IsNone && keys[i] == chord) return (PlanViewAction)i;
        return null;
    }

    /// <summary>Matches a virtual key for continuous hold actions (pan / turn), ignoring unrelated modifiers if the
    /// action itself has no required modifiers and allowing exact chord match when it does.</summary>
    public PlanViewAction? MatchHold(KeyChord chord)
    {
        if (chord.IsNone) return null;
        for (int i = (int)PlanViewAction.PanForward; i <= (int)PlanViewAction.TurnRight; i++)
        {
            var bound = keys[i];
            if (bound.IsNone) continue;
            if (bound == chord) return (PlanViewAction)i;
        }
        return null;
    }

    /// <summary>Matches a mouse wheel notch (with modifiers) against Plan View's zoom bindings.</summary>
    public int MatchWheelZoom(int delta, bool horizontal, KeyMods mods)
    {
        if (delta == 0) return 0;
        uint code = horizontal ? (delta > 0 ? 0x103u : 0x102u) : (delta > 0 ? 0x100u : 0x101u);
        var chord = new KeyChord(code, mods);
        if (!keys[(int)PlanViewAction.ZoomIn].IsNone && keys[(int)PlanViewAction.ZoomIn] == chord) return Math.Abs(delta);
        if (!keys[(int)PlanViewAction.ZoomOut].IsNone && keys[(int)PlanViewAction.ZoomOut] == chord) return -Math.Abs(delta);
        return 0;
    }

    internal bool Matches(List<KeyBinding> bindings)
    {
        for (int i = 0; i < keys.Length; i++)
            if (bindings[i].Key != keys[i]) return false;
        return true;
    }

    private static bool IsWheel(KeyChord chord) => chord.VirtualKey is >= 0x100 and <= 0x103;
}
