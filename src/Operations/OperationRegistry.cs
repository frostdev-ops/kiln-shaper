using System.Reflection;
using KilnShaper.Protocol;
using KilnShaper.Server;

namespace KilnShaper.Operations;

/// <summary>Every Shaper operation by id. The server fills it at load: the built-in ones, then every
/// <see cref="IShaperOperation"/> class in the mod (<see cref="Discover"/>; a lane adds a class, no shared list to edit),
/// then stubs for the SPEC's commands nobody has built yet. A later registration of the same id replaces the earlier
/// one, so a real operation always replaces its stub. Tick thread.</summary>
public sealed class OperationRegistry
{
    private readonly Dictionary<string, IShaperOperation> ops = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Raised after an operation is added or replaced (the commands list follows it).</summary>
    public event Action<IShaperOperation>? Added;

    /// <summary>Every operation, sorted by id.</summary>
    public IReadOnlyList<IShaperOperation> All => ops.Values.OrderBy(o => o.Id, StringComparer.Ordinal).ToArray();

    /// <summary>Adds <paramref name="op"/>, replacing an operation with the same id.</summary>
    /// <exception cref="ArgumentException">The id is not valid (<see cref="IsValidId"/>).</exception>
    public void Register(IShaperOperation op)
    {
        ArgumentNullException.ThrowIfNull(op);
        if (!IsValidId(op.Id)) throw new ArgumentException($"operation id '{op.Id}': lower-case letters, digits, dashes and dots, 1 to 40", nameof(op));
        ops[op.Id] = op;
        Added?.Invoke(op);
    }

    /// <summary>Adds a stub for <paramref name="id"/> unless something is registered under it already.</summary>
    public bool RegisterStub(string id, string displayName, ShaperTabs tab, string usage)
    {
        if (ops.ContainsKey(id)) return false;
        Register(new StubOperation(id, displayName, tab, usage));
        return true;
    }

    /// <summary>The operation with <paramref name="id"/>.</summary>
    public bool TryGet(string id, out IShaperOperation op)
    {
        op = null!;
        return !string.IsNullOrEmpty(id) && ops.TryGetValue(id, out op!);
    }

    /// <summary>Whether <paramref name="id"/> is only a stub.</summary>
    public bool IsStub(string id) => ops.TryGetValue(id, out var op) && op is StubOperation;

    /// <summary>Whether an id is valid: lower-case letters, digits, dashes and dots ("panel.catalog"), 1 to 40 characters,
    /// starting with a letter and not ending with a dot.</summary>
    public static bool IsValidId(string? id) =>
        !string.IsNullOrEmpty(id) && id.Length <= 40 && id[0] is >= 'a' and <= 'z' && id[^1] != '.' &&
        id.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '.');

    /// <summary>Registers every concrete <see cref="IShaperOperation"/> class of <paramref name="assembly"/> (default: this
    /// mod) with a public constructor taking nothing or a <see cref="ShaperServices"/>. Stubs and classes marked
    /// <see cref="ShaperDiscoveryIgnoreAttribute"/> are left out. Returns how many were added; types that fail to build
    /// are reported through <paramref name="failed"/>.</summary>
    public int Discover(ShaperServices services, Assembly? assembly = null, Action<Type, Exception>? failed = null)
    {
        int n = 0;
        foreach (var t in DiscoverTypes<IShaperOperation>(assembly ?? typeof(OperationRegistry).Assembly))
        {
            if (t == typeof(StubOperation)) continue;
            try
            {
                if (Create<IShaperOperation>(t, services) is { } op) { Register(op); n++; }
            }
            catch (Exception e) when (e is TargetInvocationException or ArgumentException or InvalidOperationException or MissingMethodException)
            {
                failed?.Invoke(t, e is TargetInvocationException { InnerException: { } inner } ? inner : e);
            }
        }
        return n;
    }

    /// <summary>The concrete public-or-internal classes of <paramref name="assembly"/> implementing
    /// <typeparamref name="T"/>, sorted by full name, without <see cref="ShaperDiscoveryIgnoreAttribute"/>.</summary>
    public static IEnumerable<Type> DiscoverTypes<T>(Assembly assembly) =>
        assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false, ContainsGenericParameters: false } && typeof(T).IsAssignableFrom(t) &&
                        t.GetCustomAttribute<ShaperDiscoveryIgnoreAttribute>() is null)
            .OrderBy(t => t.FullName, StringComparer.Ordinal);

    /// <summary>Builds <paramref name="t"/> with its <see cref="ShaperServices"/> constructor, else its parameterless one;
    /// null when it has neither.</summary>
    public static T? Create<T>(Type t, ShaperServices? services) where T : class
    {
        if (services is not null && t.GetConstructor([typeof(ShaperServices)]) is { } withServices)
            return (T)withServices.Invoke([services]);
        return t.GetConstructor(Type.EmptyTypes) is { } plain ? (T)plain.Invoke(null) : null;
    }
}

/// <summary>Keeps a class out of <see cref="OperationRegistry.Discover"/> and the panel-tab discovery (a test double, a
/// base class registered by hand).</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ShaperDiscoveryIgnoreAttribute : Attribute;

/// <summary>A command from the SPEC that no lane has built yet: it answers "isn't ready yet". Its lane registers the real
/// operation under the same id, which replaces it.</summary>
[ShaperDiscoveryIgnore]
public sealed class StubOperation(string id, string displayName, ShaperTabs tab, string usage) : IShaperOperation
{
    /// <inheritdoc/>
    public string Id { get; } = id;

    /// <inheritdoc/>
    public string DisplayName { get; } = displayName;

    /// <inheritdoc/>
    public ShaperTabs Tab { get; } = tab;

    /// <inheritdoc/>
    public OperationTraits Traits => OperationTraits.Free;

    /// <inheritdoc/>
    public string? PermissionNode => null;

    /// <inheritdoc/>
    public string Usage { get; } = usage;

    /// <inheritdoc/>
    public OperationFootprint Footprint(OperationContext context, out OperationOutcome? refusal)
    {
        refusal = OperationOutcome.Refused(RefusalCode.NotReady, ShaperLocale.In(context.Language, "errors.not_ready_later", OperationText.Name(this, context.Language)));
        return OperationFootprint.None;
    }

    /// <inheritdoc/>
    public Task<OperationOutcome> RunAsync(OperationContext context) =>
        Task.FromResult(OperationOutcome.Refused(RefusalCode.NotReady, ShaperLocale.In(context.Language, "errors.not_ready", OperationText.Name(this, context.Language))));
}

/// <summary>The SPEC §4 commands still to come (stubs until then). The fill, terrain and shape kernels are in src/Ops.</summary>
public static class ShaperStubs
{
    /// <summary>Id, name players see, tab, usage.</summary>
    public static IReadOnlyList<(string Id, string Name, ShaperTabs Tab, string Usage)> All { get; } =
    [
        // Empty in 0.2.0: brush (M1b), zone (M7) and chest (M6) are real operations now.
    ];

    /// <summary>Registers a stub for each one nobody registered.</summary>
    public static int RegisterMissing(OperationRegistry registry)
    {
        int n = 0;
        foreach (var (id, name, tab, usage) in All)
            if (registry.RegisterStub(id, name, tab, usage)) n++;
        return n;
    }
}
