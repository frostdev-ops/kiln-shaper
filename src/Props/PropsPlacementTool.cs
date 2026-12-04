using System.Globalization;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Panel;
using KilnShaper.Protocol;

namespace KilnShaper.Props;

/// <summary>In-world prop tool: click stages a frozen preview in M3's panel; Enter follows its existing apply path.</summary>
public sealed class PropsPlacementTool(PropsClientModel model, IShaperSession session, Func<PanelDraft, bool> stage) : IShaperTool
{
    public string Name => model.Tool.FreeHammer ? "Free hammer placement" : model.Tool.Template?.DisplayName ?? "Props";
    public string ClickHint => model.Tool.FreeHammer ? "Use the hammer as usual · Wheel: distance · Q + wheel: height" : "Left click: preview prop · Right click: select prop";
    public double RepeatPerSecond => 0;
    public void Primary(ShaperToolClick click)
    {
        var tool = model.Tool;
        if (click.Repeat || tool.Template is null || model.Snapshot.Target is not { } point) return;
        var args = new Dictionary<string, string>
        {
            ["template"] = tool.Template.Id.ToString("D"), ["free"] = tool.FreeRotation ? "1" : "0",
        };
        void Number(string key, double value) => args[key] = value.ToString("R", CultureInfo.InvariantCulture);
        Number("x", point.X); Number("y", point.Y); Number("z", point.Z);
        Number("yaw", tool.Yaw); Number("pitch", tool.Pitch); Number("roll", tool.Roll);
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
}
