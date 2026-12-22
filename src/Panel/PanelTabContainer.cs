using Kiln;

namespace KilnShaper.Panel;

/// <summary>The object in ShaperPanelContext.Container, valid only during IShaperPanelTab.Build on the render thread.
/// Draw and Kit are already inside the tab's scrolling child; Area is its content rectangle in screen pixels.
/// A tab draws with UiKit and stages edits through Preview; it never writes the client world. It may keep its own view
/// model, but must not retain this per-frame object or call UiDraw outside Build.</summary>
public sealed record PanelTabContainer(UiDraw Draw, UiKit Kit, UiRect Area, Func<PanelDraft, bool> Preview, Action Drop)
{
    /// <summary>The shared card navigation uses native game buttons: the same spacing, hover, keyboard/controller focus,
    /// selected and disabled states as the tab contents. Button rows wrap instead of squeezing their labels.</summary>
    internal static string? Navigation(UiDraw ui, UiKit kit, string? current, Protocol.ShaperGrant grant, bool vertical = false, bool compact = false)
    {
        var jobs = ShaperJobs.VisiblePills(grant).ToArray();
        if (compact && !vertical)
        {
            string[] labels = [ShaperLocale.Get("panel.world_tools_menu"), .. jobs.Select(j => j.Title)];
            int selected = Array.FindIndex(jobs, j => j.Id == current) + 1;
            ui.NextItemWidth(Math.Max(1, ui.Cursor.AvailWidth - 2));
            return ui.Combo("##card.world-tools", ref selected, labels) && selected > 0 ? jobs[selected - 1].Id : null;
        }
        var buttons = jobs.Select(j => new PanelButton(j.Title + "##nav." + j.Id, Selected: j.Id == current)).ToArray();
        if (!vertical)
        {
            using var small = CardRows.Begin(ui, kit); // one row on a small screen with big text too
            int picked = PanelButtonRow.Draw(ui, kit, buttons);
            return picked >= 0 ? jobs[picked].Id : null;
        }
        foreach (var j in jobs)
            if (PanelLayout.Button(ui, kit, j.Title + "##nav." + j.Id, selected: j.Id == current)) return j.Id;
        return null;
    }
}
