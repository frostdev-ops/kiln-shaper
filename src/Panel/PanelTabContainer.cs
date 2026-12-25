using Kiln;

namespace KilnShaper.Panel;

/// <summary>The object in ShaperPanelContext.Container, valid only during IShaperPanelTab.Build on the render thread.
/// Draw and Kit are already inside the tab's scrolling child; Area is its content rectangle in screen pixels.
/// A tab draws with UiKit and stages edits through Preview; it never writes the client world. It may keep its own view
/// model, but must not retain this per-frame object or call UiDraw outside Build.</summary>
public sealed record PanelTabContainer(UiDraw Draw, UiKit Kit, UiRect Area, Func<PanelDraft, bool> Preview, Action Drop)
{
    /// <summary>The card's fixed foot: the page's main buttons go there, not into the body, where they could scroll out of view.</summary>
    internal PageFoot Foot { get; init; } = new();

    /// <summary>The switch for a change something protected stopped (Props).</summary>
    internal IAnywaySwitch? Anyway { get; init; }

    /// <summary>The change the card is about, whatever page is open: the one whose preview has the foot, up or on its way, else the
    /// refused one that <see cref="Anyway"/> is for. Null: none.</summary>
    internal PanelDraft? ShownChange { get; init; }

    /// <summary>One of Shaper's own line icons (<see cref="PanelArt"/>), for a tile or an entry the game has no picture for.</summary>
    internal Func<string, UiImage?> Glyph { get; init; } = static _ => null;

    /// <summary>The side of the world that is on the player's side (null: they look north), for left, right and away.</summary>
    internal Selections.ShaperFace? ToViewer { get; init; }

    /// <summary>The shared card navigation uses native game buttons: the same spacing, hover, keyboard/controller focus,
    /// selected and disabled states as the tab contents. Button rows wrap instead of squeezing their labels.</summary>
    internal static string? Navigation(UiDraw ui, UiKit kit, string? current, Protocol.ShaperGrant grant, bool compact = false)
    {
        var jobs = ShaperJobs.VisiblePills(grant).ToArray();
        if (compact)
        {
            string[] labels = [ShaperLocale.Get("tools.world_admin"), .. jobs.Select(j => j.Title)];
            int selected = Array.FindIndex(jobs, j => j.Id == current) + 1;
            ui.NextItemWidth(Math.Max(1, ui.Cursor.AvailWidth - 2));
            return ui.Combo("##card.world-tools", ref selected, labels) && selected > 0 ? jobs[selected - 1].Id : null;
        }
        var buttons = jobs.Select(j => new PanelButton(j.Title + "##nav." + j.Id, Selected: j.Id == current)).ToArray();
        using var small = CardRows.Begin(ui, kit); // one row on a small screen with big text too
        int picked = PanelButtonRow.Draw(ui, kit, buttons);
        return picked >= 0 ? jobs[picked].Id : null;
    }

    /// <summary>The same buttons under each other, all <paramref name="wide"/> units: the list beside the ring.</summary>
    internal static string? Column(UiDraw ui, string? current, ShaperJob[] jobs, float wide)
    {
        string? chosen = null;
        foreach (var j in jobs)
        {
            string label = j.Title + "##nav." + j.Id;
            bool clicked = ui.ActionButton(label, UiButtonKind.Secondary, new() { Selected = j.Id == current, Width = wide });
            FeelDraw.AfterButton(ui, label, clicked, j.Id == current, false);
            if (clicked) chosen = j.Id;
        }
        return chosen;
    }
}
