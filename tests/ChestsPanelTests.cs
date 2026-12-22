using Kiln;
using KilnShaper.Chests;
using KilnShaper.Client;
using KilnShaper.Panel;
using KilnShaper.Protocol;
using Xunit;

namespace KilnShaper.Tests;

public sealed class ChestsPanelTests
{
    [Fact]
    public void Staging_freezes_policy_and_world_point_and_does_not_write()
    {
        var session = new SessionFake();
        using var model = new ChestPanelModel(session, a => a());
        model.SetDraft(new() { Look = "box", Loot = "supplies", Tier = 12 });
        var staged = model.Stage("apply", new WorldPosition(1, 2, 3));
        model.SetDraft(new() { Look = "other", Loot = "other", Tier = 30 });
        Assert.NotNull(staged);
        Assert.Equal("chest", staged.Operation);
        Assert.Equal("supplies", staged.Parameters!["loot"]);
        Assert.Equal("1", staged.Parameters["x"]);
        Assert.Equal("12", staged.Parameters["tier"]);
        Assert.Empty(session.Requests);
    }

    [Fact]
    public void No_access_or_no_target_cannot_stage_or_request_pages()
    {
        var session = new SessionFake { Allowed = false };
        using var model = new ChestPanelModel(session, a => a());
        Assert.Null(model.Stage("place", new WorldPosition(1, 2, 3)));
        model.LoadPicker("items", 0, "key");
        Assert.Empty(session.Requests);
        session.Allowed = true;
        Assert.Null(model.Stage("apply", null));
        Assert.Null(model.Stage("edit", null));
    }

    [Fact]
    public void Out_of_order_search_replies_do_not_replace_newer_choices()
    {
        var session = new SessionFake();
        using var model = new ChestPanelModel(session, a => a());
        model.LoadPicker("items", 0, "wood");
        model.LoadPicker("items", 0, "key");
        session.Reply(2, "chest-catalog", ChestWire.Page([new ChestPickerRow("20", "Key", 20)], ShaperArgs.Empty, "Done").Data!);
        session.Reply(1, "chest-catalog", ChestWire.Page([new ChestPickerRow("30", "Wood", 30)], ShaperArgs.Empty, "Done").Data!);
        Assert.Equal("Key", Assert.Single(model.Picker("items").Rows).DisplayName);
    }

    [Fact]
    public void Editing_loads_all_policy_fields_and_clear_stages_only_the_chosen_server_chest()
    {
        var session = new SessionFake();
        using var model = new ChestPanelModel(session, a => a());
        model.Edit(42);
        session.Reply(1, "chest-get", new ChestDraft { Loot = "existing", Tier = 13, LockItem = 20,
            LockAmount = 2, LockMode = LootChestLockMode.Repeating }.ToArgs().Set("chest", 42).Set("name", "Chest"));
        Assert.Equal(13, model.Draft.Tier);
        var clear = model.Stage("clear", null);
        Assert.NotNull(clear);
        Assert.Equal("42", clear.Parameters!["chest"]);
        Assert.Equal("clear", clear.Parameters["action"]);
        Assert.Single(session.Requests);
    }

    /// <summary>ux-library: the saved chests' page says where a jump went or why it didn't, never that a list was read.</summary>
    [Fact]
    public void A_jump_says_what_came_of_it_and_a_list_does_not()
    {
        var session = new SessionFake();
        using var model = new ChestPanelModel(session, a => a());
        model.Refresh(0);
        session.Reply(1, "chest-list", ChestWire.Page(Array.Empty<ChestListRow>(), ShaperArgs.Empty, "Read").Data!);
        Assert.Equal("", model.Said);
        model.Jump(42);
        session.Reply(2, "chest-jump", ShaperArgs.Empty);
        Assert.NotEqual("", model.Said);
        Assert.Equal("", model.LoadNote("list"));
    }

    [Theory]
    [InlineData(0, ChestRefillUnit.Once, "Fills once and never refills.")]
    [InlineData(60, ChestRefillUnit.Minutes, "Refills every minute.")]
    [InlineData(45 * 60, ChestRefillUnit.Minutes, "Refills every 45 minutes.")]
    [InlineData(24 * 3600, ChestRefillUnit.Minutes, "Refills every 24 hours.")]
    [InlineData(26 * 3600, ChestRefillUnit.Hours, "Refills every 1 day 2 hours.")]
    [InlineData(30 * 86400, ChestRefillUnit.Hours, "Refills every 30 days.")]
    [InlineData(90, ChestRefillUnit.Minutes, "Refills every 1 minute 30 seconds.")]
    public void Refill_wait_is_shown_in_plain_units(int seconds, ChestRefillUnit unit, string text)
    {
        Assert.Equal(unit, ChestRefill.UnitOf(seconds));
        Assert.Equal(text, ChestRefill.Describe(seconds));
    }

    [Fact]
    public void Refill_steps_are_minutes_up_to_a_day_then_hours_up_to_thirty_days()
    {
        Assert.Equal((1, 1440), ChestRefill.Range(ChestRefillUnit.Minutes));
        Assert.Equal((1, 720), ChestRefill.Range(ChestRefillUnit.Hours));
        Assert.Equal(1, ChestRefill.AmountOf(60, ChestRefillUnit.Minutes));
        Assert.Equal(1440, ChestRefill.AmountOf(24 * 3600, ChestRefillUnit.Minutes));
        Assert.Equal(26, ChestRefill.AmountOf(26 * 3600, ChestRefillUnit.Hours));
        Assert.Equal(25 * 60, ChestRefill.Seconds(ChestRefillUnit.Minutes, 25));
        Assert.Equal(720 * 3600, ChestRefill.Seconds(ChestRefillUnit.Hours, 9999));
        Assert.Equal(0, ChestRefill.Seconds(ChestRefillUnit.Once, 5));
        // Switching from "once" starts at an hour, not at the slider's minimum.
        Assert.Equal(60, ChestRefill.AmountOf(0, ChestRefillUnit.Minutes));
        Assert.Equal(1, ChestRefill.AmountOf(0, ChestRefillUnit.Hours));
        // Every value the panel can make is one the server accepts.
        Assert.InRange(ChestRefill.Seconds(ChestRefillUnit.Hours, 720), 0, 2592000);
    }

    [Fact]
    public void The_tab_is_discovered_in_the_chests_slot()
    {
        var type = Assert.Single(KilnShaper.Operations.OperationRegistry.DiscoverTypes<IShaperPanelTab>(typeof(ChestPanelTab).Assembly),
            t => t == typeof(ChestPanelTab));
        var tab = KilnShaper.Operations.OperationRegistry.Create<IShaperPanelTab>(type, null)!;
        Assert.Equal(ShaperTabs.Chests, tab.Tab);
        Assert.Equal(70, tab.Order);
    }

    internal sealed class SessionFake : IShaperSession
    {
        public bool Allowed = true;
        public bool Connected => true;
        public ShaperGrant Grant => ShaperGrant.None with { CanUse = Allowed, Tabs = Allowed ? ShaperTabs.Chests : ShaperTabs.None };
        public ShaperSelectionState Selection => new(0, null, null, null, 0);
        public bool Temporary { get; set; }
        public List<(uint Id, string Op, ShaperArgs? Args)> Requests { get; } = [];
        public uint Send(string op, ShaperArgs? args = null, RequestFlags flags = RequestFlags.None, SelectionWire? selection = null, long seed = 0)
        {
            uint id = (uint)Requests.Count + 1;
            Requests.Add((id, op, args));
            return id;
        }
        public void Cancel(uint id) { }
#pragma warning disable CS0067
        public event Action<ShaperGrant>? GrantChanged;
        public event Action<ShaperSelectionState>? SelectionChanged;
        public event Action<ShaperProgress>? Progress;
        public event Action<ShaperRefusal>? Refusal;
        public event Action<ShaperPreview>? Preview;
#pragma warning restore CS0067
        public event Action<ShaperResult>? Result;
        public void Reply(uint id, string op, ShaperArgs args) => Result?.Invoke(new(id, op, true, 0, 0, "Done", args));
    }
}
