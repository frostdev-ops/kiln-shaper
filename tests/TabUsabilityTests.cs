using Kiln;
using KilnShaper.Chests;
using KilnShaper.Client;
using KilnShaper.Panel;
using KilnShaper.Props;
using KilnShaper.Protocol;
using KilnShaper.Tuning;
using KilnShaper.Zones;
using Xunit;

namespace KilnShaper.Tests;

public sealed class TabUsabilityTests
{
    [Fact]
    public void Tuning_says_loading_and_reports_a_failed_send_instead_of_an_empty_form()
    {
        var s = new Session();
        using var m = new TuningPanelModel(s, a => a());
        m.Refresh("server");
        Assert.Contains("Loading", m.Message);
        s.FailSend = true;
        m.Refresh("builder");
        Assert.Contains("could not be reached", m.Message);
    }

    [Fact]
    public void Props_report_a_failed_send_and_an_unsuccessful_result()
    {
        var s = new Session { FailSend = true };
        using var m = new PropsClientModel(s, a => a());
        m.Load();
        Assert.Contains("could not be reached", m.Snapshot.Status);
        s.FailSend = false;
        m.Load();
        s.Reply(1, "props-list", false, "Props are unavailable on this server.");
        Assert.Equal("Props are unavailable on this server.", m.Snapshot.Status);
    }

    [Fact]
    public void Chest_first_load_is_not_presented_as_an_empty_catalogue()
    {
        var s = new Session();
        using var m = new ChestPanelModel(s, a => a());
        m.Start();
        Assert.Contains("Loading", m.Message);
    }

    [Fact]
    public void Zone_first_load_and_failed_send_are_explained()
    {
        var s = new Session();
        var m = new ZonesViewModel();
        m.Refresh(s, 1000);
        Assert.Contains("Loading", m.Note);
        m.Clear(); s.FailSend = true;
        m.Refresh(s, 2000);
        Assert.Contains("could not be reached", m.Note);
    }

    [Fact]
    public void A_refused_water_status_question_explains_why_the_status_is_unknown()
    {
        var s = new PanelSessionTests.Session();
        using var p = new ShaperPanel(s);
        p.RefreshWaterStatus();
        s.Refuse(1, RefusalCode.RateLimited, "Slow down."); p.Tick();
        Assert.Contains("Slow down.", p.Message);
        Assert.Null(p.WaterAvailable);
        Assert.Null(p.WaterTileDenied); // no new policy gate: the server checks the edit
    }

    internal sealed class Session : IShaperSession
    {
        public bool FailSend;
        public bool Connected { get; set; } = true;
        public ShaperGrant Grant { get; set; } = new PanelSessionTests.Session().Grant;
        public ShaperSelectionState Selection { get; set; } = new PanelSessionTests.Session().Selection;
        public bool Temporary { get; set; }
        public List<(uint Id, string Op, ShaperArgs Args)> Sent { get; } = [];
        public uint Send(string op, ShaperArgs? args = null, RequestFlags flags = RequestFlags.None, SelectionWire? selection = null, long seed = 0)
        {
            if (FailSend) return 0;
            uint id = (uint)Sent.Count + 1; Sent.Add((id, op, args ?? new())); return id;
        }
        public void Cancel(uint id) { }
        public event Action<ShaperResult>? Result;
        public event Action<ShaperRefusal>? Refusal;
        public event Action<ShaperGrant>? GrantChanged;
        public void Reply(uint id, string op, bool ok, string text, ShaperArgs? data = null) => Result?.Invoke(new(id, op, ok, 0, 0, text, data ?? new()));
        public void Refuse(uint id, string text) => Refusal?.Invoke(new(id, "", RefusalCode.Busy, text));
        public void GrantChange() => GrantChanged?.Invoke(Grant);
#pragma warning disable CS0067
        public event Action<ShaperSelectionState>? SelectionChanged;
        public event Action<ShaperProgress>? Progress;
        public event Action<ShaperPreview>? Preview;
#pragma warning restore CS0067
    }
}
