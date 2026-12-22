using System.Runtime.CompilerServices;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using KilnShaper.Selections;

namespace KilnShaper.Tests;

/// <summary>What the client does with <see cref="HandState"/> on each tick, for tests that have a panel or a tool but no client.</summary>
internal static class Hands
{
    private static readonly ConditionalWeakTable<ShaperPanel, HandReader> readers = new();

    /// <summary>One tick: reads what the panel (or a feature's <paramref name="tool"/>) holds and tells the panel.</summary>
    public static HandState Hold(this ShaperPanel panel, IShaperTool? tool = null, ShaperTarget? aim = null)
    {
        if (!readers.TryGetValue(panel, out var reader)) readers.Add(panel, reader = new(new PanelSessionTests.Session()));
        var hand = reader.Read(panel.ArmedTool ?? tool, panel.AreaInHand, panel.PreviewInHand, aim, 12, false, null, AreaForm.Box, ShortcutMap.Default);
        panel.InHand(hand);
        return hand;
    }

    /// <summary>The hint row for these parts.</summary>
    public static ShaperHintRow Row(ShaperSelectionState selection, bool connected, double? airMetres, IShaperTool? tool, EscapeStep esc,
        bool picking = false, bool pickerHeld = false, bool cardOpen = false, ShortcutMap? keys = null, AreaForm area = AreaForm.Box,
        HandTool? areaTool = null, HandPreview preview = default, ShaperFace? side = null, ShaperTarget? aim = null) =>
        ShaperHud.ModeRow(Read(selection, airMetres, tool, keys, area, areaTool, preview, side, aim), selection, connected, esc, picking, pickerHeld, cardOpen, area);

    /// <summary>What is in the hand for these parts.</summary>
    public static HandState Read(ShaperSelectionState selection, double? airMetres, IShaperTool? tool, ShortcutMap? keys = null, AreaForm area = AreaForm.Box,
        HandTool? areaTool = null, HandPreview preview = default, ShaperFace? side = null, ShaperTarget? aim = null) =>
        new HandReader(new PanelSessionTests.Session()).Read(tool, areaTool, preview,
            aim ?? (airMetres is null ? null : new ShaperTarget(default, true, null, ShaperTargetKind.Air)), airMetres ?? 0,
            selection.Selection is not null, side, area, keys ?? ShortcutMap.Default);
}
