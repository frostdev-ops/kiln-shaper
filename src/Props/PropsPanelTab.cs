using System.Globalization;
using Kiln;
using KilnShaper.Panel;
using KilnShaper.Protocol;

namespace KilnShaper.Props;

/// <summary>Discovered by M1/M3. Only intent is edited here; world changes are frozen panel drafts sent to the server.</summary>
public sealed class PropsPanelTab : IShaperPanelTab
{
    private string search = "", category = "All", materialSearch = "";
    private float dx = .5f, dy, dz;
    private bool materialsRequested;
    private uint materialWorld;
    public ShaperTabs Tab => ShaperTabs.Props;
    public string Title => "Props";
    public int Order => ShaperPanelTabs.Order(Tab);
    public void Build(ShaperPanelContext context)
    {
        if (context.Container is not PanelTabContainer container) return;
        var ui = container.Draw;
        var kit = container.Kit;
        var model = PropsClientModels.For(context.Session);
        var state = model.Snapshot;
        var tool = model.Tool;
        if (state.Status == "Choose a prop from the pictures.") model.Load(search, category);
        ui.SectionDivider("Choose a prop");
        PanelLayout.Note(ui, "Props are kept in the world. They give nothing back when taken apart.");
        if (ui.SearchField("##props.find", ref search, "Search props")) model.Load(search, category);
        int categoryIndex = Math.Max(0, Array.IndexOf(state.Categories, category));
        if (ui.TabStrip("##props.categories", state.Categories, ref categoryIndex))
        { category = state.Categories[categoryIndex]; model.Load(search, category); }
        float x = ui.Cursor.ScreenX, y = ui.Cursor.ScreenY;
        float side = kit.U(70), gap = kit.U(8), rowHeight = kit.U(102);
        int columns = Math.Max(1, Math.Min(8, (int)(container.Area.Width / (side + gap))));
        for (int i = 0; i < state.Choices.Length; i++)
        {
            var choice = state.Choices[i];
            float px = x + i % columns * (side + gap), py = y + i / columns * rowHeight;
            var (clicked, item) = kit.Hit("##props." + choice.Id.ToString("N"), px, py, px + side, py + side);
            kit.ItemSlot(px, py, px + side, py + side, choice.ItemId == 0 ? null : Ui.ItemImage(new(choice.ItemId)), tool.Template?.Id == choice.Id, item);
            if (choice.ItemId == 0) kit.IconOr("icons.genericIcons.build", px + side * .2f, py + side * .2f, side * .6f, Color.White);
            kit.Text(px, py + side + kit.U(2), kit.Fit(choice.DisplayName, GameTextStyle.UiControl, 15, side), GameTextStyle.UiControl, 15);
            if (item.Hovered) kit.Tip(px, py - kit.U(22), choice.DisplayName, container.Area.X + container.Area.Width);
            if (clicked)
            {
                tool = tool with { Template = choice, Refund = false };
                if (PropCatalogue.IsWall(choice.Name)) Stage("prop-place", choice);
            }
        }
        Grid(x, y, state.Choices.Length);
        if (PanelLayout.Button(ui, kit, "Previous props##props.previous", disabled: state.Offset == 0))
            model.Load(search, category, Math.Max(0, state.Offset - PropChoiceWire.PageSize));
        if (PanelLayout.Button(ui, kit, "More props##props.more", disabled: state.Next < 0, beside: true)) model.Load(search, category, state.Next);
        if (PanelLayout.Button(ui, kit, "Refresh props##props.refresh", beside: true)) model.Load(search, category, state.Offset);
        PanelLayout.Note(ui, $"{state.Total} props · {state.Status}");
        ui.SectionDivider(tool.Template?.DisplayName ?? "Placement");
        float distance = (float)tool.Distance, height = (float)tool.Height;
        Number(ui, kit, "Distance", ref distance, 2, 64, .5f);
        Number(ui, kit, "Up or down", ref height, -64, 64, .5f);
        string[] snaps = ["In the air", "On the grid", "On a surface"];
        int snap = (int)tool.Snap;
        ui.TabStrip("##props.snap", snaps, ref snap);
        bool free = tool.FreeRotation;
        ui.Toggle("Turn freely", ref free);
        float yaw = (float)tool.Yaw, pitch = (float)tool.Pitch, roll = (float)tool.Roll;
        Number(ui, kit, "Turn left or right", ref yaw, -180, 180, free ? 1 : 15);
        Number(ui, kit, "Tilt forward or back", ref pitch, -180, 180, free ? 1 : 15);
        Number(ui, kit, "Tilt sideways", ref roll, -180, 180, free ? 1 : 15);
        bool alwaysWalls = tool.AlwaysShowWalls, freeHammer = tool.FreeHammer;
        ui.Toggle("Always show nearby invisible walls", ref alwaysWalls);
        PanelLayout.Note(ui, "Wall outlines are markers, not exact collision edges.");
        ui.Toggle("Place hammer pieces in the air", ref freeHammer);
        bool refund = tool.Refund;
        if (context.Session.Grant.Admin || context.Session.Grant.PropsRefund) ui.Toggle("Give its item back when taken apart", ref refund);
        else refund = false;
        tool = tool with { Distance = distance, Height = height, Snap = (PropSnap)snap, FreeRotation = free, Yaw = yaw, Pitch = pitch, Roll = roll,
            AlwaysShowWalls = alwaysWalls, FreeHammer = freeHammer, Refund = refund };
        model.Tool = tool;
        if (ui.ActionButton("Preview prop", options: new() { Disabled = tool.Template is null || state.Target is null })) Stage("prop-place", tool.Template);
        ui.SectionDivider("Change props already in the world");
        if (PanelLayout.Button(ui, kit, "Select props in area##props.select.area")) model.Send("props-select");
        if (PanelLayout.Button(ui, kit, "Select aimed prop##props.select.aim", beside: true))
        {
            if (Crosshair.Available && Crosshair.TryGet(out var hit) && hit.Position is { } p)
                model.Send("props-select", new ShaperArgs().Set("aim", true).Set("x", p.X).Set("y", p.Y).Set("z", p.Z));
        }
        PanelLayout.Note(ui, $"{state.Selected} props selected");
        Number(ui, kit, "Move east or west", ref dx, -64, 64, .5f);
        Number(ui, kit, "Move up or down", ref dy, -64, 64, .5f);
        Number(ui, kit, "Move north or south", ref dz, -64, 64, .5f);
        switch (PanelButtonRow.Draw(ui, kit,
        [
            new("Preview move##props.move"), new("Preview turn##props.turn"), new("Preview copy##props.copy"),
            new("Preview removal##props.delete", UiButtonKind.Destructive),
        ]))
        {
            case 0: Stage("prop-move"); break;
            case 1: Stage("prop-rotate"); break;
            case 2: Stage("prop-duplicate"); break;
            case 3: Stage("prop-delete"); break;
        }
        PanelLayout.Note(ui, state.Status);
        ui.SectionDivider("Hammer material");
        if (!materialsRequested || materialWorld != Kiln.Client.ClientWorldSession)
        { materialsRequested = true; materialWorld = Kiln.Client.ClientWorldSession; model.LoadMaterials(); }
        if (state.Materials.Length == 0 && ui.ActionButton("Load hammer materials", UiButtonKind.Secondary)) model.LoadMaterials();
        if (ui.ActionButton("Use the hammer's own material", UiButtonKind.Secondary)) model.Tool = tool = tool with { Material = 0 };
        ui.SearchField("##props.material.find", ref materialSearch, "Search hammer materials");
        DrawMaterials();

        // The picture grids' space, as an item: the tab never ends on a bare cursor move (ImGui's error box, panel-fix).
        void Grid(float gx, float gy, int count) =>
            PanelLayout.Block(ui, kit, gx, gy, gx + columns * (side + gap) - gap, gy + Math.Max(1, (count + columns - 1) / columns) * rowHeight - gap);

        void Stage(string op, PropTemplate? template = null)
        {
            var args = new Dictionary<string, string>(StringComparer.Ordinal);
            void Set(string key, double value) => args[key] = value.ToString("R", CultureInfo.InvariantCulture);
            Set("yaw", tool.Yaw); Set("pitch", tool.Pitch); Set("roll", tool.Roll); args["free"] = tool.FreeRotation ? "1" : "0";
            if (op == "prop-place")
            {
                if (template is null || state.Target is not { } p) return;
                args["template"] = template.Id.ToString("D"); Set("x", p.X); Set("y", p.Y); Set("z", p.Z);
            }
            else
            {
                Set("dx", dx); Set("dy", dy); Set("dz", dz);
                if (state.Selected > 0) args["picked"] = "1";
            }
            container.Preview(new PanelDraft(op, Temporary: context.Session.Temporary, Parameters: args, Refund: tool.Refund));
            tool = tool with { Refund = false }; model.Tool = tool;
        }
        void DrawMaterials()
        {
            var choices = state.Materials.Where(m => m.DisplayName.Contains(materialSearch.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
            float mx = ui.Cursor.ScreenX, my = ui.Cursor.ScreenY;
            for (int i = 0; i < choices.Length; i++)
            {
                var material = choices[i];
                float px = mx + i % columns * (side + gap), py = my + i / columns * rowHeight;
                var (clicked, item) = kit.Hit("##props.material." + material.Material, px, py, px + side, py + side);
                kit.ItemSlot(px, py, px + side, py + side, material.Icon == 0 ? null : Ui.ItemImage(new(material.Icon)), tool.Material == material.Material, item);
                if (material.Icon == 0) kit.IconOr("icons.genericIcons.build", px + side * .2f, py + side * .2f, side * .6f, Color.White);
                kit.Text(px, py + side + kit.U(2), kit.Fit(material.DisplayName, GameTextStyle.UiControl, 15, side), GameTextStyle.UiControl, 15);
                if (clicked) model.Tool = tool = tool with { Material = material.Material };
            }
            Grid(mx, my, choices.Length);
        }
    }

    /// <summary>− slider +, the slider as wide as the region leaves (at most 300 units) so the + stays inside the card.</summary>
    private static void Number(UiDraw ui, UiKit kit, string name, ref float value, float min, float max, float step)
    {
        const float chip = 40, spacing = 8;
        float room = ui.Cursor.AvailWidth / Math.Max(.01f, kit.Scale) - 2 * chip - 2 * spacing - 4;
        if (ui.ActionButton("−##props." + name, UiButtonKind.Secondary, new() { Width = chip, Compact = true })) value = Math.Clamp(value - step, min, max);
        ui.SameLine(0, kit.U(spacing));
        ui.ValueSlider(name + "##props.slider", ref value, min, max, step, "%.1f", new() { Width = Math.Clamp(room, 80, 300) });
        ui.SameLine(0, kit.U(spacing));
        if (ui.ActionButton("+##props." + name, UiButtonKind.Secondary, new() { Width = chip, Compact = true })) value = Math.Clamp(value + step, min, max);
    }
}
