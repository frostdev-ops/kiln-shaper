using Kiln;

namespace KilnShaper.Panel;

/// <summary>What a page puts in its card's fixed foot, where it is in view however much the page scrolls: its main buttons, and the
/// one line over them (why the first is grey, else what to know before the first try). The page says so in every frame it is
/// drawn. The foot is laid out before the body, so a button is there from the next frame on, and a click on it is answered to the
/// page in the frame after the click. While a preview or a running change has the foot, the page's buttons make way for it.</summary>
internal sealed class PageFoot
{
    /// <param name="Short">Its label for a row that is too wide; null: always the whole one.</param>
    public readonly record struct Button(string Label, string? Short, UiButtonKind Kind);

    /// <summary>The buttons as the foot lays them out; another one when a button, its words or its kind changed.</summary>
    /// <param name="world">"Back to the world" goes before them: the page's tool is used out there.</param>
    /// <param name="undo">What the page makes can be undone, so Undo stands beside them.</param>
    public sealed class Row(Button[] buttons, bool world, bool undo)
    {
        public Button[] Buttons { get; } = buttons;
        public bool World { get; } = world;
        public bool Undo { get; } = undo;
        /// <summary>The page's first button takes the place of "Back to the world", which the card's header says too.</summary>
        public bool Leads => Buttons.Length > 0 && !World;
    }

    private readonly List<Button> made = [];
    private readonly List<string?> whys = [];
    private string? said, next, pressed;
    private bool world, undo = true;

    /// <summary>What the page asked for when it was drawn last; null before that.</summary>
    public Row? Shown { get; private set; }

    /// <summary>What to know before the first try, or null.</summary>
    public string? Line { get; private set; }

    /// <summary>What the player has to do next: why the page's first button is grey, or what the page said with
    /// <see cref="Next"/>; else null.</summary>
    public string? Reason { get; private set; }

    /// <summary>Why the button at <paramref name="i"/> is grey, or null while it isn't.</summary>
    public string? Why(int i) => i < whys.Count ? whys[i] : null;

    /// <summary>Another card: nothing of the last one's page stays.</summary>
    public void Forget() { Begin(); End(); Shown = null; }

    public void Begin() { made.Clear(); whys.Clear(); said = next = null; world = false; undo = true; }

    /// <summary>A main button of the page; true once after it was clicked. <paramref name="why"/>: what is missing, while it is grey.</summary>
    public bool Press(string label, string? why = null, UiButtonKind kind = UiButtonKind.Primary, string? shorter = null)
    {
        made.Add(new(label, shorter, kind));
        whys.Add(why);
        if (why is not null || pressed is null || !string.Equals(pressed, label, StringComparison.Ordinal)) return false;
        pressed = null;
        return true;
    }

    /// <summary>The line over the buttons while the first can be pressed and nothing else is to be said.</summary>
    public void Say(string? line) => said = string.IsNullOrWhiteSpace(line) ? said : line;

    /// <summary>A step that is still missing though the button can be pressed: it is said again after the answer to the last one.</summary>
    public void Next(string line) => next = line;

    /// <summary>The page's tool is used in the world: "Back to the world" stays the first button.</summary>
    public void ToWorld() => world = true;

    /// <summary>What the page makes can't be undone: no Undo beside its buttons, which would take back something else.</summary>
    public void NoUndo() => undo = false;

    public void End()
    {
        pressed = null; // a button that went away meanwhile answers no click
        Line = said;
        Reason = whys.Count > 0 && whys[0] is { } why ? why : next;
        if (Shown is { } row && row.World == world && row.Undo == undo && row.Buttons.AsSpan().SequenceEqual(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(made))) return;
        Shown = new(made.ToArray(), world, undo);
    }

    /// <summary>The foot's button at <paramref name="i"/> of <paramref name="row"/> was clicked. A row that isn't shown any more
    /// answers nothing.</summary>
    public void Clicked(Row? row, int i)
    {
        if (row is not null && ReferenceEquals(row, Shown) && i >= 0 && i < row.Buttons.Length && Why(i) is null) pressed = row.Buttons[i].Label;
    }
}
