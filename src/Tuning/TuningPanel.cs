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
    public string Message { get; private set; } = ShaperLocale.Get("tuning.choose_tier");
    public void Refresh(string selected)
    {
        int version;
        lock (gate) { if (disposed || !Allowed) return; tier = selected; values = null; pending = 0; Message = ShaperLocale.Get("tuning.loading"); version = ++generation; }
        post(() =>
        {
            lock (gate)
            {
                if (!disposed && Allowed && version == generation)
                {
                    pending = session.Send("tuning.get", new ShaperArgs().Set("tier", selected));
                    if (pending == 0) Message = ShaperLocale.Get("tuning.no_server");
                }
            }
        });
    }
    /// <param name="own">With a group's value: the group uses it from now on, instead of the server's.</param>
    public PanelDraft Draft(string field, string part, string value, bool own = false)
    {
        var args = new Dictionary<string, string> { ["field"] = field, ["part"] = part, ["value"] = value, ["confirm"] = "1" };
        if (own && part == "value") args["own"] = "1";
        lock (gate) args["tier"] = tier;
        return new("tuning", Parameters: new ReadOnlyDictionary<string, string>(args));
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
            else if (result.Op == "tuning" && result.Ok && (result.Data.GetBool("tuning.saved") || Saved(result.Text))) Refresh(tier);
        }
    }
    // Older servers have no tuning.saved marker: accept their translated or English "saved" answer as before.
    private static bool Saved(string text) =>
        text.StartsWith(ShaperLocale.Get("tuning.ops.saved"), StringComparison.Ordinal) ||
        text.StartsWith(ShaperLocale.In(ShaperLocale.English, "tuning.ops.saved"), StringComparison.Ordinal);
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
    public string Title => ShaperLocale.Get("tools.tuning.name");
    private int page;
    public int Order => 90;
    private IShaperSession? previousSession;
    private string field = "digRadius", loadedTier = "", loadedField = "", candidate = "1";
    private bool own;
    private ShaperArgs? loaded;
    // the group and setting whose own value went to a server that saves its switch separately (one from before this version)
    private (string Tier, string Field) half;
    private string selectedShape = "";
    private string[]? tierWords, fieldWords;
    private readonly CardTiles tiles = new();

    public void Build(ShaperPanelContext context)
    {
        if (context.Container is not PanelTabContainer frame) return;
        var ui = frame.Draw; var kit = frame.Kit; var model = TuningClientRuntime.Get(context.Session);
        if (!model.Allowed) { PanelLayout.Note(ui, ShaperLocale.Get("tuning.no_access")); return; }
        if (!ReferenceEquals(previousSession, context.Session)) { previousSession = context.Session; model.Refresh("server"); }
        using var look = CardRows.Begin(ui, kit);
        CardRows.Pages(ui, kit, "tuning.pages", TabCardControls.TuningPages, ref page);
        if (page == 1) { DrawShapes(ui, kit); return; }
        // whose, which, how much; the one button that saves it is in the foot
        int tier = CardRows.Choice(ui, kit, "tuning.tier", "", CardRows.Fill(ref tierWords, TuningFields.Tiers, TierName), IndexOf(TuningFields.Tiers, model.Tier));
        if (tier >= 0 && TuningFields.Tiers[tier] != model.Tier) { model.Refresh(TuningFields.Tiers[tier]); frame.Drop(); }
        int picked = CardRows.Choice(ui, kit, "tuning.field", "", CardRows.Fill(ref fieldWords, TuningFields.All, ShortLabel), IndexOf(TuningFields.All, field));
        if (picked >= 0 && field != TuningFields.All[picked]) { field = TuningFields.All[picked]; frame.Drop(); }
        CardRows.Heading(ui, kit, ShaperLocale.Get("tuning.heading", TierName(model.Tier), Label(field)));
        var values = model.Values;
        string preview = ShaperLocale.Get("tuning.preview_value") + "##tuning.value";
        frame.Foot.NoUndo();
        if (values is null)
        {
            frame.Foot.Press(preview, model.Message); // on their way, or why they aren't
            if (CardRows.Button(ui, kit, ShaperLocale.Get("panel.refresh") + "##tuning.refresh")) model.Refresh(model.Tier);
            return;
        }
        Adopt(values);
        bool group = model.Tier != "server";
        var before = (own, candidate);
        if (group)
        {
            CardRows.Switch(ui, kit, ShaperLocale.Get("tuning.own_value") + "##tuning.own", ref own);
            CardRows.Note(ui, kit, ShaperLocale.Get("tuning.own_value_off"));
        }
        // a group that follows the server has nothing to set here
        if (!group || own)
        {
            if (field is "mineAnyMaterial" or "buildInShroud")
            {
                bool on = On(candidate);
                if (CardRows.Switch(ui, kit, Label(field) + "##tuning.on", ref on)) candidate = on ? "1" : "0";
                if (!values.GetBool(field == "mineAnyMaterial" ? "mineAllowed" : "shroudAllowed")) CardRows.Note(ui, kit, ShaperLocale.Get("tuning.rule_off"));
            }
            else
            {
                float n = float.TryParse(candidate, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : 1;
                CardRows.Number(ui, kit, "tuning.value", Label(field), ref n, 1, 4, .25f, "×%.2f");
                n = Math.Clamp(MathF.Round(n * 4) / 4, 1, 4);
                candidate = n.ToString(CultureInfo.InvariantCulture);
                CardRows.Note(ui, kit, ShaperLocale.Get("tuning.limit", values.GetDouble("max", 4)));
            }
        }
        // a preview shows the value it was made with: Enter must never save that one once it is changed
        if (before != (own, candidate)) frame.Drop();
        if (CardRows.Button(ui, kit, ShaperLocale.Get("panel.refresh") + "##tuning.refresh")) model.Refresh(model.Tier);
        CardRows.Say(ui, kit, group ? ShaperLocale.Get("tuning.active_group", Active(values, field)) : ShaperLocale.Get("tuning.active_server", Active(values, field)));
        var (part, value) = Wish(values, field, group, own, candidate);
        frame.Foot.Say(ShaperLocale.Get("tuning.no_undo"));
        if (part == "override" && own && half == (model.Tier, field)) frame.Foot.Next(ShaperLocale.Get("tuning.half_saved"));
        if (frame.Foot.Press(preview))
        {
            half = group && own && part == "value" && !values.GetBool(field + ".override") ? (model.Tier, field) : default;
            frame.Preview(model.Draft(field, part, value, own: group && own));
        }
    }

    /// <summary>One wish, one save: a group's own value goes with its switch (the draft says <c>own=1</c>; a server from before
    /// this version keeps only the value, and the same button then saves the switch), and a group that follows the server
    /// saves only that.</summary>
    internal static (string Part, string Value) Wish(ShaperArgs values, string field, bool group, bool own, string candidate)
    {
        if (group && !own) return ("override", "0");
        bool switched = !group || values.GetBool(field + ".override");
        return !switched && Same(field, values.GetString(field, "1"), candidate) ? ("override", "1") : ("value", candidate);
    }

    private static bool On(string value) => value is "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase);
    private static bool Same(string field, string stored, string wished) => field is "mineAnyMaterial" or "buildInShroud" ? On(stored) == On(wished)
        : double.TryParse(stored, NumberStyles.Float, CultureInfo.InvariantCulture, out double a)
            && double.TryParse(wished, NumberStyles.Float, CultureInfo.InvariantCulture, out double b) && a == b;

    private static int IndexOf(IReadOnlyList<string> list, string value)
    {
        for (int i = 0; i < list.Count; i++) if (list[i] == value) return i;
        return 0;
    }

    /// <summary>A setting's active value for players: "On", "Off" or "×1.5".</summary>
    internal static string Active(ShaperArgs values, string field) => field is "mineAnyMaterial" or "buildInShroud"
        ? values.GetBool(field + ".effective") ? ShaperLocale.Get("tuning.on") : ShaperLocale.Get("tuning.off")
        : "×" + values.GetString(field + ".effective", "1");
    private void Adopt(ShaperArgs values)
    {
        if (ReferenceEquals(loaded, values) && loadedTier == values.GetString("tier") && loadedField == field) return;
        loaded = values; loadedTier = values.GetString("tier"); loadedField = field;
        candidate = values.GetString(field, "1");
        // half saved (an older server): the switch stays on here, and the button saves it next
        bool switched = values.GetBool(field + ".override");
        own = switched || half == (loadedTier, field);
        if (switched) half = default;
    }

    private void DrawShapes(UiDraw ui, UiKit kit)
    {
        CardRows.Note(ui, kit, ShaperLocale.Get("tuning.shapes.intro"));
        var shapes = WorldTables.GameShapes.Where(s => ScaledShapes.Definitions.Any(d => d.Of == s.Id)).ToArray();
        tiles.Begin(ui, kit);
        foreach (var shape in shapes)
            if (tiles.Tile("##shape." + shape.Id, shape.ItemId, shape.DisplayName, selectedShape == shape.Id)) selectedShape = shape.Id;
        tiles.End(ui);
        if (shapes.FirstOrDefault(s => s.Id == selectedShape) is { } selected)
            foreach (var d in ScaledShapes.Definitions.Where(d => d.Of == selected.Id))
                CardRows.Note(ui, kit, selected.WhyNotScale(d.Scale) is { } why ? $"×{d.Scale}: {why}" : ShaperLocale.Get("tuning.shapes.entry", selected.DisplayName, d.Scale), UiToken.Ink);
        if (!WorldTables.ScaledShapesAvailable) CardRows.Note(ui, kit, ShaperLocale.Get("tuning.shapes.unavailable"));
    }
    public static string Label(string f) => f switch
    {
        "digRadius" => ShaperLocale.Get("tuning.fields.dig_radius"),
        "rakeRadius" => ShaperLocale.Get("tuning.fields.rake_radius"),
        "overgrowthRadius" => ShaperLocale.Get("tuning.fields.overgrowth_radius"),
        "decayRadius" => ShaperLocale.Get("tuning.fields.decay_radius"),
        "mineAnyMaterial" => ShaperLocale.Get("tuning.fields.mine_any_material"),
        "buildInShroud" => ShaperLocale.Get("tuning.fields.build_in_shroud"),
        _ => f,
    };

    /// <summary>A setting's one word on its chip ("Pickaxe").</summary>
    private static string ShortLabel(string f) => f switch
    {
        "digRadius" => ShaperLocale.Get("tuning.fields_short.dig_radius"),
        "rakeRadius" => ShaperLocale.Get("tuning.fields_short.rake_radius"),
        "overgrowthRadius" => ShaperLocale.Get("tuning.fields_short.overgrowth_radius"),
        "decayRadius" => ShaperLocale.Get("tuning.fields_short.decay_radius"),
        "mineAnyMaterial" => ShaperLocale.Get("tuning.fields_short.mine_any_material"),
        "buildInShroud" => ShaperLocale.Get("tuning.fields_short.build_in_shroud"),
        _ => f,
    };

    /// <summary>A group's name on its chip ("Admin"); the tier word itself is what /sh tuning takes.</summary>
    private static string TierName(string tier) => ShaperLocale.Get("tuning.tiers." + tier); // text-keys: tuning.tiers.*

    /// <summary>A group's name inside a line ("admin").</summary>
    internal static string TierWord(string tier) => ShaperLocale.Get("tuning.tier_words." + tier); // text-keys: tuning.tier_words.*
}
