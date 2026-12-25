using Kiln;

namespace KilnShaper.Client;

/// <summary>The Keys page owns capture and storage. The session and the panel alone decide when to take a press.
/// Keep the global shortcuts disabled, so no key is taken outside Shaper, in chat or while editing a number.</summary>
internal sealed class ShaperShortcuts : IDisposable
{
    internal sealed record Shortcut(string Id, string Default)
    {
        public KeyChord Original { get; } = KeyChord.Parse(Default);
    }

    internal static readonly Shortcut[] Definitions =
    [
        new("tools", "Tab"),
        new("settings", "G"),
        new("confirm", "Enter"),
        new("back", "Escape"),
        new("clear", "Delete"),
        new("height", "Q"),
        new("rotate", "R"),
        new("mirror", "M"),
        new("undo", "Ctrl+Z"),
        new("redo", "Ctrl+Y"),
        new("copy", "Ctrl+C"),
        new("cut", "Ctrl+X"),
        new("paste", "Ctrl+V"),
        new("up", "WheelUp"),
        new("down", "WheelDown"),
        new("grow", "Shift+WheelUp"),
        new("shrink", "Shift+WheelDown"),
        new("stronger", "Alt+WheelUp"),
        new("weaker", "Alt+WheelDown"),
        new("next", "Ctrl+WheelUp"),
        new("previous", "Ctrl+WheelDown"),
        new("primary", "None"),
        new("secondary", "None"),
        new("shift_primary", "None"),
        new("shift_secondary", "None"),
        new("sample", "MouseMiddle"),
        new("card1", "1"),
        new("card2", "2"),
        new("card3", "3"),
        new("card4", "4"),
        new("card5", "5"),
        new("card6", "6"),
        new("card7", "7"),
        new("card8", "8"),
    ];

    // Exactly one instance can own these IDs. Independent panels and localized help use the same client snapshot.
    private static volatile ShaperShortcuts? active;
    public static ShortcutMap Display => active?.Current ?? ShortcutMap.Default;
    private readonly List<KeyBinding> bindings = [];
    public void Register()
    {
        foreach (var action in Definitions)
        {
            var binding = KeyBindings.Register("kiln-shaper.tool." + action.Id, action.Default, null,
                ShaperLocale.Get("shortcuts." + action.Id), "Kiln Shaper"); // text-keys: shortcuts.*
            binding.Enabled = binding.Consume = false;
            bindings.Add(binding);
        }
        Refresh();
        active = this;
    }

    public void Dispose()
    {
        if (active == this) active = null;
        foreach (var binding in bindings) binding.Dispose();
        bindings.Clear();
    }

    private volatile ShortcutMap current = ShortcutMap.Default;
    public ShortcutMap Current => current;

    // Refresh on the client tick. An active session keeps its old map until every owned press is up.
    public void Refresh()
    {
        if (bindings.Count != Definitions.Length || current.Matches(bindings)) return;
        current = new ShortcutMap(bindings.Select(b => b.Key).ToArray(), bindings.Select(b => b.PadKey).ToArray());
    }
}

/// <summary>One immutable snapshot, shared by the tick, window listener and HUD.</summary>
internal sealed class ShortcutMap
{
    private static readonly ShaperShortcuts.Shortcut[] Rows = ShaperShortcuts.Definitions;
    private static readonly int Cards = Array.FindIndex(Rows, a => a.Id == "card1");
    private static readonly Dictionary<string, int> Index = Rows.Select((a, i) => (a.Id, i)).ToDictionary(x => x.Id, x => x.i);
    public static readonly ShortcutMap Default = new(Rows.Select(a => a.Original).ToArray());

    private readonly KeyChord[] keys;
    private readonly KeyChord[]? pads; // each action's controller button, beside its key
    public ShortcutMap(KeyChord[] keys, KeyChord[]? pads = null) { this.keys = keys; this.pads = pads; }
    public KeyChord this[string action] => keys[Index[action]];
    public bool Changed(string action) => this[action] != Rows[Index[action]].Original;
    /// <summary>The key's name for a sentence or a key cap. An action without a key says so: "None makes the change" read as
    /// if a key had that name (a hint row leaves such an action out).</summary>
    public string Label(string action, string? unchanged = null) =>
        this[action].IsNone ? NoKey : Changed(action) ? this[action].ToString() : unchanged ?? Rows[Index[action]].Default;
    private static string NoKey => ShaperLocale.Get("shortcuts.no_key");
    /// <summary>As <see cref="Label"/>, with the controller button the player put beside the key; null when it has neither.</summary>
    public string? Named(string action, string? unchanged = null) =>
        this[action].IsNone ? null : Label(action, unchanged) + Beside(action);
    /// <summary><see cref="Named"/> for two keys that belong together (<see cref="Pair"/>).</summary>
    public string? NamedPair(string up, string down, string original) =>
        this[up].IsNone && this[down].IsNone ? null : Pair(up, down, original) + Beside(up) + Beside(down);
    private string Beside(string action) =>
        pads?[Index[action]] is { IsNone: false } pad && pad != this[action] ? Between + pad : "";
    /// <summary>Stands between two keys that do the same.</summary>
    internal const string Between = " / ";
    public string Card(int n) => n is >= 1 and <= 8 && !this[Rows[Cards + n - 1].Id].IsNone
        ? Label(Rows[Cards + n - 1].Id) : "";
    /// <summary>Whether any card still has a key.</summary>
    public bool HasCardKeys => Enumerable.Range(1, 8).Any(n => Card(n).Length > 0);
    public string CardKeys => Enumerable.Range(1, 8).All(n => !Changed(Rows[Cards + n - 1].Id))
        ? "1–8" : HasCardKeys ? string.Join(" / ", Enumerable.Range(1, 8).Select(Card).Where(k => k.Length > 0)) : NoKey;
    public string Pair(string up, string down, string original)
    {
        if (!Changed(up) && !Changed(down)) return original;
        bool hasUp = !this[up].IsNone, hasDown = !this[down].IsNone;
        if (hasUp && hasDown) return $"{Label(up)} / {Label(down)}";
        if (hasUp) return Label(up);
        if (hasDown) return Label(down);
        return NoKey;
    }

    /// <summary><paramref name="hint"/> as this player does it: a click or a wheel they gave a key names that key, and a controller
    /// button beside the wheel comes after "or". Null: they took the key away.</summary>
    public ShaperHint? Hint(ShaperHint hint)
    {
        ShaperHint? Mine(string? key) => key is null ? null : hint with { Input = ShaperHintInput.Key, Key = key };
        ShaperHint? Turned(string up, string down)
        {
            if (Changed(up) || Changed(down)) return Mine(NamedPair(up, down, ""));
            string pads = Beside(up) + Beside(down);
            return pads.Length == 0 ? hint : hint with { Or = pads[Between.Length..] };
        }
        ShaperHint? Clicked(string action) => this[action].IsNone ? hint : Mine(Named(action));
        return (hint.Input, hint.Key) switch
        {
            (ShaperHintInput.LeftClick, "") => Clicked("primary"),
            (ShaperHintInput.RightClick, "") => Clicked("secondary"),
            (ShaperHintInput.LeftClick, "Shift") => Clicked("shift_primary"),
            (ShaperHintInput.RightClick, "Shift") => Clicked("shift_secondary"),
            (ShaperHintInput.Wheel, "") => Turned("up", "down"),
            (ShaperHintInput.Wheel, "Shift") => Turned("grow", "shrink"),
            (ShaperHintInput.Wheel, "Alt") => Turned("stronger", "weaker"),
            _ => hint,
        };
    }

    public bool Matches(List<KeyBinding> bindings)
    {
        for (int i = 0; i < keys.Length; i++)
            if (bindings[i].Key != keys[i] || bindings[i].PadKey != (pads?[i] ?? KeyChord.None)) return false;
        return true;
    }

    // Text boxes own letters and numbers. The caller also filters non-presses, repeats and the game's uncaptured input.
    /// <summary>Whether any of Shaper's actions has <paramref name="key"/>.</summary>
    public bool Binds(KeyChord key)
    {
        if (key.IsNone) return false;
        foreach (var k in keys) if (k == key) return true;
        return false;
    }

    public string? PanelKey(KeyChord key)
    {
        if (key.IsNone) return null;
        for (int i = 0; i < keys.Length; i++)
            if ((key == keys[i] || pads is not null && key == pads[i]) && (i >= Cards || Rows[i].Id is "tools" or "settings" or "back" or "confirm"))
                return Rows[i].Id;
        return null;
    }

    internal ModeKeys ForMode(bool escape, bool confirm, bool yieldPointer = false, Func<KeyChord, bool>? modeKey = null)
    {
        var actions = new Dictionary<KeyChord, KeyChord>();
        var plain = new HashSet<uint>();
        var chords = new HashSet<KeyChord>();
        for (int i = 0; i < Cards; i++)
        {
            var action = Rows[i];
            if (action.Id == "confirm" && !confirm || action.Id == "back" && !escape) continue;
            var key = keys[i];
            var pad = pads?[i] ?? KeyChord.None;
            if (key.IsNone && pad.IsNone) continue;
            var target = action.Id switch
            {
                "primary" => new KeyChord(ShaperInput.Left, KeyMods.None),
                "secondary" => new KeyChord(ShaperInput.Right, KeyMods.None),
                "shift_primary" => new KeyChord(ShaperInput.Left, KeyMods.Shift),
                "shift_secondary" => new KeyChord(ShaperInput.Right, KeyMods.Shift),
                _ => action.Original,
            };
            if (yieldPointer && target.VirtualKey is ShaperInput.Left or ShaperInput.Right) continue;
            if (!pad.IsNone) actions.TryAdd(pad, target); // comes from its own listener (ModeKeys.Pad)
            if (key.IsNone || key.VirtualKey > 0x103) continue; // ToolInput supports keyboard, mouse buttons and wheel.
            if (!actions.TryAdd(key, target) || key.VirtualKey >= 0x100) continue;
            // Leave the rest of a rebound key's modifier layers to the game. Legacy bare keys keep taking their
            // original modifiers, except when a player explicitly put another command on the same key.
            if (key.Mods == KeyMods.None && key == target) plain.Add(key.VirtualKey);
            else chords.Add(key);
        }
        // sample-review (HTR: Mouse4 = Back): the mouse's Back button peels one layer in the world too, as it does in the ring,
        // the cards and the side panel. The same rule as there: only while Shaper takes Esc, "back" keeps Esc (a rebound
        // "back" is the player's one Back key) and plain Mouse4 is none of Shaper's own keys.
        var mouseBack = new KeyChord(ShaperInput.MouseBack, KeyMods.None);
        if (escape && !Changed("back") && !Binds(mouseBack) && actions.TryAdd(mouseBack, Rows[Index["back"]].Original))
            chords.Add(mouseBack);
        // Kiln takes a chord's key or notch, not its modifier: Alt alone still reached the game, whose Alt changes the shortcut
        // bar, so the wand went out of the hand and Shaper mode ended. It is taken while a shortcut needs it held, and does nothing
        // by itself. Kiln reads a notch's modifiers from Windows, so Alt + wheel works as before.
        if (actions.Keys.Any(k => !k.IsPad && (k.Mods & KeyMods.Alt) != 0)) plain.Add(ShaperInput.Alt);
        return new ModeKeys(this, actions, plain, chords, modeKey);
    }
}

/// <summary>Translate physical inputs to the existing tool commands. A release belongs to the press even if
/// its modifier has since been lifted, or the player picked a different binding while the key was down.</summary>
/// <param name="map">The shortcuts these keys were made from.</param>
/// <param name="actions">What each key does, as the key the tool commands know.</param>
/// <param name="plain">Keys taken with any modifier.</param>
/// <param name="chords">Keys taken with exactly these modifiers.</param>
/// <param name="modeKey">Offered every new press first: true when it was the mode key, which then does nothing else.</param>
internal sealed class ModeKeys(ShortcutMap map, Dictionary<KeyChord, KeyChord> actions, HashSet<uint> plain,
    HashSet<KeyChord> chords, Func<KeyChord, bool>? modeKey = null)
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<uint, KeyChord> pressed = new();
    public ShortcutMap Map => map;
    public IReadOnlyCollection<uint> Keys => plain;
    public IReadOnlyCollection<KeyChord> Chords => chords;
    /// <summary>Whether an action is on a controller button.</summary>
    public bool HasPads { get; } = actions.Keys.Any(k => k.IsPad);
    public bool Holding => !pressed.IsEmpty;
    public bool Down(uint target)
    {
        foreach (var pair in pressed)
            if (pair.Value.VirtualKey == target) return true;
        return false;
    }

    public void Key(KeyPress input, Action<KeyPress> key, Action<ToolInputWheel> wheel)
    {
        if (input.IsPointer) { key(input); return; }
        KeyChord target;
        if (input.Down)
        {
            if (input.Repeat || input.Captured || input.TextInput) return;
            if (modeKey?.Invoke(input.Chord) == true) return;
            if (!actions.TryGetValue(input.Chord, out target))
            {
                if (input.Code == ShaperInput.Alt || !plain.Contains(input.Code)) return;
                target = input.Chord;
            }
            if (target.VirtualKey is 0x100 or 0x101)
            {
                wheel(new(target.VirtualKey == 0x100 ? 1 : -1, false, target.Mods));
                return;
            }
            pressed[input.Code] = target;
        }
        else if (!pressed.TryRemove(input.Code, out target)) return;
        key(input with { VirtualKey = target.VirtualKey, ScanCode = 0, Mods = target.Mods });
    }

    /// <summary>A controller's button (its own thread): true keeps it from the game. Only the player's own bindings, and not
    /// while Kiln's menu or a card has the controller.</summary>
    public bool Pad(KeyPress input, Action<KeyPress> key, Action<ToolInputWheel> wheel)
    {
        if (!input.IsPad || input.Down && (input.Captured || input.TextInput || !actions.ContainsKey(input.Chord))) return false;
        Key(input, key, wheel);
        return true;
    }

    public void Wheel(ToolInputWheel input, Action<KeyPress> key, Action<ToolInputWheel> wheel)
    {
        if (input.Delta == 0) return;
        uint code = input.Horizontal ? (input.Delta > 0 ? 0x103u : 0x102u) : (input.Delta > 0 ? 0x100u : 0x101u);
        if (modeKey?.Invoke(new KeyChord(code, input.Mods)) == true) return;
        // A modifier held as part of the height key belongs to it, e.g. Ctrl+Numpad5 and wheel must not cycle tools.
        var mods = Down(ShaperInput.Q) ? input.Mods & ~map["height"].Mods : input.Mods;
        if (!actions.TryGetValue(new KeyChord(code, mods), out var target))
        {
            // Keep the previous Ctrl/Alt precedence for multi-modifier wheel use until its command is rebound.
            var legacy = (mods & KeyMods.Ctrl) != 0 ? KeyMods.Ctrl : (mods & KeyMods.Alt) != 0 ? KeyMods.Alt : KeyMods.Shift;
            var original = new KeyChord(code, legacy);
            if (mods == KeyMods.None || !actions.TryGetValue(original, out target) || target != original) return;
            target = target with { Mods = mods };
        }
        if (target.VirtualKey is 0x100 or 0x101)
            wheel(new(target.VirtualKey == 0x100 ? 1 : -1, false, target.Mods));
        else
        {
            // A wheel notch has no key-up. Finish the tap here, including the tool ring's release.
            var tap = new KeyPress(target.VirtualKey, 0, target.Mods, true, false, false, false);
            key(tap);
            key(tap with { Down = false });
        }
    }
}
