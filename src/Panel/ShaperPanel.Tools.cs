using System.Globalization;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Ops;
using KilnShaper.Protocol;
using KilnShaper.Selections;

namespace KilnShaper.Panel;

public sealed partial class ShaperPanel
{
    private IShaperTool? armedTool;
    private readonly HashSet<BrushDabGate> pendingBrushDabs = [];
    private bool toolRequested; // a refused material can be corrected; Esc explicitly clears this intent
    private ShaperTabs armedTab;
    public bool HasPreview => State.Phase is PreviewPhase.Loading or PreviewPhase.Ready;
    public IShaperTool? ArmedTool => armedTool;
    public void Disarm() { lock (gate) { armedTool = null; toolRequested = false; armedTab = ShaperTabs.None; } }
    public bool ArmTool(PanelDraft draft, string? name = null, double repeatsPerSecond = 0)
    {
        lock (gate)
        {
            if (disposed || !session.Connected || !session.Grant.CanUse) return false;
            session.PutOtherToolsAway();
            // An external draft (//brush) owns its settings. An old card must not describe it or rebuild it as a shape.
            job = null;
            debounce.Cancel();
            return Arm(draft, name, repeatsPerSecond, close: true);
        }
    }
    /// <summary>Arms a tool for the world. Brushes are the direct dab tool (they shape while held, no Enter); everything else
    /// previews on the first click and applies on the second or on Enter. <paramref name="close"/> hands the world back.</summary>
    private bool Arm(PanelDraft draft, string? name, double repeatsPerSecond, bool close)
    {
        lock (gate)
        {
            if (disposed || !session.Connected || !session.Grant.CanUse) return false;
            armedTab = VariantOf(job)?.Tab ?? (draft.Operation == "brush" ? ShaperTabs.Brush : ShaperTabs.None);
            if (armedTab != ShaperTabs.None && (session.Grant.Tabs & armedTab) == 0) { Disarm(); return false; }
            toolRequested = true;
            // Water only fills a marked area (Fill): an aimed tool or brush never takes it, nor keeps an older material.
            if (draft.Parameters?.GetValueOrDefault(ShaperToolIds.Material) == "water") { armedTool = null; Message = WaterOnlyFill; return false; }
            Drop();
            var snapshot = Snapshot(draft);
            armedTool = draft.Operation == "brush"
                ? PanelBrushTools.Create(session, snapshot, name, Clock, DabRefused, dabs => pendingBrushDabs.Add(dabs))
                : new PanelTool(this, snapshot, name ?? PlainOperation(draft.Operation), repeatsPerSecond);
            if (close) Close();
            Message = draft.Operation == "brush" ? ShaperLocale.Get("panel.messages.brush_armed")
                : ShaperLocale.Get("panel.messages.tool_armed");
            return true;
        }
    }
    /// <summary>R or M turned or mirrored the clipboard on the server (<see cref="IShaperPanel.ClipboardTurned"/>): a paste
    /// preview on screen was built from the old clipboard, and Enter would place that frozen plan unturned. The armed Paste
    /// tool (a blueprint placed from Blueprints, or Paste) previews again at its spot; a staged Ctrl+V paste is staged again.</summary>
    public bool ClipboardTurned()
    {
        lock (gate)
        {
            if (disposed || Job.Active || State.Phase is not (PreviewPhase.Loading or PreviewPhase.Ready) || State.Draft is not { Operation: "paste" } draft)
                return false;
            if (armedTool is PanelTool tool && tool.Restage()) return true;
            return StageAt(draft, frozenSelection);
        }
    }
    /// <summary>Tells the player something with the panel closed (the game's toast).</summary>
    internal Action<string>? Say { get; set; }
    private uint brushSetUpId;
    /// <summary>s3-brush: Start shaping arms Shaper mode's brush as before, and sets the player's Shaper Brush up the way
    /// <c>//brush</c> does (one is given when the bag has none); the server's answer says so.</summary>
    private void StartShaping(PanelDraft draft, string name)
    {
        if (!Arm(draft, name, 0, close: true)) return;
        lock (gate) brushSetUpId = session.Send("brush", Ops.BrushPreset.PanelSetUp(draft.Parameters));
    }
    private bool ReadBrushSetUp(uint id, string text)
    {
        if (id != brushSetUpId || brushSetUpId == 0) return false;
        brushSetUpId = 0;
        Message = text;
        Say?.Invoke(text);
        return true;
    }
    /// <summary>A dab the server turned down for a reason the player should hear (not Busy): show it.</summary>
    private void DabRefused(ShaperRefusal r) => incoming.Enqueue(() => Message = r.Text);
    private static PanelDraft Snapshot(PanelDraft draft) => draft.Parameters is null ? draft : draft with
    { Parameters = new System.Collections.ObjectModel.ReadOnlyDictionary<string, string>(new Dictionary<string, string>(draft.Parameters)) };
    private sealed class PanelTool(ShaperPanel panel, PanelDraft original, string name, double repeats) : IShaperTool
    {
        private PanelDraft draft = original;
        private CellPos? last;
        private uint previewId;
        private int offsetY;
        public string Name => name;
        public string Summary => draft.Operation == "paste" ? Name
            : draft.Operation == "clearcube" ? ShaperLocale.Get("panel.strip.clearcube", Name, ClearSize(draft.Parameters))
            : ShaperLocale.Get("panel.strip.size", Name, draft.Parameters?.GetValueOrDefault("radius") ?? "4") +
            (draft.Operation is "cyl" or "masonry" or "cone" or "pyramid" or "arch" or "ellipsoid" ? ShaperLocale.Get("panel.strip.height", draft.Parameters?.GetValueOrDefault("height") ?? "8") : "");
        public string ClickHint => ShaperLocale.Get("panel.strip.click_hint");
        public double RepeatPerSecond => Math.Clamp(repeats, 0, 60);
        public void Primary(ShaperToolClick click)
        {
            lock (panel.gate)
            {
                if (panel.disposed || panel.Job.Active) return;
                CellPos at;
                try { at = new(click.Cell.X, checked(click.Cell.Y + offsetY), click.Cell.Z); }
                catch (OverflowException) { return; }
                bool ownPreview = previewId != 0 && panel.State.PreviewId == previewId;
                if (ownPreview && last == at && panel.State.Phase == PreviewPhase.Loading) return;
                if (ownPreview && last == at && panel.State.Phase == PreviewPhase.Ready) { panel.Apply(); return; }
                StageCell(at);
            }
        }
        /// <summary>This tool's own preview is on screen (waiting or ready), at <see cref="last"/>.</summary>
        private bool OwnPreviewShown => last is not null && previewId != 0 && panel.State.PreviewId == previewId &&
            panel.State.Phase is PreviewPhase.Loading or PreviewPhase.Ready;
        /// <summary>The clipboard was turned or mirrored: this tool's paste preview is built again at the same spot, and stays
        /// this tool's (a click there still applies it). False when it has no paste preview showing.</summary>
        internal bool Restage()
        {
            lock (panel.gate)
            {
                if (panel.disposed || panel.Job.Active || draft.Operation != "paste" || !OwnPreviewShown) return false;
                return StageCell(last!.Value);
            }
        }
        /// <summary>Previews the tool at <paramref name="at"/> (the height offset already in it).</summary>
        private bool StageCell(CellPos at)
        {
            var parameters = draft.Parameters is null ? new Dictionary<string, string>() : new(draft.Parameters);
            parameters["center"] = parameters["at"] = ShaperArgs.FormatCell(at);
            SelectionWire? footprint = null;
            if (draft.Operation == "brush" || ShapeChoices.All.Any(s => s.Id == draft.Operation))
            {
                int radius = Math.Clamp(Radius(parameters), 1, BrushPreset.MaxSize);
                int height = int.TryParse(parameters.GetValueOrDefault("height", "8"), out int h) ? Math.Clamp(h, 1, KernelArgs.NoMax) : 8;
                bool column = draft.Operation is "cyl" or "masonry" or "cone" or "pyramid" or "arch";
                try
                {
                    footprint = new(SelectionShape.Cuboid, new CellBox(checked(at.X - radius), checked(at.Y - (column ? 0 : radius)), checked(at.Z - radius),
                        checked(2 * radius + 1), column ? height : checked(2 * radius + 1), checked(2 * radius + 1)), 1, []);
                }
                catch (OverflowException) { return false; }
            }
            else if (draft.Operation == "clearcube")
            {
                int size = ClearSize(parameters);
                bool centered = parameters.GetValueOrDefault("anchor") is "center" or "centre";
                try { footprint = new(SelectionShape.Cuboid, Ops.ClearCubeOperation.CubeBox(at, size, size, centered), 1, []); }
                catch (OverflowException) { return false; }
            }
            if (!panel.StageAt(draft with { Parameters = parameters }, footprint)) return false;
            last = at; previewId = panel.State.PreviewId;
            return true;
        }
        public bool Secondary(ShaperToolClick click) { panel.Drop(); last = null; return true; }
        private static int ClearSize(IReadOnlyDictionary<string, string>? parameters) =>
            int.TryParse(parameters?.GetValueOrDefault(ShaperToolIds.Size), NumberStyles.Integer, CultureInfo.InvariantCulture, out int s)
                ? Math.Clamp(s, Ops.ClearCubeOperation.MinSize, Ops.ClearCubeOperation.MaxSize)
                : Ops.ClearCubeOperation.DefaultSize;

        // A typed brush size may be fractional (2.5); the server reaches ceil(radius) cells, so the marker and wheel do too.
        private static int Radius(IReadOnlyDictionary<string, string> parameters) =>
            double.TryParse(parameters.GetValueOrDefault("radius", "4"), NumberStyles.Float, CultureInfo.InvariantCulture, out double r) &&
            double.IsFinite(r) ? (int)Math.Clamp(Math.Ceiling(r), 0, BrushPreset.MaxSize) : 4;
        public bool TryWheel(int steps, KeyMods mods, bool vertical)
        {
            lock (panel.gate)
            {
                if (vertical)
                {
                    // Q+wheel: a preview on screen moves up or down with the height at once (a placed blueprint follows the
                    // wheel as a paste does); with none, the next click lands higher or lower.
                    int before = offsetY;
                    offsetY = PanelNumbers.Step(offsetY, steps, -256, 256);
                    if (offsetY == before) return true;
                    if (OwnPreviewShown && !panel.Job.Active)
                    {
                        var at = last!.Value;
                        try { if (StageCell(new(at.X, checked(at.Y + (offsetY - before)), at.Z))) return true; }
                        catch (OverflowException) { }
                    }
                    panel.Drop(); last = null; return true;
                }
                if (draft.Operation == "brush" && (mods & KeyMods.Alt) != 0)
                {
                    var brushParameters = draft.Parameters is null ? new Dictionary<string, string>() : new(draft.Parameters);
                    double value = double.TryParse(brushParameters.GetValueOrDefault("strength", "1"), NumberStyles.Float,
                        CultureInfo.InvariantCulture, out double parsed) && double.IsFinite(parsed) ? parsed : 1;
                    int nextStrength = PanelNumbers.Step((int)Math.Round(value * 100), steps * 5, 1, 100);
                    brushParameters["strength"] = (nextStrength / 100d).ToString("R", CultureInfo.InvariantCulture);
                    draft = draft with { Parameters = brushParameters };
                    panel.strength = nextStrength; panel.Drop(); last = null;
                    return true;
                }
                if ((mods & KeyMods.Shift) == 0) return false;
                var parameters = draft.Parameters is null ? new Dictionary<string, string>() : new(draft.Parameters);
                if (draft.Operation == "clearcube")
                {
                    int nextSize = PanelNumbers.Step(ClearSize(parameters), steps * 2, Ops.ClearCubeOperation.MinSize, Ops.ClearCubeOperation.MaxSize);
                    parameters[ShaperToolIds.Size] = nextSize.ToString(CultureInfo.InvariantCulture);
                    draft = draft with { Parameters = parameters };
                    panel.clearSize = nextSize; panel.Drop(); last = null;
                    return true;
                }
                int current = Radius(parameters);
                int next = PanelNumbers.Step(current, steps, 1, draft.Operation == "brush" ? 64 : 128);
                parameters["radius"] = parameters["size"] = next.ToString(CultureInfo.InvariantCulture);
                draft = draft with { Parameters = parameters };
                panel.radius = next; panel.Drop(); last = null;
                return true;
            }
        }
    }
}
