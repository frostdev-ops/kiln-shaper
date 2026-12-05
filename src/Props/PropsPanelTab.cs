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
    private int page;
    private uint materialWorld;
    public ShaperTabs Tab => ShaperTabs.Props;
    public string Title => "Props";
    public int Order => ShaperPanelTabs.Order(Tab);
    public void Build(ShaperPanelContext context)
    {
        if (context.Container is not PanelTabContainer container) return;
        if (!context.Session.Connected || !context.Session.Grant.CanUse || !context.Session.Grant.Props || (context.Session.Grant.Tabs & ShaperTabs.Props) == 0)
        { PanelLayout.Note(container.Draw, "Ask an admin for access to props."); return; }
        var ui = container.Draw;
        var kit = container.Kit;
        bool compact = PanelChromeLayout.Compact(container.Area.Height, kit.Scale);
        var model = PropsClientModels.For(context.Session);
        model.SeenTab(); // prop-hands: the tab being shown counts as the Props tool being out (the hands-on keys work)
        var state = model.Snapshot;
        var tool = model.Tool;
        if (state.Status == "Choose a prop from the pictures.") model.Load(search, category);
        var frameTool = tool;
        TabCardControls.Pages(ui, kit, "props.pages", TabCardControls.PropsPages, ref page);
        // The active action comes before the catalogue and details, not after several screens of controls.
        if (page is 0 or 1)
        {
            string? why = state.Target is null ? "Aim at a place in the world first. G returns to the world."
                : model.Held is null && tool.Template is null ? "Choose a prop from the pictures first." : null;
            if (PanelLayout.Button(ui, kit, model.Held is null ? "Preview prop##props.preview" : "Preview the spot##props.preview",
                UiButtonKind.Primary, disabled: why is not null))
            {
                if (model.Held is not null && state.Target is { } spot && model.HeldDraft(spot, false, context.Session.Temporary) is { } put) container.Preview(put);
                else Stage("prop-place", tool.Template);
            }
            if (!compact || page != 0 || model.Held is not null)
                PanelLayout.Note(ui, model.Held is { } held ? (held.Copy ? "Copying: " : "Moving: ") + held.Name
                    : "Selected: " + (tool.Template?.DisplayName ?? "no prop yet"));
            if (!compact || why is not null) PanelLayout.Note(ui, why ?? "Left click previews in the world; Enter places it. Esc drops the preview.");
        }
        if (!compact || page != 0 || state.Choices.Length == 0) PanelLayout.Note(ui, state.Status);
        var grid = TabCardControls.Grid(ui.Cursor.AvailWidth, kit.Scale);
        float side = grid.Side, gap = grid.Gap, rowHeight = grid.RowHeight;
        int columns = grid.Columns;
        if (page == 1) Hands();
        // Apply only this frame's edits; never overwrite a hands-on key's concurrent change.
        tool = model.Tool;
        frameTool = tool;
        if (page == 0)
        {
            if (!compact)
            {
                ui.SectionDivider("Choose a prop");
                PanelLayout.Note(ui, "Props are kept in the world. They give nothing back when taken apart.");
            }
            if (compact) ui.NextItemWidth(ui.Cursor.AvailWidth * .55f);
            if (ui.SearchField("##props.find", ref search, "Search props")) model.Load(search, category);
            if (compact) ui.SameLine(0, kit.U(8));
            int categoryIndex = Math.Max(0, Array.IndexOf(state.Categories, category));
            if (TabCardControls.Pages(ui, kit, "props.categories", state.Categories, ref categoryIndex))
            { category = state.Categories[categoryIndex]; model.Load(search, category); }
            float x = ui.Cursor.ScreenX, y = ui.Cursor.ScreenY;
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
                    tool = tool with { Template = choice, Refund = false, Scale = 1 };
                    if (PropCatalogue.IsWall(choice.Name)) Stage("prop-place", choice);
                }
            }
            Grid(x, y, state.Choices.Length);
            if (PanelLayout.Button(ui, kit, "Previous props##props.previous", disabled: state.Offset == 0))
                model.Load(search, category, Math.Max(0, state.Offset - PropChoiceWire.PageSize));
            if (PanelLayout.Button(ui, kit, "More props##props.more", disabled: state.Next < 0, beside: true)) model.Load(search, category, state.Next);
            if (PanelLayout.Button(ui, kit, "Refresh props##props.refresh", beside: true)) model.Load(search, category, state.Offset);
            PanelLayout.Note(ui, $"{state.Total} props");
            if (compact) PanelLayout.Note(ui, "Props stay in the world and give nothing back when taken apart. " + state.Status);
            if (state.Choices.Length == 0) PanelLayout.Note(ui, state.Status.StartsWith("Loading", StringComparison.Ordinal)
                ? "The prop pictures are loading…" : "No props match. Try another search, category, or Refresh props.");
        }
        if (page == 1)
        {
            ui.SectionDivider(model.Held is { } holding ? (holding.Copy ? "Copying " : "Moving ") + holding.Name : tool.Template?.DisplayName ?? "Placement");
            if (!PropScales.IsNormal(tool.Scale))
            {
                PanelLayout.Note(ui, string.Create(CultureInfo.InvariantCulture, $"Size: {tool.Scale:0.##} times the usual size (from the object it came from)."));
                if (model.Held is null && PanelLayout.Button(ui, kit, "Usual size##props.size.usual")) tool = tool with { Scale = 1 };
            }
            float distance = (float)tool.Distance, height = (float)tool.Height;
            Number(ui, kit, "Distance", ref distance, 2, 64, .5f);
            Number(ui, kit, "Up or down", ref height, -64, 64, .5f);
            string[] snaps = ["In the air", "On the grid", "On a surface"];
            int snap = (int)tool.Snap;
            TabCardControls.Pages(ui, kit, "props.snap", snaps, ref snap);
            bool free = tool.FreeRotation;
            ui.Toggle("Turn freely", ref free);
            float yaw = (float)tool.Yaw, pitch = (float)tool.Pitch, roll = (float)tool.Roll;
            Number(ui, kit, "Turn left or right", ref yaw, -180, 180, free ? 1 : 15);
            Number(ui, kit, "Tilt forward or back", ref pitch, -180, 180, free ? 1 : 15);
            Number(ui, kit, "Tilt sideways", ref roll, -180, 180, free ? 1 : 15);
            bool alwaysWalls = tool.AlwaysShowWalls, freeHammer = tool.FreeHammer;
            ui.Toggle("Always show wall outlines", ref alwaysWalls);
            PanelLayout.Note(ui, "Includes invisible walls outside Shaper mode. Outlines are markers, not exact collision edges.");
            ui.Toggle("Build in the air", ref freeHammer);
            bool refund = tool.Refund;
            if (context.Session.Grant.Admin || context.Session.Grant.PropsRefund) ui.Toggle("Return its item", ref refund);
            else refund = false;
            tool = tool with
            {
                Distance = distance,
                Height = height,
                Snap = (PropSnap)snap,
                FreeRotation = free,
                Yaw = yaw,
                Pitch = pitch,
                Roll = roll,
                AlwaysShowWalls = alwaysWalls,
                FreeHammer = freeHammer,
                Refund = refund
            };
            Commit();
        }
        if (page == 2)
        {
            ui.SectionDivider("Change props already in the world");
            if (PanelLayout.Button(ui, kit, "Select props in area##props.select.area")) model.Send("props-select");
            if (PanelLayout.Button(ui, kit, "Select aimed prop##props.select.aim", beside: true))
            {
                if (Crosshair.Available && Crosshair.TryGet(out var hit) && hit.Position is { } p)
                    model.Send("props-select", new ShaperArgs().Set("aim", true).Set("x", p.X).Set("y", p.Y).Set("z", p.Z));
            }
            PanelLayout.Note(ui, $"{state.Selected} props selected");
            PanelLayout.Note(ui, state.Selected == 0 ? "Select an object or mark an area first. The previews below can also use props in your marked area." : "The previews below affect the selected props.");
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
            Hands();
            Number(ui, kit, "Move east or west", ref dx, -64, 64, .5f);
            Number(ui, kit, "Move up or down", ref dy, -64, 64, .5f);
            Number(ui, kit, "Move north or south", ref dz, -64, 64, .5f);
        }
        if (page == 3)
        {
            ui.SectionDivider("Hammer material");
            if (!materialsRequested || materialWorld != Kiln.Client.ClientWorldSession)
            { materialsRequested = true; materialWorld = Kiln.Client.ClientWorldSession; model.LoadMaterials(); }
            if (state.Materials.Length == 0 && ui.ActionButton("Load hammer materials", UiButtonKind.Secondary)) model.LoadMaterials();
            if (ui.ActionButton("Use the hammer's own material", UiButtonKind.Secondary)) { tool = tool with { Material = 0 }; Commit(); }
            ui.SearchField("##props.material.find", ref materialSearch, "Search hammer materials");
            DrawMaterials();
        }

        Commit();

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
                if (!PropScales.IsNormal(tool.Scale)) Set("scale", tool.Scale);
            }
            else
            {
                Set("dx", dx); Set("dy", dy); Set("dz", dz);
                if (state.Selected > 0) args["picked"] = "1";
            }
            container.Preview(new PanelDraft(op, Temporary: context.Session.Temporary, Parameters: args, Refund: tool.Refund));
            tool = tool with { Refund = false }; Commit();
        }
        // prop-hands: the object in hand, or the one aimed at, with its name and the hands-on buttons (their keys beside them).
        void Hands()
        {
            string Key(PropHandKey key) => model.KeyName(key) is { } k ? " · " + k : "";
            if (model.Held is { } held)
            {
                ui.SectionDivider(held.Copy ? "Copying" : "In your hands");
                Named(held.Template.ItemId, held.Name);
                PanelLayout.Note(ui, held.Copy
                    ? "Aim where the copy goes and left click to see it there; Enter places it. Hold Shift on the click to keep copying."
                    : "Aim where it goes and left click to see it there; Enter puts it down. It stays where it is until then. The grid, surface snap, lift and turning below work as for a new prop.");
                if (held.Copy)
                {
                    bool keep = tool.KeepCopying;
                    ui.Toggle("Keep copying after each one", ref keep);
                    if (keep != tool.KeepCopying) model.Edit(t => t with { KeepCopying = keep });
                }
                if (PanelLayout.Button(ui, kit, (held.Copy ? "Stop copying" : "Put it back") + " · Esc##props.hands.back")) model.PutBack();
                return;
            }
            ui.SectionDivider("Object you aim at");
            if (state.Look is not { } look)
            {
                PanelLayout.Note(ui, $"Aim at an object to pick it up{Key(PropHandKey.PickUp)}, copy it{Key(PropHandKey.Copy)} or place more of it{Key(PropHandKey.PlaceMore)}.");
                return;
            }
            Named(look.Icon, look.Name);
            switch (PanelButtonRow.Draw(ui, kit,
            [
                new("Pick up" + Key(PropHandKey.PickUp) + "##props.hands.pick", Disabled: !look.CanMove),
                new("Copy" + Key(PropHandKey.Copy) + "##props.hands.copy", Disabled: !look.CanCopy),
                new("Place more" + Key(PropHandKey.PlaceMore) + "##props.hands.more", Disabled: !look.CanPlace),
            ]))
            {
                case 0: model.PickUp(copy: false); break;
                case 1: model.PickUp(copy: true); break;
                case 2: model.PlaceMore(); break;
            }
            if (look.Move is { } cantMove) PanelLayout.Note(ui, cantMove);
            if (look.Copy is { } cantCopy && cantCopy != look.Move) PanelLayout.Note(ui, cantCopy);
            if (look.Place is { } cantPlace && cantPlace != look.Move && cantPlace != look.Copy) PanelLayout.Note(ui, cantPlace);
        }
        void Named(uint icon, string name)
        {
            float nx = ui.Cursor.ScreenX, ny = ui.Cursor.ScreenY, size = kit.U(48);
            var (_, slot) = kit.Hit("##props.hands.icon", nx, ny, nx + size, ny + size);
            kit.ItemSlot(nx, ny, nx + size, ny + size, icon == 0 ? null : Ui.ItemImage(new(icon)), false, slot);
            if (icon == 0) kit.IconOr("icons.genericIcons.build", nx + size * .2f, ny + size * .2f, size * .6f, Color.White);
            float room = Math.Max(kit.U(40), container.Area.X + container.Area.Width - (nx + size + gap) - kit.U(8));
            kit.Text(nx + size + gap, ny + size / 2 - kit.U(10), kit.Fit(name, GameTextStyle.UiControl, 18, room), GameTextStyle.UiControl, 18);
            PanelLayout.Block(ui, kit, nx, ny, nx + size + gap + room, ny + size);
        }
        void Commit()
        {
            if (tool == frameTool) return;
            var (was, edited) = (frameTool, tool);
            model.Edit(now => PropsClientModel.Merge(now, was, edited));
            frameTool = tool;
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
                if (clicked) { tool = tool with { Material = material.Material }; Commit(); }
            }
            Grid(mx, my, choices.Length);
        }
    }

    /// <summary>− slider +, the slider as wide as the region leaves (at most 300 units) so the + stays inside the card.</summary>
    private static void Number(UiDraw ui, UiKit kit, string name, ref float value, float min, float max, float step)
    {
        TabCardControls.Number(ui, kit, "props." + name, name + (name.StartsWith("Turn", StringComparison.Ordinal) || name.StartsWith("Tilt", StringComparison.Ordinal) ? " (degrees)" : " (metres)"), ref value, min, max, step);
    }
}
