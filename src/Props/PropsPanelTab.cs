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
    private int page, turnAxis;
    private string turnStep = "15";
    private uint materialWorld;
    private readonly SearchPause typing = new();
    public ShaperTabs Tab => ShaperTabs.Props;
    public string Title => ShaperLocale.Get("props.panel.title");
    public int Order => ShaperPanelTabs.Order(Tab);
    public void Build(ShaperPanelContext context)
    {
        if (context.Container is not PanelTabContainer container) return;
        if (!context.Session.Connected || !context.Session.Grant.CanUse || !context.Session.Grant.Props || (context.Session.Grant.Tabs & ShaperTabs.Props) == 0)
        { PanelLayout.Note(container.Draw, ShaperLocale.Get("props.panel.no_access")); return; }
        var ui = container.Draw;
        var kit = container.Kit;
        bool compact = PanelChromeLayout.Compact(container.Area.Height, kit.Scale);
        var model = PropsClientModels.For(context.Session);
        model.SeenTab(); // prop-hands: the tab being shown counts as the Props tool being out (the hands-on keys work)
        var state = model.Snapshot;
        var tool = model.Tool;
        if (state.Fresh || typing.Take(Environment.TickCount64)) { typing.Clear(); model.Load(search, category); }
        var frameTool = tool;
        TabCardControls.Pages(ui, kit, "props.pages", TabCardControls.PropsPages, ref page);
        // The active action comes before the catalogue and details, not after several screens of controls.
        if (page is 0 or 1)
        {
            string? why = state.Target is null ? ShaperLocale.Get("props.panel.why.aim", ShaperLocale.Key("settings"))
                : model.Held is null && tool.Template is null ? ShaperLocale.Get("props.panel.why.prop") : null;
            if (PanelLayout.Button(ui, kit, (model.Held is null ? ShaperLocale.Get("props.panel.preview") : ShaperLocale.Get("props.panel.preview_spot")) + "##props.preview",
                UiButtonKind.Primary, disabled: why is not null))
            {
                if (model.Held is not null && state.Target is { } spot && model.HeldDraft(spot, false, context.Session.Temporary) is { } put) container.Preview(put);
                else Stage("prop-place", tool.Template);
            }
            if (!compact || page != 0 || model.Held is not null)
                PanelLayout.Note(ui, model.Held is { } held ? held.Copy ? ShaperLocale.Get("props.panel.copying", held.Name) : ShaperLocale.Get("props.panel.moving", held.Name)
                    : tool.Template is { } chosen ? ShaperLocale.Get("props.panel.selected", chosen.DisplayName) : ShaperLocale.Get("props.panel.selected_none"));
            if (!compact || why is not null) PanelLayout.Note(ui, why ?? ShaperLocale.Get("props.panel.how", ShaperLocale.Key("confirm"), ShaperLocale.Key("back")));
        }
        if (!compact || page != 0 || state.Choices.Length == 0) PanelLayout.Note(ui, state.Shown);
        var grid = TabCardControls.Grid(ui.Cursor.AvailWidth, kit.Scale, grow: Client.ShaperTextScale.Grow(kit));
        float nameSize = Client.ShaperTextScale.Sz(kit, 15);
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
                ui.SectionDivider(ShaperLocale.Get("props.panel.choose"));
                PanelLayout.Note(ui, ShaperLocale.Get("props.panel.kept_note"));
            }
            if (compact) ui.NextItemWidth(ui.Cursor.AvailWidth * .55f);
            if (ui.SearchField("##props.find", ref search, ShaperLocale.Get("props.panel.search"), options: compact ? default : new UiWidgetOptions { Width = -1 })) typing.Typed(Environment.TickCount64);
            if (compact) ui.SameLine(0, kit.U(8));
            int categoryIndex = Math.Max(0, Array.IndexOf(state.Categories, category));
            if (TabCardControls.Pages(ui, kit, "props.categories", state.Categories.Select(PropCatalogue.CategoryWord).ToArray(), ref categoryIndex))
            { category = state.Categories[categoryIndex]; typing.Clear(); model.Load(search, category); }
            float x = ui.Cursor.ScreenX, y = ui.Cursor.ScreenY;
            for (int i = 0; i < state.Choices.Length; i++)
            {
                var choice = state.Choices[i];
                float px = x + i % columns * (side + gap), py = y + i / columns * rowHeight;
                var (clicked, item) = Panel.FeelDraw.Slot(kit, "##props." + choice.Id.ToString("N"), px, py, px + side, py + side, choice.ItemId == 0 ? null : Ui.ItemImage(new(choice.ItemId)), tool.Template?.Id == choice.Id);
                if (choice.ItemId == 0) kit.IconOr("icons.genericIcons.build", px + side * .2f, py + side * .2f, side * .6f, Color.White);
                kit.Text(px, py + side + kit.U(2), kit.Fit(choice.DisplayName, GameTextStyle.UiControl, nameSize, side), GameTextStyle.UiControl, nameSize);
                if (item.Hovered) kit.Tip(px, py - kit.U(22), choice.DisplayName, container.Area.X + container.Area.Width);
                if (clicked)
                {
                    tool = tool with { Template = choice, Refund = false, Scale = 1 };
                    if (PropCatalogue.IsWall(choice.Name)) Stage("prop-place", choice);
                }
            }
            Grid(x, y, state.Choices.Length);
            if (PanelLayout.Button(ui, kit, ShaperLocale.Get("props.panel.previous") + "##props.previous", disabled: state.Offset == 0))
                model.Load(search, category, Math.Max(0, state.Offset - PropChoiceWire.PageSize));
            if (PanelLayout.Button(ui, kit, ShaperLocale.Get("props.panel.more") + "##props.more", disabled: state.Next < 0, beside: true)) model.Load(search, category, state.Next);
            if (PanelLayout.Button(ui, kit, ShaperLocale.Get("props.panel.refresh") + "##props.refresh", beside: true)) model.Load(search, category, state.Offset);
            PanelLayout.Note(ui, ShaperLocale.Get("props.panel.total", state.Total));
            if (compact) PanelLayout.Note(ui, ShaperLocale.Get("props.panel.kept_short", state.Shown));
            if (state.Choices.Length == 0) PanelLayout.Note(ui, state.Status == ShaperLocale.Get("props.panel.loading")
                ? ShaperLocale.Get("props.panel.pictures_loading") : ShaperLocale.Get("props.panel.no_match"));
        }
        if (page == 1)
        {
            ui.SectionDivider(model.Held is { } holding ? holding.Copy ? ShaperLocale.Get("props.tool.copying", holding.Name) : ShaperLocale.Get("props.tool.moving", holding.Name)
                : tool.Template?.DisplayName ?? ShaperLocale.Get("props.panel.placement"));
            if (!PropScales.IsNormal(tool.Scale))
            {
                PanelLayout.Note(ui, ShaperLocale.Get("props.panel.size", tool.Scale));
                if (model.Held is null && PanelLayout.Button(ui, kit, ShaperLocale.Get("props.panel.usual_size") + "##props.size.usual")) tool = tool with { Scale = 1 };
            }
            float distance = (float)tool.Distance, height = (float)tool.Height;
            Number(ui, kit, "Distance", ShaperLocale.Get("props.panel.distance"), ref distance, 2, 64, .5f);
            Number(ui, kit, "Up or down", ShaperLocale.Get("props.panel.height"), ref height, -64, 64, .5f);
            string[] snaps = [ShaperLocale.Get("props.panel.snap.air"), ShaperLocale.Get("props.panel.snap.grid"), ShaperLocale.Get("props.panel.snap.surface")];
            int snap = (int)tool.Snap;
            TabCardControls.Pages(ui, kit, "props.snap", snaps, ref snap);
            Rotation();
            bool alwaysWalls = tool.AlwaysShowWalls, freeHammer = tool.FreeHammer;
            ui.Toggle(ShaperLocale.Get("props.panel.show_walls") + "##props.walls", ref alwaysWalls);
            PanelLayout.Note(ui, ShaperLocale.Get("props.panel.walls_note"));
            ui.Toggle(ShaperLocale.Get("props.panel.free_hammer") + "##props.freeHammer", ref freeHammer);
            bool refund = tool.Refund;
            if (context.Session.Grant.Admin || context.Session.Grant.PropsRefund) ui.Toggle(ShaperLocale.Get("props.panel.refund") + "##props.refund", ref refund);
            else refund = false;
            tool = tool with
            {
                Distance = distance,
                Height = height,
                Snap = (PropSnap)snap,
                AlwaysShowWalls = alwaysWalls,
                FreeHammer = freeHammer,
                Refund = refund
            };
            Commit();
        }
        if (page == 2)
        {
            ui.SectionDivider(ShaperLocale.Get("props.panel.change_heading"));
            if (PanelLayout.Button(ui, kit, ShaperLocale.Get("props.panel.select_area") + "##props.select.area")) model.Send("props-select");
            if (PanelLayout.Button(ui, kit, ShaperLocale.Get("props.panel.select_aimed") + "##props.select.aim", beside: true))
            {
                if (Crosshair.Available && Crosshair.TryGet(out var hit) && hit.Position is { } p)
                    model.Send("props-select", new ShaperArgs().Set("aim", true).Set("x", p.X).Set("y", p.Y).Set("z", p.Z));
                else model.NothingAimed();
            }
            PanelLayout.Note(ui, ShaperLocale.Get("props.panel.selected_count", state.Selected));
            PanelLayout.Note(ui, state.Selected == 0 ? ShaperLocale.Get("props.panel.select_first") : ShaperLocale.Get("props.panel.affects_selected"));
            switch (PanelButtonRow.Draw(ui, kit,
            [
                new(ShaperLocale.Get("props.panel.preview_move") + "##props.move"), new(ShaperLocale.Get("props.panel.preview_turn") + "##props.turn"),
                new(ShaperLocale.Get("props.panel.preview_copy") + "##props.copy"),
            new(ShaperLocale.Get("props.panel.preview_removal") + "##props.delete", UiButtonKind.Destructive),
        ]))
            {
                case 0: Stage("prop-move"); break;
                case 1: Stage("prop-rotate"); break;
                case 2: Stage("prop-duplicate"); break;
                case 3: Stage("prop-delete"); break;
            }
            Hands();
            tool = model.Tool;
            frameTool = tool;
            Number(ui, kit, "Move east or west", ShaperLocale.Get("props.panel.move_x"), ref dx, -64, 64, .5f);
            Number(ui, kit, "Move up or down", ShaperLocale.Get("props.panel.move_y"), ref dy, -64, 64, .5f);
            Number(ui, kit, "Move north or south", ShaperLocale.Get("props.panel.move_z"), ref dz, -64, 64, .5f);
            Rotation();
        }
        if (page == 3)
        {
            ui.SectionDivider(ShaperLocale.Get("props.panel.hammer"));
            if (!materialsRequested || materialWorld != Kiln.Client.ClientWorldSession)
            { materialsRequested = true; materialWorld = Kiln.Client.ClientWorldSession; model.LoadMaterials(); }
            if (state.Materials.Length == 0 && ui.ActionButton(ShaperLocale.Get("props.panel.load_materials") + "##props.materials.load", UiButtonKind.Secondary)) model.LoadMaterials();
            if (ui.ActionButton(ShaperLocale.Get("props.panel.own_material") + "##props.materials.own", UiButtonKind.Secondary)) { tool = tool with { Material = 0 }; Commit(); }
            ui.SearchField("##props.material.find", ref materialSearch, ShaperLocale.Get("props.panel.search_materials"), options: new() { Width = -1 });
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
                ui.SectionDivider(held.Copy ? ShaperLocale.Get("props.panel.hands.copying") : ShaperLocale.Get("props.panel.hands.holding"));
                Named(held.Template.ItemId, held.Name);
                PanelLayout.Note(ui, held.Copy ? ShaperLocale.Get("props.panel.hands.copy_how", ShaperLocale.Key("confirm")) : ShaperLocale.Get("props.panel.hands.put_how", ShaperLocale.Key("confirm")));
                if (held.Copy)
                {
                    bool keep = tool.KeepCopying;
                    ui.Toggle(ShaperLocale.Get("props.panel.hands.keep_copying") + "##props.hands.keep", ref keep);
                    if (keep != tool.KeepCopying) model.Edit(t => t with { KeepCopying = keep });
                }
                if (PanelLayout.Button(ui, kit, (held.Copy ? ShaperLocale.Get("props.panel.hands.stop_copying", ShaperLocale.Key("back")) : ShaperLocale.Get("props.panel.hands.put_back", ShaperLocale.Key("back"))) + "##props.hands.back")) model.PutBack();
                return;
            }
            ui.SectionDivider(ShaperLocale.Get("props.panel.hands.aimed"));
            if (state.Look is not { } look)
            {
                PanelLayout.Note(ui, ShaperLocale.Get("props.panel.hands.aim_how", Key(PropHandKey.PickUp), Key(PropHandKey.Copy), Key(PropHandKey.PlaceMore)));
                return;
            }
            Named(look.Icon, look.Name);
            switch (PanelButtonRow.Draw(ui, kit,
            [
                new(ShaperLocale.Get("props.hints.pick_up_button") + Key(PropHandKey.PickUp) + "##props.hands.pick", Disabled: !look.CanMove),
                new(ShaperLocale.Get("props.hints.copy") + Key(PropHandKey.Copy) + "##props.hands.copy", Disabled: !look.CanCopy),
                new(ShaperLocale.Get("props.hints.place_more") + Key(PropHandKey.PlaceMore) + "##props.hands.more", Disabled: !look.CanPlace),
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
            float heldSize = Client.ShaperTextScale.Sz(kit, 18);
            kit.Text(nx + size + gap, ny + (size - kit.LineHeight(GameTextStyle.UiControl, heldSize)) / 2, kit.Fit(name, GameTextStyle.UiControl, heldSize, room), GameTextStyle.UiControl, heldSize);
            PanelLayout.Block(ui, kit, nx, ny, nx + size + gap + room, ny + size);
        }
        void Rotation()
        {
            var before = tool;
            string[] labels = [ShaperLocale.Get("props.panel.yaw"), ShaperLocale.Get("props.panel.pitch"), ShaperLocale.Get("props.panel.roll")];
            TabCardControls.Pages(ui, kit, "props.turn.axis",
                [ShaperLocale.Get("props.panel.axis_yaw"), ShaperLocale.Get("props.panel.axis_pitch"), ShaperLocale.Get("props.panel.axis_roll")], ref turnAxis);
            bool free = tool.FreeRotation;
            if (ui.Toggle(ShaperLocale.Get("props.panel.turn_freely") + "##props.free", ref free))
                tool = free ? tool with { FreeRotation = true } : PropTurn.Snap(tool);
            float angle = (float)PropTurn.Angle(tool, turnAxis);
            if (TabCardControls.Number(ui, kit, "props.turn." + turnAxis, labels[turnAxis], ref angle, -180, 180, free ? 1 : 15, "%.2f°"))
                tool = PropTurn.Set(tool, turnAxis, free ? PropTurn.Round(angle) : PropGeometry.SnapDegrees(angle));

            PanelLayout.Note(ui, ShaperLocale.Get("props.panel.turn_step"));
            ui.TextBox("##props.turn.step", ref turnStep, "15", 12,
                new() { Width = Math.Clamp(ui.Cursor.AvailWidth / kit.Scale - 2, 1, 140) });
            int preset = PanelButtonRow.Draw(ui, kit,
                [new("1°##props.step.1"), new("15°##props.step.15"), new("90°##props.step.90")]);
            if (preset >= 0) turnStep = preset switch { 0 => "1", 1 => "15", _ => "90" };
            bool valid = PropTurn.TryStep(turnStep, out double step);
            if (!valid) PanelLayout.Note(ui, ShaperLocale.Get("props.panel.turn_step_invalid"));
            int dir = PanelButtonRow.Draw(ui, kit,
            [
                new(ShaperLocale.Get("props.panel.ccw") + "##props.turn.ccw", Disabled: !valid),
                new(ShaperLocale.Get("props.panel.cw") + "##props.turn.cw", Disabled: !valid)
            ]);
            if (valid && dir >= 0) tool = PropTurn.By(tool, turnAxis, dir == 0 ? step : -step);
            if (tool != before) container.Drop();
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
                var (clicked, item) = Panel.FeelDraw.Slot(kit, "##props.material." + material.Material, px, py, px + side, py + side, material.Icon == 0 ? null : Ui.ItemImage(new(material.Icon)), tool.Material == material.Material);
                if (material.Icon == 0) kit.IconOr("icons.genericIcons.build", px + side * .2f, py + side * .2f, side * .6f, Color.White);
                kit.Text(px, py + side + kit.U(2), kit.Fit(material.DisplayName, GameTextStyle.UiControl, nameSize, side), GameTextStyle.UiControl, nameSize);
                if (clicked) { tool = tool with { Material = material.Material }; Commit(); }
            }
            Grid(mx, my, choices.Length);
        }
    }

    /// <summary>− slider +, the slider as wide as the region leaves (at most 300 units) so the + stays inside the card.</summary>
    private static void Number(UiDraw ui, UiKit kit, string id, string label, ref float value, float min, float max, float step)
    {
        TabCardControls.Number(ui, kit, "props." + id, label, ref value, min, max, step);
    }
}
