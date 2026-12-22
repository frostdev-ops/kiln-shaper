using System.Reflection;
using Kiln;

namespace KilnShaper.Panel;

/// <summary>Windows only Shaper places: Kiln's lock against a player's drag and resize (<c>UiWindowOptions.Movable</c> and
/// <c>Resizable</c>, since Kiln 0.2.0-dev.33.25, mod API 0.2.72). Shaper builds against 33.7 and runs on every Kiln since, so
/// the two options are looked up by name, once; on an older Kiln nothing is set and the window stays as it was there.</summary>
internal static class WindowLock
{
    private static readonly IReadOnlyList<PropertyInfo> options = Find(typeof(UiWindowOptions));

    /// <summary>The running Kiln can lock a window.</summary>
    internal static bool Available => options.Count > 0;

    /// <summary>The same options, locked where the running Kiln can.</summary>
    internal static UiWindowOptions Lock(UiWindowOptions window)
    {
        foreach (var option in options) option.SetValue(window, false);
        return window;
    }

    /// <summary>The lock's two options on <paramref name="type"/>, tried on a new instance; none unless both are there and take
    /// the value. Never throws.</summary>
    internal static IReadOnlyList<PropertyInfo> Find(Type type)
    {
        try
        {
            var found = new[] { "Movable", "Resizable" }.Select(name => type.GetProperty(name, typeof(bool))).OfType<PropertyInfo>().ToArray();
            if (found.Length != 2 || Activator.CreateInstance(type) is not { } probe) return [];
            foreach (var option in found) option.SetValue(probe, false);
            return found.All(option => option.GetValue(probe) is false) ? found : [];
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return []; }
    }
}
