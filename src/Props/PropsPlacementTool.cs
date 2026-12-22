using System.Globalization;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Panel;
using KilnShaper.Protocol;

namespace KilnShaper.Props;

/// <summary>In-world prop tool: click stages a frozen preview in M3's panel; Enter follows its existing apply path.
/// prop-hands: a held object (picked up or copied) is put down the same way: the click previews it at the aim point with the
/// tool's grid, snap, lift and turn, and Enter puts it down. <paramref name="keyName"/>: the key in use for a hands-on key
/// (null: unbound), for the hint row.</summary>
public sealed class PropsPlacementTool(PropsClientModel model, IShaperSession session, Func<PanelDraft, bool> stage,
    Func<PropHandKey, string?>? keyName = null) : IShaperTool
{
    private readonly Func<PropHandKey, string?> keyName = keyName ?? DefaultKey;

    /// <summary>The keys Shaper registers (Kiln's Keys page may change them).</summary>
    public static string DefaultKey(PropHandKey key) => key switch { PropHandKey.PickUp => "F", PropHandKey.Copy => "C", _ => "E" };

    public string Name => model.Held is { } held ? held.Copy ? ShaperLocale.Get("props.tool.copying", held.Name) : ShaperLocale.Get("props.tool.moving", held.Name)
        : model.Tool.FreeHammer ? ShaperLocale.Get("props.tool.free_hammer") : model.Tool.Template?.DisplayName ?? ShaperLocale.Get("props.tool.name");
    public string ClickHint => model.Held is not null ? ShaperLocale.Get("props.tool.click_held", ShaperLocale.Key("confirm"), ShaperLocale.Key("back"))
        : model.Tool.FreeHammer ? ShaperLocale.Get("props.tool.click_hammer", ShaperLocale.Key("height"), ShaperLocale.Key("direction_pair"), ShaperLocale.Key("direction_pair")) : ShaperLocale.Get("props.tool.click");
    public double RepeatPerSecond => 0;
    public void Primary(ShaperToolClick click)
    {
        var tool = model.Tool;
        var aimed = model.Snapshot.Target;
        // Plan View: this click's own spot, not the last tick's.
        if (PlanView.PlanViewClientFeature.TryPointed(session, out var pointed))
            aimed = pointed is { } on ? PropsClientRuntime.Pointed(tool, model.Snapshot.Origin, model.Snapshot.CellSize, on.Point, on.InAir) : null;
        if (click.Repeat || aimed is not { } point) return;
        if (model.Held is not null)
        {
            if (model.HeldDraft(point, (click.Mods & KeyMods.Shift) != 0, session.Temporary) is { } put) stage(put);
            return;
        }
        if (tool.Template is null) return;
        var args = new Dictionary<string, string>
        {
            ["template"] = tool.Template.Id.ToString("D"), ["free"] = tool.FreeRotation ? "1" : "0",
        };
        void Number(string key, double value) => args[key] = value.ToString("R", CultureInfo.InvariantCulture);
        Number("x", point.X); Number("y", point.Y); Number("z", point.Z);
        Number("yaw", tool.Yaw); Number("pitch", tool.Pitch); Number("roll", tool.Roll);
        if (!PropScales.IsNormal(tool.Scale)) Number("scale", tool.Scale);
        if (stage(new("prop-place", Temporary: session.Temporary, Parameters: args, Refund: tool.Refund)))
            model.Tool = tool with { Refund = false };
    }
    public bool Secondary(ShaperToolClick click)
    {
        var grid = model.Snapshot;
        var point = new WorldPosition(grid.Origin.X + (click.Cell.X + .5) * grid.CellSize,
            grid.Origin.Y + (click.Cell.Y + .5) * grid.CellSize, grid.Origin.Z + (click.Cell.Z + .5) * grid.CellSize);
        model.Send("props-select", new ShaperArgs().Set("aim", true).Set("x", point.X).Set("y", point.Y).Set("z", point.Z));
        return true;
    }
    public bool TryWheel(int steps, KeyMods mods, bool vertical)
    {
        if ((mods & KeyMods.Ctrl) != 0) return false;
        var tool = model.Tool;
        model.Tool = vertical ? tool with { Height = Math.Clamp(tool.Height + steps * .5, -64, 64) }
            : tool with { Distance = Math.Clamp(tool.Distance + steps * .5, 2, 64) };
        return true;
    }

    /// <summary>prop-hands: the hint row. Holding: where the click puts it. Aiming at an object: its name and the hands-on keys,
    /// or why it can't be picked up. Otherwise Shaper's usual "Place".</summary>
    public IReadOnlyList<ShaperHint>? Hints => Hint(model, keyName);

    /// <summary>The hint row for <paramref name="model"/>'s state (the tool's and the tab's; tests read it).</summary>
    public static IReadOnlyList<ShaperHint>? Hint(PropsClientModel model, Func<PropHandKey, string?>? keyName = null)
    {
        keyName ??= DefaultKey;
        if (model.Held is { } held)
        {
            var holding = new List<ShaperHint> { ShaperHint.Left(held.Copy ? ShaperLocale.Get("props.hints.copy_here", held.Name) : ShaperLocale.Get("props.hints.put_here", held.Name)) };
            if (held.Copy) holding.Add(ShaperHint.Left(ShaperLocale.Get("props.hints.keep_copying"), "Shift"));
            if (held.Staged && !ShaperShortcuts.Display["confirm"].IsNone)
                holding.Add(ShaperHint.Press(ShaperLocale.Key("confirm"), held.Copy ? ShaperLocale.Get("props.hints.place_it") : ShaperLocale.Get("props.hints.put_down")));
            return holding;
        }
        var hints = new List<ShaperHint>();
        if (model.Tool.Template is not null || model.Tool.FreeHammer) hints.Add(ShaperHint.Left(ShaperLocale.Get("props.hints.place")));
        if (model.Snapshot.Look is { } look)
        {
            string name = look.Name; // whole: the hint row gets smaller when it needs more room
            if (keyName(PropHandKey.PickUp) is { } pick)
                hints.Add(ShaperHint.Press(pick, look.CanMove ? ShaperLocale.Get("props.hints.pick_up", name)
                    : look.MoveBrief is { } why ? ShaperLocale.Get("props.hints.cant_pick_up_why", name, why) : ShaperLocale.Get("props.hints.cant_pick_up", name)));
            if (look.CanCopy && keyName(PropHandKey.Copy) is { } copy) hints.Add(ShaperHint.Press(copy, ShaperLocale.Get("props.hints.copy")));
            if (look.CanPlace && keyName(PropHandKey.PlaceMore) is { } more) hints.Add(ShaperHint.Press(more, ShaperLocale.Get("props.hints.place_more")));
        }
        return hints.Count == 0 ? null : hints;
    }
}
