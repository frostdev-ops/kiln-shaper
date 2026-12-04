using KilnShaper.Client;
using KilnShaper.Operations;
using KilnShaper.Protocol;

namespace KilnShaper.Panel;

/// <summary>One tab's content in the Shaper panel. The panel (M3) owns the window and the tab strip; a lane adds a tab by
/// writing a class that implements this (found at load like operations: no shared list to edit) or by calling
/// <see cref="ShaperPanelTabs.Register"/>. The tab shows only when the player's grant allows its <see cref="Tab"/>.</summary>
public interface IShaperPanelTab
{
    /// <summary>Which tab this is (the player's group must allow it).</summary>
    ShaperTabs Tab { get; }

    /// <summary>The tab's title in plain words ("Props").</summary>
    string Title { get; }

    /// <summary>Order in the tab strip (lower first; the SPEC's order is 10, 20, ... in <see cref="ShaperPanelTabs.Order"/>).</summary>
    int Order { get; }

    /// <summary>Fills the tab when the panel builds it. <paramref name="context"/> gives the session and the panel's own
    /// container (M3 decides what <see cref="ShaperPanelContext.Container"/> is).</summary>
    void Build(ShaperPanelContext context);
}

/// <summary>What a tab gets when the panel builds it.</summary>
/// <param name="Session">The link to the server (grant, selection, requests and answers).</param>
/// <param name="Container">The panel's container for this tab (M3's UiKit element).</param>
public sealed record ShaperPanelContext(IShaperSession Session, object? Container);

/// <summary>The panel's tabs. Client main thread.</summary>
public static class ShaperPanelTabs
{
    private static readonly List<IShaperPanelTab> tabs = [];

    /// <summary>Raised after a tab is added or replaced.</summary>
    public static event Action<IShaperPanelTab>? Added;

    /// <summary>The SPEC's tab order.</summary>
    public static int Order(ShaperTabs tab) => tab switch
    {
        ShaperTabs.Select => 10,
        ShaperTabs.Shape => 20,
        ShaperTabs.Brush => 30,
        ShaperTabs.Clipboard => 40,
        ShaperTabs.Schematics => 50,
        ShaperTabs.Props => 60,
        ShaperTabs.Chests => 70,
        ShaperTabs.Zones => 80,
        ShaperTabs.Tuning => 90,
        ShaperTabs.History => 100,
        ShaperTabs.Settings => 110,
        _ => 1000,
    };

    /// <summary>Every tab, in order.</summary>
    public static IReadOnlyList<IShaperPanelTab> All
    {
        get { lock (tabs) return tabs.OrderBy(t => t.Order).ThenBy(t => t.Title, StringComparer.Ordinal).ToArray(); }
    }

    /// <summary>The tabs <paramref name="grant"/> allows, in order.</summary>
    public static IReadOnlyList<IShaperPanelTab> For(ShaperGrant grant) =>
        grant.CanUse ? All.Where(t => (grant.Tabs & t.Tab) != 0).ToArray() : [];

    /// <summary>Adds a tab, replacing one of the same type.</summary>
    public static void Register(IShaperPanelTab tab)
    {
        ArgumentNullException.ThrowIfNull(tab);
        lock (tabs)
        {
            tabs.RemoveAll(t => t.GetType() == tab.GetType());
            tabs.Add(tab);
        }
        Added?.Invoke(tab);
    }

    /// <summary>Registers every concrete <see cref="IShaperPanelTab"/> class of this mod with a parameterless constructor
    /// (not marked <see cref="ShaperDiscoveryIgnoreAttribute"/>). Returns how many.</summary>
    public static int Discover(Action<Type, Exception>? failed = null)
    {
        int n = 0;
        foreach (var t in OperationRegistry.DiscoverTypes<IShaperPanelTab>(typeof(ShaperPanelTabs).Assembly))
        {
            try
            {
                if (OperationRegistry.Create<IShaperPanelTab>(t, null) is { } tab) { Register(tab); n++; }
            }
            catch (Exception e) when (e is System.Reflection.TargetInvocationException or MissingMethodException or InvalidOperationException)
            {
                failed?.Invoke(t, e is System.Reflection.TargetInvocationException { InnerException: { } inner } ? inner : e);
            }
        }
        return n;
    }

    /// <summary>Removes every tab (mod unload, tests).</summary>
    public static void Clear()
    {
        lock (tabs) tabs.Clear();
    }
}
