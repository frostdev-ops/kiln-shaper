using Kiln;
using KilnShaper.Client;

namespace KilnShaper.Panel;

/// <summary>What the side panel asks of Shaper mode (the client hands these over, as it hands over <see cref="ShaperPanel.Say"/>):
/// the same undo and redo as Ctrl+Z and Ctrl+Y, the eyedropper's one sample where the player aims (as a tap of its key), and
/// whether a stroke is in progress (a Shaper mouse button or the eyedropper held), when the panel's key does nothing.</summary>
internal sealed record SidePanelHooks(Action Undo, Action Redo, Action Sample, Func<bool> Stroking);

/// <summary>side-panel (Echo D. Void's idea): a panel docked to the screen's edge in Shaper mode, with the common ground tools
/// (Terrain) and the player's saved blueprints (Blueprints). Picks go through the ring's own path (<c>Choose</c>), so the badge,
/// strip, toasts, hotkeys and the ring agree; the ring's picks show here. Pointer scheme: <see cref="SidePanelRules"/>. It is
/// laid out once per change (<see cref="SidePanelLayout"/>) and draws from that layout every frame without measuring.</summary>
public sealed partial class ShaperPanel
{
    private UiWindow? sideView, sideInput;
    private readonly UiKit sideKit = new();
    private KeyBinding? sideKey, sideShowKey;
    private UiTheme? sideTheme;
    private bool sideThemeTried, sideShowKeyEnabled;
    // the cards last drew at the display's DPI rule, not the game look's scale (Kiln's "Match the game's UI scale" off): the
    // panel keeps clear of the cards where they really are, at this frame's scales
    private bool sideCardsAtDpi;
    // the panel's words were measured in the font Kiln had then: one word is measured again once a second
    private long sideFontAt = SideNever;
    private float sideFontWidth;
    private bool sideKeyTried, sideSettingsRead, sideOn = true, sideFolded, sideFocus;
    private SideDock sideDock;
    private SideTab sideTab;
    private SidePanelState sideState;
    private SidePanelLayout? sideLayout;
    private SideWords? sideWords;
    private int sideWordsVersion;
    // what the words were read with: a word of the language, the panel's key, and Shaper's other keys
    private string? sideWordsLanguage, sideWordsKey;
    private ShortcutMap? sideWordsKeys;
    // "never read": far enough back that now minus it is still a big positive number (long.MinValue would overflow)
    private const long SideNever = long.MinValue / 4;
    private long sideWordsAt = SideNever, sideBlueprintsAt = SideNever, sideUiAt = SideNever;
    private bool sideUi;
    private bool sideKeyEnabled, sideViewOpen, sideInputOpen, sideAlphaRead;
    private float? sideAlpha;
    private float sideAlphaNow;
    private ShaperRect? sideGiven;
    // what the Terrain tab shows: re-read only when the job, variant or armed tool changes (reference checks, no words read)
    private object? sideSeenJob, sideSeenVariant, sideSeenArmed;
    private SideTool sideTool = SideTool.None;
    private string? sideOtherLine;
    private UiImage?[] sideBrushIcons = new UiImage?[6], sideAreaIcons = new UiImage?[4];
    private UiImage? sideTabIcon;
    // the material tiles (recent picks first, then the ground's own materials) and the blueprints, re-read at most once a second
    private MaterialChoice[] sideMaterials = [];
    private UiImage?[] sideMaterialIcons = [];
    private MaterialPicker? sideMaterialsFrom;
    private int sideRecentSeen = -1;
    private BlueprintCard[] sideBlueprints = [];
    private string[] sideBlueprintNames = [];
    /// <summary>Each tile's id is its blueprint's, not its place's: a click that began on one never ends on another that moved there.</summary>
    private string[] sideBlueprintIds = [];
    private UiImage?[] sideBlueprintPictures = [];
    // why the brushes or the area tools are greyed out (their tip), and the mix the brush paints with: read on the tick
    private string? sideBrushWhy, sideAreaWhy;
    private int sideMixSeen;
    // a mix is shown by its own materials: they are the first tiles, lit, each with its share ("×2")
    private string[] sideMixParts = [];
    // what Swap material's two slots hold, read when it changes
    private (int From, int Into, MaterialPicker Of)? sideSlotsSeen;
    private (UiImage? Icon, string Name) sideChange, sideInto;
    private const int SideBlueprintsMax = 12;
    // the Blueprints tab asked for this PC's blueprints and the player's server copies in this world
    private bool sideBlueprintsAsked;
    private static readonly IReadOnlyList<JobVariant> GroundBrushes = ShaperJobs.ById("ground")!.Group(""),
        GroundAreas = ShaperJobs.ById("ground")!.Group("area");
    private static readonly string[] SideMaterialIds = Enumerable.Range(0, 8).Select(i => "##side.material." + i).ToArray();

    /// <summary>The client's part of the side panel (undo, redo, the eyedropper, strokes); null in host tests without one.</summary>
    internal SidePanelHooks? SideHooks { get; set; }

    /// <summary>The side panel's state this tick (tests).</summary>
    internal SidePanelState SideState { get { lock (gate) return sideState; } }
    /// <summary>The player pressed the side panel's key to use it (tests).</summary>
    internal bool SideFocus { get { lock (gate) return sideFocus; } }
    /// <summary>What the Terrain tab shows (tests).</summary>
    internal SideTool SideTool { get { lock (gate) { ReadSideTool(); return sideTool; } } }
    internal string? SideOtherLine { get { lock (gate) { ReadSideTool(); return sideOtherLine; } } }
    internal SideTab SideTabShown { get { lock (gate) return sideTab; } }
    internal bool SideWordsRead { get { lock (gate) return sideWords is not null; } }
    internal (bool On, SideDock Dock, bool Folded) SideChoices { get { lock (gate) return (sideOn, sideDock, sideFolded); } }
    /// <summary>Whether Kiln's menu is open (tests replace it).</summary>
    internal Func<bool>? SideMenuOpen { get; init; }

    // ---- the tick (client main thread, under the gate) ----

    /// <summary>One tick of the side panel: its settings, key, rules and windows. Called from <see cref="Tick"/>.</summary>
    internal void TickSidePanel()
    {
        ReadSideSettings();
        TickWallOutlines();
        long now = Clock();
        if (now - sideUiAt >= 1000)
        {
            // Kiln's UI is asked about once a second, never every tick: whether it is up (the key and windows wait for it)
            sideUiAt = now;
            sideUi = Ui.Available;
            if (sideUi) EnsureSideKey();
        }
        bool cardOpen = State.Open && !Palette.Open, ring = State.Open && Palette.Open;
        if (!modeOn || ring || cardOpen || !sideOn || !session.Grant.CanUse) sideFocus = false;
        // Kiln objects are written only on a change and read at most once a second (ReadSideWords), never every tick.
        bool keyEnabled = modeOn && sideOn;
        if (sideKey is not null && keyEnabled != sideKeyEnabled) { sideKey.Enabled = keyEnabled; sideKeyEnabled = keyEnabled; }
        // the show or hide key: in Shaper mode, the panel on or off (outside it the key is the game's and other mods')
        if (sideShowKey is not null && modeOn != sideShowKeyEnabled) { sideShowKey.Enabled = modeOn; sideShowKeyEnabled = modeOn; }
        sideState = SidePanelRules.Decide(new(modeOn, sideOn, session.Grant.CanUse, (SideMenuOpen ?? MenuOpen)(), sideFolded, cardOpen, ring, sideFocus));
        bool shown = sideState.Show != SideShow.Hidden;
        if (shown)
        {
            ReadSideTool();
            if (now - sideWordsAt >= 1000) ReadSideWords(now);
            ReadSideMix();
            ReadSideSlots();
            if (sideTab == SideTab.Blueprints && now - sideBlueprintsAt >= 1000) ReadSideBlueprints(now);
        }
        if (!sideUi) return;
        if (sideAlphaRead && sideAlpha is { } before && sideAlphaNow != before) { sideView?.Dispose(); sideInput?.Dispose(); sideView = sideInput = null; }
        if (sideAlphaRead) sideAlpha = sideAlphaNow;
        sideAlphaRead = false;
        if (sideView is null && shown)
        {
            // Two windows with one drawing: a picture that never takes input while the player plays, and a clickable copy shown
            // instead only while the pointer is free for it (SidePanelRules). Options are fixed when a window is made.
            EnsureSideTheme();
            (sideView, sideInput) = MakeSideWindows();
            sideGiven = null;
            sideViewOpen = sideInputOpen = false;
        }
        // Kiln closes a window whose draw keeps failing: the pointer it held is the world's again, so the key's hold ends too.
        if (sideInputOpen && sideInput is { Open: false }) { sideInputOpen = false; sideFocus = false; sideState = sideState with { Clickable = false }; }
        if (sideViewOpen && sideView is { Open: false }) sideViewOpen = false;
        bool view = shown && !sideState.Clickable, use = shown && sideState.Clickable;
        // the open and fold slide (RingLook's strip tokens): from hidden to shown, and on every fold or unfold
        if (shown && (!sideWasShown || sideState.Show != sideShownAs)) sideSlideAt = now;
        sideWasShown = shown; sideShownAs = sideState.Show;
        if (sideView is not null && sideViewOpen != view) { sideView.Open = sideViewOpen = view; if (view) sideGiven = null; }
        if (sideInput is not null && sideInputOpen != use) { sideInput.Open = sideInputOpen = use; if (use) sideGiven = null; }
    }

    /// <summary>The panel's two windows, closed.</summary>
    internal (UiWindow View, UiWindow Input) MakeSideWindows()
    {
        var made = (View: Ui.Window("Shaper side panel", ui => DrawSide(ui, false), SideOptions(false, sideTheme)),
            Input: Ui.Window("Shaper side panel (in use)", ui => DrawSide(ui, true), SideOptions(true, sideTheme)));
        // made again (another opacity): a locked window doesn't take its place from ImGui's file, so it gets the last one here
        if (WindowLock.Available && sidePut is { } at) { GiveSide(made.View, at); GiveSide(made.Input, at); }
        return made;
    }

    /// <summary>The side windows: no title bar, no background, the classic look inside (its Ui.Scale is what Kiln places the
    /// window with), and <paramref name="theme"/>: the window itself without a frame or padding (<see cref="SideThemeSpec"/>).
    /// The player can't drag or resize them (<see cref="WindowLock"/>): the panel is docked, and <see cref="PlaceSide"/> places
    /// it. A Kiln older than the lock lets them, and the panel goes back to its place. The size is the first frame's, before the
    /// layout is known: it fits a small screen at the biggest UI scale (Kiln uses a locked window's size as given).</summary>
    internal static UiWindowOptions SideOptions(bool interactive, UiTheme? theme) => WindowLock.Lock(new()
    {
        Interactive = interactive, Backdrop = false, TitleBar = false, ClassicLook = true, BackgroundAlpha = 0, StartOpen = false,
        Width = 120, Height = 120, PlacementId = interactive ? "kiln-shaper.side.use" : "kiln-shaper.side.view", Theme = theme,
    });

    /// <summary>side-panel-fit: the side windows' own look. 1.7.0's windows had the classic game look: a gold 1-pixel border
    /// (drawn 8 units outside the panel, where Shaper put the window's edge) and a padding of 14 × 12 units at the display's DPI
    /// scale (half of it clipped the panel's edges). The window is now exactly the panel's surface, which Shaper draws: no
    /// border, no padding, no background. Kiln 33.7 has no colour for ImGui's resize grip (UiColorSlot), so where the
    /// window isn't locked (<see cref="WindowLock"/>) the grip in its corner stays the look's, under the panel's surface (85 %
    /// to fully opaque).</summary>
    internal static UiThemeSpec SideThemeSpec() => new()
    {
        Base = UiStyle.Game,
        Colors = { [UiColorSlot.Border] = new Color(0, 0, 0, 0), [UiColorSlot.WindowBg] = new Color(0, 0, 0, 0) },
        Vars = { [UiStyleVar.WindowPadding] = (0, 0), [UiStyleVar.WindowBorderSize] = (0, 0) },
        Background = 0,
    };

    private void EnsureSideTheme()
    {
        if (sideThemeTried) return;
        sideThemeTried = true;
        try { sideTheme = Ui.Themes.Define("side-panel", SideThemeSpec()); }
        catch (Exception e) when (e is InvalidOperationException or NotSupportedException or ArgumentException) { sideTheme = null; }
    }

    private void ReadSideSettings()
    {
        if (sideSettingsRead) return;
        sideSettingsRead = true;
        var settings = Config.Find("kiln-shaper-client") is ModConfig<ShaperClientSettings> c ? c.Value : null;
        (sideOn, sideDock, sideFolded) = SidePanelSettings.Read(settings);
    }

    private void EnsureSideKey()
    {
        if (sideKeyTried) return;
        sideKeyTried = true;
        try
        {
            sideKey = KeyBindings.Register(SidePanelRules.KeyId, SidePanelRules.DefaultKey, () => incoming.Enqueue(ToggleSideFocus),
                ShaperLocale.Get("side_panel.key"), "Kiln Shaper");
            sideKey.Enabled = sideKeyEnabled = false; // only in Shaper mode: outside it the key is the game's (and other mods')
        }
        catch (Exception e) when (e is InvalidOperationException or NotSupportedException or ArgumentException) { sideKey = null; }
        try
        {
            sideShowKey = KeyBindings.Register(SidePanelRules.ShowKeyId, SidePanelRules.ShowDefaultKey, () => incoming.Enqueue(ToggleSideShown),
                ShaperLocale.Get("side_panel.toggle_key"), "Kiln Shaper");
            sideShowKey.Enabled = sideShowKeyEnabled = false;
        }
        catch (Exception e) when (e is InvalidOperationException or NotSupportedException or ArgumentException) { sideShowKey = null; }
    }

    /// <summary>side-panel-fit (Echo D. Void): the show or hide key turns the panel on or off as Settings → Display → Side panel
    /// does (saved), with a toast that says how to get it back. Only in Shaper mode.</summary>
    internal void ToggleSideShown()
    {
        lock (gate)
        {
            if (disposed || !modeOn) return;
            ReadSideSettings();
            bool on = !sideOn;
            SetSideOn(on);
            EscapeToast(on ? ShaperLocale.Get("side_panel.shown_toast") : ShaperLocale.Get("side_panel.hidden_toast", SideShowKeyName));
        }
    }

    /// <summary>The side panel's key: frees the pointer for the panel, or gives it back to the world. Nothing during a stroke,
    /// with the ring open, or while a card already gives the pointer.</summary>
    internal void ToggleSideFocus()
    {
        lock (gate)
        {
            if (disposed) return;
            if (sideFocus) { sideFocus = false; return; }
            bool ring = State.Open && Palette.Open, cardOpen = State.Open && !Palette.Open;
            if (cardOpen || !SidePanelRules.MayFocus(modeOn, sideOn, session.Grant.CanUse, ring, SideHooks?.Stroking() == true)) return;
            sideFocus = true;
            if (sideFolded) SetSideFolded(false);
        }
    }

    /// <summary>The panel stops taking the pointer at once (leaving Shaper mode, Back with the panel in use): its clickable copy
    /// draws nothing from now on, and the next tick puts the picture back.</summary>
    private void DropSideFocus()
    {
        sideFocus = false;
        sideState = sideState with { Clickable = false };
    }

    /// <summary>One layer of Back (the mouse's Back button, a rebound "back" key) while no card is open: the panel in use gives
    /// the world its pointer back. False when the panel wasn't in use.</summary>
    private bool SideBack()
    {
        if (!sideFocus) return false;
        DropSideFocus();
        return true;
    }

    // ---- what the Terrain tab shows ----

    private void ReadSideTool()
    {
        var variant = VariantOf(job);
        if (ReferenceEquals(job, sideSeenJob) && ReferenceEquals(variant, sideSeenVariant) && ReferenceEquals(armedTool, sideSeenArmed)) return;
        sideSeenJob = job; sideSeenVariant = variant; sideSeenArmed = armedTool;
        ReadSideOtherLine(variant);
        if (sideTool.Picked && !sideTool.Area) SyncArmedSettings();
    }

    /// <summary>The page and its "Using {tool}" line. The line is not part of the layout's input (two other tools give the same
    /// page), so a new one lays the panel out again.</summary>
    private void ReadSideOtherLine(JobVariant? variant)
    {
        string? before = sideOtherLine;
        (sideTool, sideOtherLine) = SideToolOf(job, variant, armedTool);
        if (sideOtherLine != before) sideLayout = null;
    }

    /// <summary>The Terrain tab's page for the tool in hand: a ground brush, an area tool of Ground, nothing picked yet, or
    /// another tool (with "Using {tool} · pick a ground tool here"). side-panel-fit: a card of its own (Settings, Props,
    /// Blueprints, History, the admin cards) is not a tool in hand: "Pick a ground tool here", never "Using Settings".</summary>
    internal static (SideTool Tool, string? OtherLine) SideToolOf(ShaperJob? job, JobVariant? variant, IShaperTool? armed)
    {
        if (job?.Id == "ground" && variant is not null)
        {
            bool area = variant.Group == "area";
            int index = IndexIn(job.Group(variant.Group), variant);
            if (index >= 0) return (new(area, index, false), null);
        }
        string? name = armed?.Name ?? (variant is { Kind: not JobKind.View } && job?.Id != "history" ? variant.Label : null);
        if (name is not null) return (new(false, -1, true), ShaperLocale.Get("side_panel.other_tool", name));
        return job is null ? (SideTool.None, null) : (new(false, -1, true), ShaperLocale.Get("side_panel.pick_ground"));
    }

    private static int IndexIn(IReadOnlyList<JobVariant> list, JobVariant v)
    {
        for (int i = 0; i < list.Count; i++) if (ReferenceEquals(list[i], v)) return i;
        return -1;
    }

    private void ReadSideWords(long now)
    {
        sideWordsAt = now;
        string key = SideKeyName;
        // A language or key change: read every word again (one text read a second otherwise, never per frame). The hints name
        // many of Shaper's keys (undo, redo, size, strength, confirm, back): any change on the Keys page makes a new map.
        string language = ShaperLocale.Get("side_panel.tabs.terrain");
        var keys = ShaperShortcuts.Display;
        if (sideWords is null || language != sideWordsLanguage || key != sideWordsKey || !ReferenceEquals(keys, sideWordsKeys))
        {
            sideWordsLanguage = language; sideWordsKey = key; sideWordsKeys = keys;
            sideWords = SideWords.Read(key);
            sideWordsVersion++;
            sideMixSeen = 0; // its names are read again too
            ReadSideOtherLine(VariantOf(job));
        }
        ReadSideMaterials();
        sideSlotsSeen = null;
        sideBrushWhy = SideWhy(GroundBrushes); sideAreaWhy = SideWhy(GroundAreas);
        if (!sideUi) return;
        sideAlphaNow = PanelChrome.BackgroundAlpha(Ui.Themes.Player); // the player's opacity: windows are made again on a change
        sideAlphaRead = true;
        // the art cache may have let a picture go since: ask again (cheap, once a second)
        for (int i = 0; i < GroundBrushes.Count && i < sideBrushIcons.Length; i++) sideBrushIcons[i] = VariantPicture(GroundBrushes[i], 255, 251, 236).Image;
        for (int i = 0; i < GroundAreas.Count && i < sideAreaIcons.Length; i++) sideAreaIcons[i] = VariantPicture(GroundAreas[i], 255, 251, 236).Image;
        sideTabIcon = GlyphImage("ground", 255, 251, 236);
    }

    /// <summary>The material tiles: a mix's own materials first, then the player's recent picks, then the ground's own materials
    /// (the game's terrain set, in the game's order), eight at most; "More materials" opens the full picker.</summary>
    private void ReadSideMaterials()
    {
        int recentKey = recent.Count == 0 ? 0 : HashCode.Combine(recent.Count, recent[0], recent[^1]);
        if (ReferenceEquals(sideMaterialsFrom, Materials) && recentKey == sideRecentSeen) return;
        sideMaterialsFrom = Materials; sideRecentSeen = recentKey;
        var mixed = (SideGroundsOwn ? [] : mix).OrderBy(x => x.Key).Where(x => Materials.Of(x.Key) is not null).Take(8).ToArray();
        sideMixParts = mixed.Select(x => "×" + x.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        sideMaterials = SideMaterialChoices(Materials.Choices, [.. mixed.Select(x => x.Key), .. recent], 8);
        sideMaterialIcons = sideUi ? sideMaterials.Select(m => (UiImage?)Ui.ItemImage(m.Icon)).ToArray() : new UiImage?[sideMaterials.Length];
        sideMixSeen = 0;
        sideLayout = null;
    }

    /// <summary>The mix the brush paints with (made in the material picker): the panel says it where it names the material, as
    /// the card does. Every tick, without making a string until the mix changes.</summary>
    private void ReadSideMix()
    {
        int seen = 0;
        bool own = SideGroundsOwn; // Raise uses no material then: neither one nor a mix
        if (!own) foreach (var (m, parts) in mix) seen += (m + 1) * 8191 + parts * 131 * (m + 7); // the same in any order
        if (sideWords is not { } words || seen == sideMixSeen && (words.Mix is null) == (seen == 0)) return;
        sideMixSeen = seen;
        string? line = own || mix.Count == 0 ? null : ShaperLocale.Get("panel.material.mix", string.Join(" · ", mix.OrderBy(x => x.Key).Select(x =>
            $"{Materials.Choices.FirstOrDefault(c => c.Material == x.Key)?.Name ?? ShaperLocale.Get("panel.material.unnamed")} ×{x.Value}")));
        if (line == words.Mix) return;
        sideWords = words with { Mix = line };
        sideLayout = null;
        sideMaterialsFrom = null; // the mix's own materials come first
        ReadSideMaterials();
        sideMixSeen = seen;
    }

    /// <summary>What Swap material's slots show. Every tick, without making anything until one changes.</summary>
    private void ReadSideSlots()
    {
        if (!sideTool.Replace) return;
        int from = fromMaterial ?? 0, into = air ? -1 : water ? -2 : material;
        if (sideSlotsSeen is { } seen && seen.From == from && seen.Into == into && ReferenceEquals(seen.Of, Materials)) return;
        sideSlotsSeen = (from, into, Materials);
        sideChange = SideSlotOf(from);
        sideInto = into == -1 ? (sideUi ? AirPicture() : null, AirName) : into == -2 ? (sideUi ? WaterPicture() : null, WaterName) : SideSlotOf(into);
    }
    private (UiImage? Icon, string Name) SideSlotOf(int value) => value != 0 && Materials.Of((byte)value) is { } m
        ? (sideUi ? Ui.ItemImage(m.Icon) : null, m.Name) : (null, ShaperLocale.Get("panel.material.pick_one"));

    /// <summary>Whether a material tile fills "Change" (Swap material only). The rule is the middle click's, "Change" first, then
    /// "Into", so the lit slot is also the one a middle click fills.</summary>
    private bool SideFillsChange => sideTool.Replace && sideSeenVariant is { } swap && !ChangeFilled(swap);
    /// <summary>What the panel's material part shows (tests): the lit slot, both slots' names, and a mix's tiles with their shares.</summary>
    internal (bool FillsChange, string Change, string Into, string[] Mix) SideMaterialState
    { get { lock (gate) return (SideFillsChange, sideChange.Name, sideInto.Name, sideMixParts.Select((parts, i) => sideMaterials[i].Name + " " + parts).ToArray()); } }
    /// <summary>Raise uses the ground's own material: no tile is lit, as the card shows no material then.</summary>
    internal bool SideGroundsOwn => sideTool.Raise && groundsOwn;
    /// <summary>A click on a slot: a tile or a middle click fills it next.</summary>
    internal void SideLightSlot(bool change) { lock (gate) if (sideTool.Replace && sideSeenVariant is { } swap) FillNext(swap, change); }

    /// <summary>Why the player can't use these tools (a group's tools share their permission), or null when they can.</summary>
    private string? SideWhy(IReadOnlyList<JobVariant> tools)
    {
        var ground = ShaperJobs.ById("ground")!;
        if (Allowed(ground) && ShaperJobs.Allowed(tools[0], session.Grant)) return null;
        // the group may use the other half of Ground: name the half it can't
        return ShaperJobs.Why(ground, session.Grant) is { Length: > 0 } why ? why
            : ReferenceEquals(tools, GroundAreas) ? ShaperLocale.Get("side_panel.no_area_tools") : ShaperLocale.Get("side_panel.no_brushes");
    }

    internal static MaterialChoice[] SideMaterialChoices(IReadOnlyList<MaterialChoice> all, IReadOnlyList<byte> recentPicks, int most)
    {
        var picked = new List<MaterialChoice>();
        foreach (byte m in recentPicks)
            if (all.FirstOrDefault(c => c.Material == m) is { } c && !picked.Contains(c)) picked.Add(c);
        foreach (var c in all.Where(c => c.Category == "Ground").OrderBy(c => c.Material))
            if (!picked.Contains(c)) picked.Add(c);
        foreach (var c in all.OrderBy(c => c.Material))
            if (!picked.Contains(c)) picked.Add(c);
        return picked.Take(most).ToArray();
    }

    private void ReadSideBlueprints(long now)
    {
        sideBlueprintsAt = now;
        if (!sideBlueprintsAsked && session.Connected) // (without a server the question would be lost, and not asked again)
        {
            // the tab was chosen in an earlier world: this one's server copies are not known yet
            sideBlueprintsAsked = true;
            RefreshOwnBlueprints();
        }
        sideBlueprints = blueprints.Mine.Take(SideBlueprintsMax).ToArray(); // again every second: a picture may have come
        sideBlueprintIds = sideBlueprints.Select(c => "##side.blueprint." + c.Key).ToArray();
        bool same = sideBlueprints.Length == sideBlueprintNames.Length;
        for (int i = 0; same && i < sideBlueprints.Length; i++) same = sideBlueprints[i].Name == sideBlueprintNames[i];
        if (!same)
        {
            // the names are laid out with the panel, and its input holds only their count
            sideBlueprintNames = sideBlueprints.Select(c => c.Name).ToArray();
            sideLayout = null;
        }
        sideBlueprintPictures = sideUi ? sideBlueprints.Select(BlueprintPicture).ToArray() : new UiImage?[sideBlueprints.Length];
    }

    // ---- choices ----

    /// <summary>A tool tile on the Terrain tab: exactly what picking it on the ring does (<c>Choose</c>), then the world gets the
    /// pointer back, so the player can start shaping (an area tool: marking the area).</summary>
    internal bool SidePick(bool area, int index)
    {
        lock (gate)
        {
            var ground = ShaperJobs.ById("ground")!;
            var list = area ? GroundAreas : GroundBrushes;
            if (index < 0 || index >= list.Count) return false;
            var v = list[index];
            if (SideWhy(list) is { } why) { Message = why; Say?.Invoke(why); return false; }
            if (!Choose(ground, v)) return false;
            if (SideRefused(v)) return false; // the pointer stays: the panel's materials are the way out
            sideFocus = false;
            return true;
        }
    }

    /// <summary>The Brush | Area switch: the group's first tool, as the Ground card's own switch does (the pointer stays).</summary>
    internal bool SideSwitch(bool area)
    {
        lock (gate)
        {
            var ground = ShaperJobs.ById("ground")!;
            ReadSideTool();
            if (sideTool.Picked && sideTool.Area == area) return false;
            var list = area ? GroundAreas : GroundBrushes;
            if (SideWhy(list) is { } why) { Message = why; Say?.Invoke(why); return false; }
            return Choose(ground, list[0], close: false) && !SideRefused(list[0]);
        }
    }

    /// <summary>A brush that could not be armed (Water is chosen, and only Fill takes it) says so: its tile is picked, but
    /// nothing is in the player's hand.</summary>
    private bool SideRefused(JobVariant v)
    {
        if (KindOf(v) != JobKind.Brush || armedTool is not null) return false;
        if (Message is { Length: > 0 } why) Say?.Invoke(why);
        return true;
    }

    /// <summary>A material tile: the brush paints with it, and a mix ends. Swap material: it goes into the lit slot.</summary>
    internal void SidePickMaterial(byte value)
    {
        lock (gate)
        {
            ReadSideTool();
            bool change = SideFillsChange;
            if (change) SetFromMaterial(value);
            else SetMaterial(value); // ends a mix
            if (sideTool.Replace && sideSeenVariant is { } swap) FillNext(swap, !change);
        }
    }

    internal void SetSideTab(SideTab tab)
    {
        lock (gate)
        {
            if (sideTab == tab) return;
            sideTab = tab;
            if (tab == SideTab.Blueprints) { sideBlueprintsAsked = false; sideBlueprintsAt = SideNever; } // the next tick asks
        }
    }

    /// <summary>A blueprint on the Blueprints tab: what its Place button on the Blueprints card does.</summary>
    internal bool SidePlace(int index)
    {
        lock (gate)
        {
            if (index < 0 || index >= sideBlueprints.Length) return false;
            var card = sideBlueprints[index];
            blueprints.Select(card.Key); // the card shows it when it opens, if its tab and search do
            var actions = ActiveSchematicActions;
            // this card, not the Blueprints card's choice: its tab or search may not show the player's own blueprints
            if (BlueprintActionUnavailable(BlueprintAction.Place, card, actions) is { } why)
            { blueprintStatus = why; Say?.Invoke(why); return false; } // (a place already under way goes on)
            RunBlueprintAction(BlueprintAction.Place, card, actions);
            if (placeStep == PlaceStep.None && blueprintLoadId == 0) return false; // it said why
            sideFocus = false;
            return true;
        }
    }

    internal void SetSideFolded(bool folded)
    {
        lock (gate)
        {
            if (sideFolded == folded) return; // (a drag on the folded tab's edge asks on every frame)
            sideFolded = folded;
            SaveSide(SidePanelSettings.FoldedKey, folded);
        }
    }

    internal void SetSideOn(bool on)
    {
        lock (gate)
        {
            sideOn = on;
            if (!on) sideFocus = false;
            SaveSide(SidePanelSettings.OnKey, on);
        }
    }

    internal void SetSideDock(SideDock dock)
    {
        lock (gate)
        {
            sideDock = dock;
            SaveSide(SidePanelSettings.LeftKey, dock == SideDock.Left);
        }
    }

    /// <summary>Settings → Display: "Side panel: On · Off" and its edge, "Right · Left" (chips, as Text size).</summary>
    private void DrawSidePanelSettings(UiDraw ui, UiKit k, string label, float column)
    {
        float top = ui.Cursor.ScreenY;
        int picked = CardRows.Choice(ui, k, "settings.side", label,
            [ShaperLocale.Get("side_panel.off"), ShaperLocale.Get("side_panel.left"), ShaperLocale.Get("side_panel.right")],
            !sideOn ? 0 : sideDock == SideDock.Left ? 1 : 2, column: column);
        if (CardRows.Pointed(ui, top)) settingPointed = SettingNote.Side;
        if (picked >= 0) ChooseSidePanel(picked);
    }

    /// <summary>The Settings card's row: 0 off, 1 at the left edge, 2 at the right edge.</summary>
    internal void ChooseSidePanel(int choice)
    {
        if (choice > 0 && sideDock != (choice == 1 ? SideDock.Left : SideDock.Right)) SetSideDock(choice == 1 ? SideDock.Left : SideDock.Right);
        if (sideOn != choice > 0) SetSideOn(choice > 0);
    }

    private string SideKeyName => sideKey is { } b ? KeyBindings.HintKey(b) ?? b.Key.ToString() : SidePanelRules.DefaultKey;
    private string SideShowKeyName => sideShowKey is { } b ? KeyBindings.HintKey(b) ?? b.Key.ToString() : SidePanelRules.ShowDefaultKey;

    private void SaveSide(string key, bool value) =>
        SaveOnTick((out string error) => SidePanelSettings.Save(Config.Find("kiln-shaper-client"), key, value, out error), ShaperLocale.Get("panel.settings.not_saved"));

    /// <summary>A Size or Strength step on the panel: the same fields and re-arm the card's sliders use. Size is in cells across,
    /// as on the card.</summary>
    internal void SideNumber(string id, int value)
    {
        lock (gate)
        {
            switch (id)
            {
                case "size": radius = Math.Clamp((value - 1) / 2, 0, Math.Max(64, radius)); break;
                case "strength": strength = Math.Clamp(value, sideTool.Area ? 1 : 0, 100); break;
                case "cells": amount = Math.Clamp(value, 1, 256); break;
                default: return;
            }
            OptionsChanged();
        }
    }

    internal (int Value, int Min, int Max) SideNumberRange(string id) => id switch
    {
        "size" => (2 * radius + 1, 1, 2 * Math.Max(64, radius) + 1),
        "strength" => (strength, sideTool.Area ? 1 : 0, 100),
        "cells" => (amount, 1, 256),
        _ => (0, 0, 1),
    };

    /// <summary>"More materials": the Ground card with the material picker open, the picker every card uses, for the lit slot.</summary>
    internal void SideMoreMaterials()
    {
        lock (gate)
        {
            bool change = SideFillsChange;
            sideFocus = false;
            OpenJob("ground");
            OpenFlyout(change);
        }
    }
    /// <summary>Whether the open picker fills "Change" (tests).</summary>
    internal bool? PickerFillsChange { get { lock (gate) return flyoutOpen ? fromSlot : null; } }

    // ---- drawing (render thread) ----
    // Every frame: no measuring, no layout, no allocation (index loops, not foreach over the layout's lists).

    private void DrawSide(UiDraw ui, bool clickable)
    {
        lock (gate)
        {
            if (disposed || sideState.Show == SideShow.Hidden || sideState.Clickable != clickable) return;
            if (!ui.HasLayout || !UiWidgets.Available || sideWords is null) return;
            using var look = ui.Look(UiStyle.Game);
            // ImGui's item spacing would add to the body's height (and the hit boxes): the panel places every part itself
            using var spacing = ui.PushVar(UiStyleVar.ItemSpacing, 0, 0);
            var k = sideKit.Begin(ui);
            // Back gives the world back, as one layer of Esc: Esc (while "back" keeps it, plain), or the pad's B. A rebound
            // "back" and the mouse's Back button come through OnPanelKey.
            bool menu = ui.MenuOpen || MenuOpen();
            if (clickable && sideFocus && !menu &&
                ((!Shortcuts.Changed("back") && ui.HeldMods == KeyMods.None && ui.KeyPressed(UiKey.Escape, claim: true)) | ui.KeyPressed(UiKey.GamepadB, claim: true)))
                sideFocus = false; // this frame still draws: the next tick puts the picture in its place
            // side-panel-fit: one unit for the whole panel, the game look's, which Kiln draws its words and slider at (this
            // window's Ui.Scale is the classic look's, the display's DPI rule; the ring's tool list is drawn at it)
            var game = UiGameLook.Available ? UiGameLook.Scale : default;
            var input = SideLayoutInput.InWindow(ui.Width, ui.Height, ui.Scale, game.Scale, game.PlayerScale, sideCardsAtDpi ? ui.Scale : 0,
                ShaperTextScale.Of(k), sideDock, sideState.Show == SideShow.Tab, sideTab, sideTool, clickable, sideMaterials.Length,
                sideBlueprints.Length, sideWordsVersion) with { BlueprintsReading = libraryReading && sideBlueprints.Length == 0, SizeLocked = WindowLock.Available };
            long now = Clock();
            if (now - sideFontAt >= 1000)
            {
                sideFontAt = now;
                float word = k.Measure(sideWords.Blueprints, GameTextStyle.UiControl, SidePanelLayout.TitleUnits).Width;
                if (word != sideFontWidth) { sideFontWidth = word; sideLayout = null; }
            }
            var l = SideLayoutFor(input, sideMeasure ??= (text, units) => sideKit.Measure(text, GameTextStyle.UiControl, units));
            PlaceSide(ui.Width, ui.Height, ui.Scale, clickable ? sideInput : sideView, clickable ? sideView : sideInput, l);
            float dx = SideSlide(now, sideSlideAt, l.Unit, l.Dock);
            var w = l.Window;
            k.Rect(w.X + dx, w.Y, w.Right + dx, w.Bottom, PanelArt.Surface(sideAlphaNow)); // the player's opacity, read once a second
            k.Rect(w.X + dx, w.Y, w.Right + dx, w.Bottom, k.TokenColor(UiToken.Edge), Math.Max(1, l.Unit));
            if (l.Input.Folded) DrawSideTab(k, l, dx, now);
            else
            {
                DrawSideHeader(k, l, dx, now);
                DrawSideBody(ui, k, l, dx, now);
                DrawSideFooter(k, l, dx, now);
            }
            PanelLayout.End(ui);
        }
    }

    private Func<string, float, (float Width, float Height)>? sideMeasure;

    /// <summary>The panel laid out for <paramref name="input"/>: the last frame's while nothing changed. What the input does not
    /// hold (names, the "Using" line, the mix, the font) sets <c>sideLayout</c> to null when it changes.</summary>
    /// <param name="measure">Kiln's: pixels for a size in units.</param>
    internal SidePanelLayout SideLayoutFor(in SideLayoutInput input, Func<string, float, (float Width, float Height)> measure)
    {
        lock (gate)
        {
            if (sideLayout is null || sideLayout.Input != input)
                sideLayout = SidePanelLayout.Build(input, sideWords ?? SideWords.Read(SideKeyName), sideBlueprintNames, sideOtherLine, SidePanelLayout.InUnits(measure, input.Scale));
            return sideLayout;
        }
    }

    /// <summary>Docks the window where the layout says (pixels), and again only when it is somewhere else: a new layout, another
    /// screen, or the player dragged it on a Kiln that can't lock it (the panel is docked, so it goes back). Kiln applies a move
    /// on the window's next frame. The window is
    /// the panel's surface exactly (side-panel-fit: 1.7.0 gave it 8 units more all round, where the classic look drew its gold
    /// border). Kiln places windows in its Ui.Scale (UiPlacer), which is this window's.</summary>
    /// <param name="twin">The panel's other window. A locked one that was never shown would open in the middle of the screen for
    /// a frame, so it is given this one's place.</param>
    internal void PlaceSide(float width, float height, float scale, UiWindow? window, UiWindow? twin, SidePanelLayout l)
    {
        if (window is null) return;
        var want = SidePanelLayout.WindowRect(l);
        float off = PanelPlacement.Drawn(window.Placement, width, height, scale) is { } d ? SideOff(d, want) : float.MaxValue;
        // on its pixels, or as near as Kiln puts it once asked (a pixel off would clip the panel's outline)
        if (off <= .6f || off <= 2 && sideGiven == want && sideGivenFrames >= 3) return;
        if (sideGiven == want && sideGivenFrames++ < 3) return; // given: Kiln applies it on the next frame
        sideGiven = want; sideGivenFrames = 0;
        var at = (sidePut = (SideGive(want), width, height, scale)).Value;
        GiveSide(window, at);
        if (WindowLock.Available && twin is { Placement: null }) GiveSide(twin, at);
    }

    /// <summary>Where the panel was put last: a rect in pixels on a screen of that size and scale.</summary>
    private (ShaperRect At, float Width, float Height, float Scale)? sidePut;

    private static void GiveSide(UiWindow window, (ShaperRect At, float Width, float Height, float Scale) put) =>
        PanelPlacement.Give(window, put.At, put.Width, put.Height, put.Scale);

    /// <summary>How far a window is from where the panel wants it: its largest difference, in pixels.</summary>
    internal static float SideOff(ShaperRect at, ShaperRect want) =>
        Math.Max(Math.Max(MathF.Abs(at.X - want.X), MathF.Abs(at.Y - want.Y)), Math.Max(MathF.Abs(at.Width - want.Width), MathF.Abs(at.Height - want.Height)));

    /// <summary>What Kiln is given for a window on whole pixels: a quarter pixel more. Kiln takes fractions of the screen and
    /// sizes at UI scale 1, and ImGui drops what is behind the point, so 311.99997 would become 311.</summary>
    internal static ShaperRect SideGive(ShaperRect want) => new(want.X + .25f, want.Y + .25f, want.Width + .25f, want.Height + .25f);
    private int sideGivenFrames;
    private long sideSlideAt = SideNever;
    private bool sideWasShown;
    private SideShow sideShownAs;

    /// <summary>How far the panel's contents sit toward its screen edge now, in pixels: the strip's enter slide (RingLook
    /// <c>StripEnterMs</c>, <c>StripSlideUnits</c>, eased) when the panel opens or folds. The window stays where it is docked and
    /// clips what is beyond its edge, so the contents slide in from the edge. 0 once settled; no allocation.</summary>
    internal static float SideSlide(long now, long since, float unit, SideDock dock)
    {
        float t = RingLook.Linear(now, since, RingLook.StripEnterMs);
        if (t >= 1) return 0;
        return (1 - ShaperUiMotion.Ease(t)) * RingLook.StripSlideUnits * unit * (dock == SideDock.Right ? 1 : -1);
    }

    private void DrawSideTab(UiKit k, SidePanelLayout l, float dx, long now)
    {
        var w = l.Window;
        var tile = FeelDraw.Tile(k, "##side.unfold", w.X + dx, w.Y, w.Right + dx, w.Bottom, false, now: now, unit: l.Unit);
        if (sideTabIcon is { } icon) PanelLayout.Picture(k.Draw, k, icon, l.TabIcon.X + dx, l.TabIcon.Y, l.TabIcon.Width);
        DrawSideText(k, l.TabLabel, dx, 0, l.SmallSize / l.Unit, null);
        FeelDraw.TileFront(k, tile);
        // the tab fills its window, which clips the focus ring around it: one more inside its edge
        float inside = SidePanelLayout.Bleed(l.Unit);
        if (tile.Item.Focused) k.Focus(w.X + dx + inside, w.Y + inside, w.Right + dx - inside, w.Bottom - inside);
        // where Kiln can't lock the window, its edges and lower corners are ImGui's to resize it (most of so small a tab at a big
        // Windows scale): a press there is a press on the tab
        if (tile.Clicked || k.Draw.WindowResizedByUser) SetSideFolded(false);
    }

    private void DrawSideHeader(UiKit k, SidePanelLayout l, float dx, long now)
    {
        for (int i = 0; i < l.Tabs.Count; i++)
        {
            var t = l.Tabs[i];
            bool selected = (int)sideTab == i;
            var tile = FeelDraw.Tile(k, t.Id, t.Box.X + dx, t.Box.Y, t.Box.Right + dx, t.Box.Bottom, selected, now: now, unit: l.Unit);
            DrawSideText(k, t.Lines, dx, 0, l.TitleSize / l.Unit, selected ? UiToken.Gold : null);
            FeelDraw.TileFront(k, tile, badge: false); // its gold words, outline and bar say it is chosen: a badge would sit on its words
            if (tile.Clicked) SetSideTab((SideTab)i);
        }
        var f = l.FoldButton;
        var fold = FeelDraw.Tile(k, "##side.fold", f.X + dx, f.Y, f.Right + dx, f.Bottom, false, now: now, unit: l.Unit);
        float cx = (f.X + f.Right) / 2 + dx, cy = (f.Y + f.Bottom) / 2, s = f.Width * .18f, dir = l.Dock == SideDock.Right ? 1 : -1;
        var ink = k.TokenColor(UiToken.Ink);
        FeelDraw.Stroke(k.Draw, cx - s * dir, cy - s * 1.4f, cx + s * dir, cy, Math.Max(1.5f, 2 * l.Unit), ink);
        FeelDraw.Stroke(k.Draw, cx + s * dir, cy, cx - s * dir, cy + s * 1.4f, Math.Max(1.5f, 2 * l.Unit), ink);
        FeelDraw.TileFront(k, fold);
        if (fold.Item.Hovered) k.Tip(f.X + dx, f.Bottom + 4 * l.Unit, sideWords!.Fold, l.Window.Right);
        if (fold.Clicked) SetSideFolded(true);
    }

    private void DrawSideBody(UiDraw ui, UiKit k, SidePanelLayout l, float dx, long now)
    {
        // the region reaches a little past the body, so focus rings and lifted tiles are whole (SidePanelLayout.BodyRegion)
        float bleed = SidePanelLayout.Bleed(l.Unit);
        var area = l.BodyRegion;
        if (dx != 0) area = area with { X = area.X + dx };
        // its scrollbar is the layout's (the parts beside it), in pixels: Kiln's look's is 14 units at the display's DPI scale
        using var bar = ui.PushVar(UiStyleVar.ScrollbarSize, SidePanelLayout.ScrollbarPixels(l.Unit));
        bool shown = PanelLayout.BeginChildAt(ui, k, "##side.body", area);
        try
        {
            if (!shown) return;
            var c = ui.Cursor;
            float ox = c.ScreenX + bleed, oy = c.ScreenY + bleed;
            DrawSideBodyParts(k, l, ox, oy, now);
            var (claimed, high) = l.BodyClaim;
            PanelLayout.ClaimAt(ui, k, ox, oy, claimed, high);
        }
        finally { PanelLayout.EndChildAt(ui, k, area); }
    }

    private void DrawSideBodyParts(UiKit k, SidePanelLayout l, float ox, float oy, long now)
    {
        float text = l.TextSize / l.Unit, small = l.SmallSize / l.Unit;
        for (int i = 0; i < l.Switch.Count; i++)
        {
            var b = l.Switch[i];
            bool selected = sideTool.Picked && sideTool.Area == (i == 1);
            string? why = i == 1 ? sideAreaWhy : sideBrushWhy;
            bool disabled = why is not null;
            var tile = FeelDraw.Tile(k, b.Id, ox + b.Box.X, oy + b.Box.Y, ox + b.Box.Right, oy + b.Box.Bottom, selected, disabled, now, l.Unit);
            DrawSideText(k, b.Lines, ox, oy, small, selected ? UiToken.Gold : disabled ? UiToken.Muted : null);
            FeelDraw.TileFront(k, tile, badge: false);
            if (why is not null && tile.Item.Hovered) k.Tip(ox + b.Box.X, oy + b.Box.Bottom + 4 * l.Unit, why, l.Window.Right);
            if (tile.Clicked && !disabled) SideSwitch(i == 1);
        }
        DrawSideText(k, l.OtherNote, ox, oy, text, UiToken.Gold);
        var group = l.Input.Tool.Area ? GroundAreas : GroundBrushes;
        var icons = l.Input.Tool.Area ? sideAreaIcons : sideBrushIcons;
        for (int i = 0; i < l.Tools.Count && i < group.Count; i++)
        {
            var b = l.Tools[i];
            bool picked = sideTool.Picked && sideTool.Index == i, allowed = ShaperJobs.Allowed(group[i], session.Grant);
            var tile = FeelDraw.Tile(k, b.Id, ox + b.Box.X, oy + b.Box.Y, ox + b.Box.Right, oy + b.Box.Bottom, picked, !allowed, now, l.Unit);
            if (i < icons.Length && icons[i] is { } icon)
                PanelLayout.Picture(k.Draw, k, icon, ox + b.Box.X + (b.Box.Width - l.ToolIcon) / 2, oy + b.Box.Y + SidePanelLayout.IconTopUnits * l.Unit, l.ToolIcon);
            DrawSideText(k, b.Lines, ox, oy, small, picked ? UiToken.Gold : allowed ? null : UiToken.Muted);
            FeelDraw.TileFront(k, tile, l.ToolBadge);
            if (!allowed && tile.Item.Hovered && (l.Input.Tool.Area ? sideAreaWhy : sideBrushWhy) is { } reason)
                k.Tip(ox + b.Box.X, oy + b.Box.Bottom + 4 * l.Unit, reason, l.Window.Right);
            if (tile.Clicked && allowed) SidePick(l.Input.Tool.Area, i);
        }
        DrawSideText(k, l.AreaNote, ox, oy, text, UiToken.Sub);
        for (int i = 0; i < l.Numbers.Count; i++) DrawSideNumber(k, l.Numbers[i], l, ox, oy, now);
        if (l.Slots.Count == 2) DrawSideSlots(k, l, ox, oy, text, now);
        bool fillsChange = SideFillsChange, own = SideGroundsOwn;
        if (l.GroundsOwn is { } ground && SideButton(k, l, ground, ox, oy, small, now, own)) GroundsOwn = !own;
        DrawSideText(k, l.MaterialHeading, ox, oy, text, UiToken.Sub);
        for (int i = 0; i < l.MaterialTiles.Count && i < sideMaterials.Length; i++)
        {
            var r = l.MaterialTiles[i];
            var m = sideMaterials[i];
            bool mixed = !fillsChange && !own && i < sideMixParts.Length;
            bool chosen = fillsChange ? fromMaterial == m.Material : mixed || !own && !water && !air && mix.Count == 0 && material == m.Material;
            var (clicked, item) = FeelDraw.Slot(k, SideMaterialIds[i], ox + r.X, oy + r.Y, ox + r.Right, oy + r.Bottom, sideMaterialIcons[i], chosen,
                corner: mixed ? sideMixParts[i] : null, now: now, badge: !mixed, unit: l.Unit);
            if (item.Hovered) k.Tip(ox + r.X, oy + r.Bottom + 4 * l.Unit, m.Name, l.Window.Right);
            if (clicked) SidePickMaterial(m.Material);
        }
        if (l.MoreMaterials is { } more && SideButton(k, l, more, ox, oy, small, now)) SideMoreMaterials();
        if (l.Eyedropper is { } eye && SideButton(k, l, eye, ox, oy, small, now)) SideHooks?.Sample();
        for (int i = 0; i < l.BlueprintTiles.Count && i < sideBlueprints.Length; i++)
        {
            var b = l.BlueprintTiles[i];
            var tile = FeelDraw.Tile(k, sideBlueprintIds[i], ox + b.Box.X, oy + b.Box.Y, ox + b.Box.Right, oy + b.Box.Bottom, false, now: now, unit: l.Unit);
            float picture = b.Box.Width - 8 * l.Unit;
            if (i < sideBlueprintPictures.Length && sideBlueprintPictures[i] is { } image)
                PanelLayout.Picture(k.Draw, k, image, ox + b.Box.X + 4 * l.Unit, oy + b.Box.Y + 4 * l.Unit, picture);
            DrawSideText(k, b.Lines, ox, oy, small, null);
            FeelDraw.TileFront(k, tile);
            if (tile.Clicked) SidePlace(i);
        }
        DrawSideText(k, l.BlueprintsEmpty, ox, oy, text, UiToken.Sub);
        if (l.BlueprintsButton is { } card && SideButton(k, l, card, ox, oy, small, now)) { sideFocus = false; OpenJob("blueprints"); }
        DrawSideText(k, l.BodyHints, ox, oy, text, UiToken.Sub);
    }

    /// <summary>Swap material's "Change" and "Into": the one the tiles fill is lit. A mix shares its slot, as it does on the tool
    /// strip: up to four pictures, two by two.</summary>
    private void DrawSideSlots(UiKit k, SidePanelLayout l, float ox, float oy, float text, long now)
    {
        var a = l.SlotArrow;
        float right = ox + a.Right, middle = oy + a.Y + a.Height / 2, head = a.Height * .3f, line = Math.Max(1.5f, 2 * l.Unit);
        var ink = k.TokenColor(UiToken.Sub);
        FeelDraw.Stroke(k.Draw, ox + a.X, middle, right, middle, line, ink);
        FeelDraw.Stroke(k.Draw, right - head, middle - head, right, middle, line, ink);
        FeelDraw.Stroke(k.Draw, right - head, middle + head, right, middle, line, ink);
        bool fillsChange = SideFillsChange;
        for (int i = 0; i < 2; i++)
        {
            var b = l.Slots[i];
            bool lit = fillsChange == (i == 0), mixed = i == 1 && sideMixParts.Length > 0;
            var (icon, name) = i == 0 ? sideChange : sideInto;
            DrawSideText(k, b.Lines, ox, oy, text, lit ? UiToken.Gold : UiToken.Sub);
            float x = ox + b.Box.X, y = oy + b.Box.Y;
            var (clicked, item) = FeelDraw.Slot(k, b.Id, x, y, x + b.Box.Width, y + b.Box.Height, mixed ? null : icon, lit, now: now, badge: false, unit: l.Unit);
            if (mixed)
            {
                float gap = 2 * l.Unit, inset = 4 * l.Unit, side = (b.Box.Width - 2 * inset - gap) / 2;
                int count = Math.Min(4, sideMixParts.Length);
                for (int p = 0; p < count; p++)
                    if (sideMaterialIcons[p] is { } picture)
                        PanelLayout.Picture(k.Draw, k, picture, x + inset + p % 2 * (side + gap),
                            count == 2 ? y + (b.Box.Height - side) / 2 : y + inset + p / 2 * (side + gap), side);
            }
            if (item.Hovered) k.Tip(x, y + b.Box.Height + 4 * l.Unit, mixed && sideWords?.Mix is { } mixWordsNow ? mixWordsNow : name, l.Window.Right);
            if (clicked) SideLightSlot(i == 0);
        }
    }

    private void DrawSideNumber(UiKit k, SideNumber n, SidePanelLayout l, float ox, float oy, long now)
    {
        string id = n.Key;
        int step = id == "size" ? 2 : 1; // cells across: always a middle cell
        var (value, min, max) = SideNumberRange(id);
        DrawSideText(k, n.Label, ox, oy, l.TextSize / l.Unit, null);
        var less = FeelDraw.Tile(k, n.LessId, ox + n.Less.X, oy + n.Less.Y, ox + n.Less.Right, oy + n.Less.Bottom, false, value <= min, now, l.Unit);
        DrawSideSign(k, less, false, l.Unit);
        FeelDraw.TileFront(k, less);
        var more = FeelDraw.Tile(k, n.MoreId, ox + n.More.X, oy + n.More.Y, ox + n.More.Right, oy + n.More.Bottom, false, value >= max, now, l.Unit);
        DrawSideSign(k, more, true, l.Unit);
        FeelDraw.TileFront(k, more);
        float v = value;
        // the slider fills its place in the row (Kiln's widgets size in the game look's units, not this window's Ui.Scale)
        PanelLayout.MoveTo(k, ox + n.Slider.X, oy + n.Slider.Y);
        k.Draw.PlaceNextWidget(ox + n.Slider.X, oy + n.Slider.Y, ox + n.Slider.Right, oy + n.Slider.Bottom);
        bool changed = k.Draw.ValueSlider(n.SliderId, ref v, min, max, step, "%.0f", new() { Width = n.Slider.Width / Math.Max(.001f, l.Unit) });
        if (less.Clicked && value > min) SideNumber(id, value - step);
        else if (more.Clicked && value < max) SideNumber(id, value + step);
        else if (changed && (int)MathF.Round(v) != value) SideNumber(id, (int)MathF.Round(v));
    }

    private static void DrawSideSign(UiKit k, in FeelTile t, bool plus, float u)
    {
        float cx = (t.X0 + t.X1) / 2, cy = (t.Y0 + t.Y1) / 2, s = Math.Min(t.Width, t.Height) * .22f, width = Math.Max(1.5f, 2 * u);
        var ink = k.TokenColor(t.Disabled ? UiToken.Muted : UiToken.Ink);
        FeelDraw.Stroke(k.Draw, cx - s, cy, cx + s, cy, width, ink);
        if (plus) FeelDraw.Stroke(k.Draw, cx, cy - s, cx, cy + s, width, ink);
    }

    private bool SideButton(UiKit k, SidePanelLayout l, SideBox b, float ox, float oy, float size, long now, bool lit = false)
    {
        var tile = FeelDraw.Tile(k, b.Id, ox + b.Box.X, oy + b.Box.Y, ox + b.Box.Right, oy + b.Box.Bottom, lit, now: now, unit: l.Unit);
        DrawSideText(k, b.Lines, ox, oy, size, lit ? UiToken.Gold : null);
        FeelDraw.TileFront(k, tile, badge: !lit);
        return tile.Clicked;
    }

    private void DrawSideFooter(UiKit k, SidePanelLayout l, float dx, long now)
    {
        float small = l.SmallSize / l.Unit;
        k.Rect(l.Footer.X + dx + l.Unit * SidePanelLayout.Pad, l.Footer.Y, l.Footer.Right + dx - l.Unit * SidePanelLayout.Pad, l.Footer.Y + Math.Max(1, l.Unit), k.TokenColor(UiToken.Edge));
        if (l.Undo is { } undo && SideButton(k, l, undo, dx, 0, small, now)) SideHooks?.Undo();
        if (l.Redo is { } redo && SideButton(k, l, redo, dx, 0, small, now)) SideHooks?.Redo();
        DrawSideText(k, l.Hints, dx, 0, small, UiToken.Sub);
        DrawSideText(k, l.KeyLine, dx, 0, small, UiToken.Gold);
    }

    /// <summary>Placed lines, moved by (<paramref name="ox"/>, <paramref name="oy"/>). An index loop: a foreach over the
    /// layout's read-only lists would make an enumerator every frame.</summary>
    private static void DrawSideText(UiKit k, IReadOnlyList<SideLine> lines, float ox, float oy, float sizeUnits, UiToken? colour)
    {
        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            k.Text(ox + line.X, oy + line.Y, line.Text, GameTextStyle.UiControl, sizeUnits, colour);
        }
    }

    /// <summary>Out of the world (a menu, loading, leaving): the panel closes and forgets the world's blueprints and pictures.</summary>
    private void HideSide()
    {
        sideFocus = false;
        sideState = default;
        sideWasShown = false; // back in a world, it slides in again
        sideBlueprints = []; sideBlueprintNames = []; sideBlueprintIds = []; sideBlueprintPictures = [];
        sideBlueprintsAsked = false; sideBlueprintsAt = SideNever;
        sideMaterialsFrom = null; sideBrushIcons = new UiImage?[6]; sideAreaIcons = new UiImage?[4]; sideTabIcon = null;
        sideLayout = null;
        if (sideView is not null && sideViewOpen) sideView.Open = sideViewOpen = false;
        if (sideInput is not null && sideInputOpen) sideInput.Open = sideInputOpen = false;
    }

    private void DisposeSide()
    {
        sideView?.Dispose(); sideInput?.Dispose(); sideView = sideInput = null;
        sideKey?.Dispose(); sideKey = null;
        sideShowKey?.Dispose(); sideShowKey = null;
        sideTheme?.Dispose(); sideTheme = null;
    }
}
