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
        lock (gate) { if (disposed || !Allowed) return; tier = selected; values = null; pending = 0; version = ++generation; }
        post(() =>
        {
            lock (gate)
            {
                if (!disposed && Allowed && version == generation) pending = session.Send("tuning.get", new ShaperArgs().Set("tier", selected));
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
    public string Title => "Tuning";
    public int Order => 90;
    private IShaperSession? previousSession;
    private string field = "digRadius", loadedTier = "", loadedField = "", candidate = "1";
    private bool own;
    private ShaperArgs? loaded;
    public void Build(ShaperPanelContext context)
    {
        if (context.Container is not PanelTabContainer frame) return;
        var ui = frame.Draw; var model = TuningClientRuntime.Get(context.Session);
        if (!model.Allowed) { ui.TextWrapped("Ask an admin for access to tool settings."); return; }
        if (!ReferenceEquals(previousSession, context.Session)) { previousSession = context.Session; model.Refresh("server"); }
        ui.TextWrapped("Change tool sizes for everyone, or give a group its own values. Kiln's server rules still apply.");
        foreach (string tier in TuningFields.Tiers)
        {
            if (ui.Selectable(char.ToUpperInvariant(tier[0]) + tier[1..] + "##tuning-tier", model.Tier == tier)) model.Refresh(tier);
        }
        if (ui.Button("Refresh tool settings")) model.Refresh(model.Tier);
        ui.TextWrapped(model.Message);
        var values = model.Values;
        if (values is not null)
        {
            ui.Text($"Largest tool size allowed: ×{values.GetDouble("max", 4):0.##}");
            if (!values.GetBool("mineAllowed")) ui.TextWrapped("Mining any material is off in the server's Kiln rules.");
            if (!values.GetBool("shroudAllowed")) ui.TextWrapped("Building in the shroud is off in the server's Kiln rules.");
            foreach (string f in TuningFields.All)
                if (ui.Selectable(Label(f), field == f)) field = f;
            if (!ReferenceEquals(loaded, values) || loadedTier != model.Tier || loadedField != field)
            { loaded = values; loadedTier = model.Tier; loadedField = field; candidate = values.GetString(field, "1"); own = values.GetBool(field + ".override"); }
            bool group = model.Tier != "server";
            if (group)
            {
                ui.Checkbox("Use this group's own value", ref own);
                ui.TextDisabled("Off uses the server value. Change the value and this switch separately.");
                if (ui.Button("Preview group switch")) frame.Preview(model.Draft(field, "override", own ? "1" : "0"));
            }
            if (field is "mineAnyMaterial" or "buildInShroud")
            {
                bool on = candidate.Equals("true", StringComparison.OrdinalIgnoreCase) || candidate == "1";
                if (ui.Checkbox(Label(field), ref on)) candidate = on ? "1" : "0";
            }
            else
            {
                float n = float.TryParse(candidate, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : 1;
                ui.NextItemWidth(-(ui.MeasureText(Label(field)).Width + 14 * ui.Scale)); // its label stays inside the card
                ui.Slider(Label(field), ref n, 1, 4);
                if (ui.SmallButton("−##tuning")) n = Math.Max(1, n - .25f);
                ui.SameLine(); if (ui.SmallButton("+##tuning")) n = Math.Min(4, n + .25f);
                n = Math.Clamp(MathF.Round(n * 4) / 4, 1, 4); // the slider moves freely; keep the 0.25 steps the settings use
                candidate = n.ToString(CultureInfo.InvariantCulture);
            }
            ui.TextDisabled("Group value: " + values.GetString(field + ".effective"));
            if (ui.Button("Preview value")) frame.Preview(model.Draft(field, "value", candidate));
            ui.TextWrapped("Enter applies the preview. Esc drops it. Tool settings have no undo.");
        }
        ui.Separator("Bigger hammer pieces");
        ui.TextWrapped("These pieces are separate entries in the building hammer. Choose a picture to see its sizes.");
        DrawShapes(ui);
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
        "digRadius" => "Pickaxe size and damage", "rakeRadius" => "Rake strength", "overgrowthRadius" => "Overgrowth strength",
        "decayRadius" => "Decay strength", "mineAnyMaterial" => "Mine any material", "buildInShroud" => "Build in the shroud", _ => f,
    };
}
