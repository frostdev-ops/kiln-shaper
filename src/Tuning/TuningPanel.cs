using System.Collections.ObjectModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Operations;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using KilnShaper.Server;

namespace KilnShaper.Tuning;

public sealed class TuningPanelModel : IDisposable
{
    private readonly object gate = new();
    private readonly IShaperSession session;
    private readonly Action<Action> post;
    private string tier = "server";
    private uint pending;
    private int generation;
    private bool disposed;
    private ShaperArgs? values;
    public TuningPanelModel(IShaperSession session, Action<Action>? post = null)
    {
        this.session = session; this.post = post ?? Kiln.Client.Post;
        session.Result += Result; session.GrantChanged += Grant; session.Refusal += Refusal;
    }
    public bool Allowed => session.Connected && session.Grant.CanUse && (session.Grant.Tabs & ShaperTabs.Tuning) != 0;
    public ShaperArgs? Values { get { lock (gate) return values; } }
    public string Tier { get { lock (gate) return tier; } }
    public string Message { get; private set; } = "Choose the server or a group.";
    public void Refresh(string selected)
    {
        int version;
        lock (gate) { if (disposed || !Allowed) return; tier = selected; values = null; pending = 0; Message = "Loading tool settings…"; version = ++generation; }
        post(() =>
        {
            lock (gate)
            {
                if (!disposed && Allowed && version == generation)
                {
                    pending = session.Send("tuning.get", new ShaperArgs().Set("tier", selected));
                    if (pending == 0) Message = "The server could not be reached. Refresh tool settings to try again.";
                }
            }
        });
    }
    public PanelDraft Draft(string field, string part, string value)
    {
        lock (gate)
            return new("tuning", Parameters: new ReadOnlyDictionary<string, string>(new Dictionary<string, string>
            { ["tier"] = tier, ["field"] = field, ["part"] = part, ["value"] = value, ["confirm"] = "1" }));
    }
    private void Result(ShaperResult result)
    {
        lock (gate)
        {
            if (disposed || !Allowed) return;
            if (result.Id == pending && pending != 0)
            {
                pending = 0; Message = result.Text;
                if (result.Ok && result.Data.GetString("tier") == tier) values = result.Data;
            }
            else if (result.Op == "tuning" && result.Ok && result.Text.StartsWith("Tool settings saved", StringComparison.Ordinal)) Refresh(tier);
        }
    }
    private void Refusal(ShaperRefusal refusal) { lock (gate) if (refusal.Id == pending) { pending = 0; Message = refusal.Text; } }
    private void Grant(ShaperGrant _)
    {
        string selected;
        lock (gate) { generation++; pending = 0; values = null; selected = tier; }
        if (Allowed) Refresh(selected);
    }
    public void Dispose()
    {
        lock (gate) { if (disposed) return; disposed = true; generation++; pending = 0; values = null; }
        session.Result -= Result; session.GrantChanged -= Grant; session.Refusal -= Refusal;
    }
}

public sealed class TuningClientRuntime : IShaperClientFeature
{
    private static readonly ConditionalWeakTable<IShaperSession, TuningPanelModel> models = new();
    private readonly IShaperSession session;
    public TuningClientRuntime(ModContext context, IShaperSession session, Func<bool> modeActive) { this.session = session; _ = Get(session); }
    public static TuningPanelModel Get(IShaperSession session) => models.GetValue(session, s => new(s));
    public void Dispose() { if (models.TryGetValue(session, out var m)) m.Dispose(); models.Remove(session); }
}

public sealed class TuningPanelTab : IShaperPanelTab
{
    public ShaperTabs Tab => ShaperTabs.Tuning;
    public string Title => "Tool tuning";
    private int page;
    public int Order => 90;
    private IShaperSession? previousSession;
    private string field = "digRadius", loadedTier = "", loadedField = "", candidate = "1";
    private bool own;
    private ShaperArgs? loaded;
    public void Build(ShaperPanelContext context)
    {
        if (context.Container is not PanelTabContainer frame) return;
        var ui = frame.Draw; var kit = frame.Kit; var model = TuningClientRuntime.Get(context.Session);
        bool compact = PanelChromeLayout.Compact(frame.Area.Height, kit.Scale);
        if (!model.Allowed) { PanelLayout.Note(ui, "Ask an admin for access to tool tuning."); return; }
        if (!ReferenceEquals(previousSession, context.Session)) { previousSession = context.Session; model.Refresh("server"); }
        TabCardControls.Pages(ui, kit, "tuning.pages", TabCardControls.TuningPages, ref page);
        if (page == 1)
        {
            PanelLayout.Note(ui, "Bigger pieces are separate entries in the building hammer. Pick a picture to see its sizes.");
            DrawShapes(ui);
            return;
        }
        var values = model.Values;
        bool group = model.Tier != "server";
        if (values is not null) Adopt(values);
        if (PanelLayout.Button(ui, kit, "Preview value##tuning.value", UiButtonKind.Primary, disabled: values is null))
            frame.Preview(model.Draft(field, "value", candidate));
        if (group && PanelLayout.Button(ui, kit, "Preview group switch##tuning.override", disabled: values is null, beside: true))
            frame.Preview(model.Draft(field, "override", own ? "1" : "0"));
        if (!compact) PanelLayout.Note(ui, model.Tier + " · " + Label(field));
        // Short chips replace eleven full-width list rows. At narrow widths these are single choice menus.
        int tierIndex = Math.Max(0, TuningFields.Tiers.ToList().IndexOf(model.Tier));
        string[] tiers = TuningFields.Tiers.Select(t => char.ToUpperInvariant(t[0]) + t[1..]).ToArray();
        bool changedTier;
        if (compact) { ui.NextItemWidth(kit.U(160)); changedTier = ui.Combo("##tuning.tier", ref tierIndex, tiers); }
        else changedTier = TabCardControls.Pages(ui, kit, "tuning.tier", tiers, ref tierIndex);
        if (changedTier) model.Refresh(TuningFields.Tiers[tierIndex]);
        int fieldIndex = Math.Max(0, TuningFields.All.ToList().IndexOf(field));
        string[] fields = ["Pickaxe", "Rake", "Overgrowth", "Decay", "Mining", "Shroud"];
        bool changedField;
        if (compact)
        {
            ui.SameLine(0, kit.U(8)); ui.NextItemWidth(kit.U(160));
            changedField = ui.Combo("##tuning.field", ref fieldIndex, fields);
        }
        else changedField = TabCardControls.Pages(ui, kit, "tuning.field", fields, ref fieldIndex);
        if (changedField) field = TuningFields.All[fieldIndex];
        if (PanelLayout.Button(ui, kit, "Refresh##tuning.refresh", beside: compact)) model.Refresh(model.Tier);
        values = model.Values;
        if (values is null) { PanelLayout.Note(ui, model.Message); return; }
        Adopt(values);
        group = model.Tier != "server";
        if (!compact) ui.SectionDivider(Label(field));
        if (!compact) PanelLayout.Note(ui, "Enter saves the preview; Esc drops it. Tool tuning has no undo.");
        if (group)
        {
            ui.Toggle("Use this group's own value", ref own);
            if (!compact) PanelLayout.Note(ui, "Save the group switch separately. Off uses the server value; the value below stays stored for later.");
        }
        if (field is "mineAnyMaterial" or "buildInShroud")
        {
            bool on = candidate.Equals("true", StringComparison.OrdinalIgnoreCase) || candidate == "1";
            if (ui.Toggle(Label(field), ref on)) candidate = on ? "1" : "0";
            if (!values.GetBool(field == "mineAnyMaterial" ? "mineAllowed" : "shroudAllowed"))
                PanelLayout.Note(ui, "Kiln's server rules have this switched off. Saving On here cannot override that rule.");
        }
        else
        {
            float n = float.TryParse(candidate, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : 1;
            TabCardControls.Number(ui, kit, "tuning.value", "Size multiplier", ref n, 1, 4, .25f, "×%.2f");
            n = Math.Clamp(MathF.Round(n * 4) / 4, 1, 4);
            candidate = n.ToString(CultureInfo.InvariantCulture);
            PanelLayout.Note(ui, $"Kiln's server limit is ×{values.GetDouble("max", 4):0.##}. Higher saved values are limited to that size.");
        }
        if (compact) PanelLayout.Note(ui, "Enter saves the preview; Esc drops it. Tool tuning has no undo.");
        PanelLayout.Note(ui, (group ? "This group's active value: " : "Server's active value: ") + values.GetString(field + ".effective"));
        PanelLayout.Note(ui, model.Message);
    }
    private void Adopt(ShaperArgs values)
    {
        if (ReferenceEquals(loaded, values) && loadedTier == values.GetString("tier") && loadedField == field) return;
        loaded = values; loadedTier = values.GetString("tier"); loadedField = field;
        candidate = values.GetString(field, "1"); own = values.GetBool(field + ".override");
    }

    private string selectedShape = "";
    private void DrawShapes(UiDraw ui)
    {
        var shapes = WorldTables.GameShapes.Where(s => ScaledShapes.Definitions.Any(d => d.Of == s.Id)).ToArray();
        int columns = Math.Max(1, (int)(ui.Cursor.AvailWidth / (100 * ui.Scale)));
        for (int i = 0; i < shapes.Length; i++)
        {
            var shape = shapes[i];
            if (i % columns != 0) ui.SameLine();
            if (ui.ItemSlotTile("##shape." + shape.Id, Ui.ItemImage(new ItemId(shape.ItemId)), options: new() { Selected = selectedShape == shape.Id })) selectedShape = shape.Id;
            ui.InfoTip(shape.DisplayName);
        }
        if (shapes.FirstOrDefault(s => s.Id == selectedShape) is { } selected)
            foreach (var d in ScaledShapes.Definitions.Where(d => d.Of == selected.Id))
                ui.TextWrapped(selected.WhyNotScale(d.Scale) is { } why ? $"×{d.Scale}: {why}" : $"{selected.DisplayName} ×{d.Scale} — choose this entry in the building hammer.");
        if (!WorldTables.ScaledShapesAvailable) ui.TextWrapped("Bigger hammer pieces are still loading or unavailable on this game version.");
    }
    public static string Label(string f) => f switch
    {
        "digRadius" => "Pickaxe size and damage",
        "rakeRadius" => "Rake strength",
        "overgrowthRadius" => "Overgrowth strength",
        "decayRadius" => "Decay strength",
        "mineAnyMaterial" => "Mine any material",
        "buildInShroud" => "Build in the shroud",
        _ => f,
    };
}
