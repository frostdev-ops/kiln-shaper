using KilnShaper.Client;
using KilnShaper.Ops;
using KilnShaper.Protocol;

namespace KilnShaper.Tools;

/// <summary>The Shaper Brush in the player's hand, for anything on the game's side that follows it (s5-holo's hologram).
/// Read-only outside Shaper: the brush's controller writes it only on the client's tick thread (its tick, its posted input
/// and the server's answers), and any thread may read it. Each member reads the latest state on its own; to read several
/// that belong together, take one <see cref="Snapshot"/>.
/// <para>Where a dab or preview landed comes back in its result data, in cells, not metres:
/// <see cref="BrushAim.LandedKey"/> (<c>landed=x,y,z</c>) is the brush's centre cell in whole cell coordinates, lift
/// included; its middle in metres is <c>HeldBrush.Grid.CenterOf(cell)</c>. <see cref="BrushAim.RadiusKey"/>
/// (<c>radius</c>) is the brush radius in cells, measured from that middle; in metres it is <c>radius × Grid.CellSize</c>.
/// A brush that hits nothing in reach is refused with <see cref="Protocol.RefusalCode.Nothing"/>; previews never toast it.</para></summary>
public static class HeldBrush
{
    private static HeldBrushState state = Empty(ShaperGrid.Default, 0);

    private static HeldBrushState Empty(ShaperGrid grid, int version) =>
        new(false, false, BrushPreset.Default, Dictionary(BrushPreset.Default), 0, null, 0, grid, version);

    private static Dictionary<string, string> Dictionary(BrushPreset preset) =>
        preset.Write(new ShaperArgs()).Items.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);

    private static HeldBrushState Now => Volatile.Read(ref state);

    /// <summary>Everything at once, from one moment: the same values as the members below, which never mix two states.</summary>
    public static HeldBrushState Snapshot() => Now;

    /// <summary>The brush is in hand and in use: usable here, Shaper mode off and the buttons taken. False in a game menu,
    /// after Esc hands the buttons back, when Shaper mode turns on and when the brush leaves the hand.</summary>
    public static bool Active => Now.Active;

    /// <summary>The left button is down, or a dab is waiting for its answer.</summary>
    public static bool Dabbing => Now.Dabbing;

    /// <summary>What the brush does (tool, size, strength, edge, material, replace's source, mask), wheel changes included.</summary>
    public static BrushPreset Preset => Now.Preset;

    /// <summary>Q+wheel: whole cells above (or below, negative) where the brush lands.</summary>
    public static int Lift => Now.Lift;

    /// <summary>This tick's aim, with its view ray (<see cref="ShaperToolClick.Ray"/>); null while not <see cref="Active"/>.</summary>
    public static ShaperToolClick? Aim => Now.Aim;

    /// <summary>The server's cell grid (from joining): turns <c>landed</c> cells and <c>radius</c> into metres.</summary>
    public static ShaperGrid Grid => Now.Grid;

    /// <summary>Goes up whenever <see cref="Active"/>, <see cref="Preset"/>, <see cref="Lift"/> or <see cref="Grid"/> change;
    /// not for <see cref="Aim"/> or <see cref="Dabbing"/>.</summary>
    public static int Version => Now.Version;

    private static volatile bool hologramShowing;

    /// <summary>Set by the brush hologram (s5-holo) while it draws: the game then skips the yellow aim-cell box while the
    /// brush is <see cref="Active"/>.</summary>
    public static bool HologramShowing { get => hologramShowing; set => hologramShowing = value; }

    /// <summary>Exactly what a dab at <paramref name="click"/> would send now (the same builder the brush uses): the settings,
    /// <c>ray</c>, the crosshair's ground cell as <c>at</c>/<c>center</c> when there is one, <c>lift</c> and <c>stroke</c>
    /// (a new press's stroke unless <see cref="ShaperToolClick.Repeat"/>). Null when there would be no dab: not
    /// <see cref="Active"/>, or in the air with no ray. A preview sends these plus <c>preview.auto=1</c> with
    /// <see cref="RequestFlags.Preview"/>.</summary>
    public static ShaperArgs? DabArgs(ShaperToolClick click) => Now.DabArgs(click);

    /// <summary>Sets everything at once (the brush's controller; tests).</summary>
    internal static void Set(bool active, bool dabbing, BrushPreset preset, int lift, ShaperToolClick? aim, long stroke) =>
        Set(active, dabbing, preset, Dictionary(preset), lift, aim, stroke);

    /// <summary>Sets everything at once with the brush's own settings dictionary (the brush's controller).</summary>
    internal static void Set(bool active, bool dabbing, BrushPreset preset, IReadOnlyDictionary<string, string> settings, int lift,
        ShaperToolClick? aim, long stroke)
    {
        var old = Now;
        bool changed = old.Active != active || old.Preset != preset || old.Lift != lift;
        var copy = ReferenceEquals(settings, old.Settings) || (!changed && Same(settings, old.Settings))
            ? old.Settings : new Dictionary<string, string>(settings, StringComparer.Ordinal);
        changed |= !ReferenceEquals(copy, old.Settings);
        Volatile.Write(ref state, new HeldBrushState(active, dabbing, preset, copy, lift, active ? aim : null, stroke, old.Grid,
            changed ? old.Version + 1 : old.Version));
    }

    /// <summary>The server's grid, from joining.</summary>
    internal static void UseGrid(ShaperGrid grid)
    {
        var old = Now;
        if (old.Grid != grid) Volatile.Write(ref state, old.With(grid, old.Version + 1));
    }

    /// <summary>No brush in hand (the controller when it stops; tests).</summary>
    internal static void Reset()
    {
        var old = Now;
        Volatile.Write(ref state, Empty(old.Grid, old.Version + 1));
        hologramShowing = false;
    }

    private static bool Same(IReadOnlyDictionary<string, string> a, IReadOnlyDictionary<string, string> b) =>
        a.Count == b.Count && a.All(p => b.TryGetValue(p.Key, out string? v) && v == p.Value);
}

/// <summary>One moment of <see cref="HeldBrush"/> (<see cref="HeldBrush.Snapshot"/>): the same members, all from one state.</summary>
public sealed class HeldBrushState
{
    internal HeldBrushState(bool active, bool dabbing, BrushPreset preset, IReadOnlyDictionary<string, string> settings, int lift,
        ShaperToolClick? aim, long stroke, ShaperGrid grid, int version)
    {
        Active = active; Dabbing = dabbing; Preset = preset; Settings = settings; Lift = lift; Aim = aim; Stroke = stroke; Grid = grid;
        Version = version;
    }

    /// <inheritdoc cref="HeldBrush.Active"/>
    public bool Active { get; }

    /// <inheritdoc cref="HeldBrush.Dabbing"/>
    public bool Dabbing { get; }

    /// <inheritdoc cref="HeldBrush.Preset"/>
    public BrushPreset Preset { get; }

    /// <inheritdoc cref="HeldBrush.Lift"/>
    public int Lift { get; }

    /// <inheritdoc cref="HeldBrush.Aim"/>
    public ShaperToolClick? Aim { get; }

    /// <inheritdoc cref="HeldBrush.Grid"/>
    public ShaperGrid Grid { get; }

    /// <inheritdoc cref="HeldBrush.Version"/>
    public int Version { get; }

    internal IReadOnlyDictionary<string, string> Settings { get; }

    internal long Stroke { get; }

    /// <inheritdoc cref="HeldBrush.DabArgs"/>
    public ShaperArgs? DabArgs(ShaperToolClick click) =>
        Active ? BrushDabTool.DabArgs(Settings, click, Lift, click.Repeat ? Stroke : Stroke + 1) : null;

    internal HeldBrushState With(ShaperGrid grid, int version) =>
        new(Active, Dabbing, Preset, Settings, Lift, Aim, Stroke, grid, version);
}
