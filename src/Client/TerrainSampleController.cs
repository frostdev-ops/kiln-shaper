using Kiln;
using KilnShaper.Ops;
using KilnShaper.Protocol;
using KilnShaper.Tools;

namespace KilnShaper.Client;

/// <summary>Client-side state machine for the rebindable terrain eyedropper: enforces read-only hold/release semantics
/// (holding the action never dabs paint, spends resources or creates history, and must be released before the next paint
/// gesture), supports cancellation and drops stale delayed server responses after cancel, supersede, tool change, mode
/// exit or manual selection changes.</summary>
internal sealed class TerrainSampleController
{
    private const int MaxIgnoredIds = 64;

    private readonly IShaperSession session;
    private readonly Func<ShaperTarget?> readTarget;
    private readonly Func<bool> canSampleInMode;
    private readonly Func<bool> canSampleInHeldBrush;
    private readonly Func<string?> readContextToken;
    private readonly Func<TerrainSampleMatch, bool, TerrainSampleOutcome> applySample;
    private readonly Action stopActivePaint;
    private readonly Action<string?> say;
    private readonly Action<string> refuse;
    private readonly Func<long> clock;
    private readonly Func<ItemId, string?> itemName;

    private readonly Queue<uint> ignoredOrder = [];
    private readonly HashSet<uint> ignoredIds = [];

    private uint pendingId;
    private bool pendingForHeldBrush;
    private string? pendingContextToken;
    private bool holding;

    public TerrainSampleController(
        IShaperSession session,
        Func<ShaperTarget?> readTarget,
        Func<bool> canSampleInMode,
        Func<bool> canSampleInHeldBrush,
        Func<string?> readContextToken,
        Func<TerrainSampleMatch, bool, TerrainSampleOutcome> applySample,
        Action stopActivePaint,
        Action<string?> say,
        TerrainSampleSlot? slot = null,
        Func<long>? clock = null,
        Func<ItemId, string?>? itemName = null,
        Action<string>? refuse = null)
    {
        this.itemName = itemName ?? Panel.ShaperPanel.GameItemName;
        this.session = session;
        this.readTarget = readTarget;
        this.canSampleInMode = canSampleInMode;
        this.canSampleInHeldBrush = canSampleInHeldBrush;
        this.readContextToken = readContextToken;
        this.applySample = applySample;
        this.stopActivePaint = stopActivePaint;
        this.say = say;
        this.refuse = refuse ?? say;
        Slot = slot ?? new TerrainSampleSlot();
        this.clock = clock ?? (() => Environment.TickCount64);
    }

    /// <summary>HUD swatch/name banner slot for the most recent sampled material.</summary>
    public TerrainSampleSlot Slot { get; }

    /// <summary>Whether the eyedropper action is currently held down (blocks paint until released).</summary>
    public bool Holding => holding;

    /// <summary>Whether a sample request is awaiting a server reply.</summary>
    public bool Pending => pendingId != 0;

    /// <summary>The active pending request id (0 when idle).</summary>
    internal uint PendingId => pendingId;

    /// <summary>Whether paint clicks and held paint repeats must be suppressed right now.</summary>
    public bool BlocksPaint => holding;

    /// <summary>The sample action was pressed. Ignores held repeats, immediately stops any running paint hold, and starts
    /// one read-only sample request.</summary>
    public void KeyDown(bool forHeldBrush, bool repeat = false)
    {
        if (repeat || holding) return;
        if (!(forHeldBrush ? canSampleInHeldBrush() : canSampleInMode())) return;
        holding = true;
        stopActivePaint();
        StartSample(forHeldBrush);
    }

    /// <summary>The sample action was released. Paint gestures may begin on the next press.</summary>
    public void KeyUp() => holding = false;

    /// <summary>Clears the held-key latch without touching pending requests (for synthetic focus/input ends).</summary>
    public void ReleaseHold() => holding = false;

    /// <summary>Invalidates any in-flight sample whose mode, permissions, tool or panel material/mix context has drifted,
    /// preventing stale Esc hints and ABA stale-reply races.</summary>
    public void CheckContext()
    {
        if (pendingId != 0 && !IsContextStillValid(pendingForHeldBrush, pendingContextToken))
            Invalidate();
    }

    /// <summary>Cancels any in-flight sample request and records its id so a delayed reply is dropped silently.</summary>
    public bool Cancel(bool showToast = false)
    {
        if (pendingId == 0) return false;
        uint id = pendingId;
        pendingId = 0;
        pendingContextToken = null;
        RememberIgnored(id);
        session.Cancel(id);
        if (showToast) say(TerrainSampleText.EscapeDone());
        return true;
    }

    /// <summary>Invalidates any in-flight sample because the tool, mode, hand or connection changed.</summary>
    public void Invalidate(bool clearHold = false, bool clearBanner = false)
    {
        if (pendingId != 0)
        {
            uint id = pendingId;
            pendingId = 0;
            pendingContextToken = null;
            RememberIgnored(id);
            session.Cancel(id);
        }
        if (clearHold) holding = false;
        if (clearBanner) Slot.Clear();
    }

    private void StartSample(bool forHeldBrush)
    {
        // A newer sample press supersedes an older in-flight sample so only the latest spot can apply.
        if (pendingId != 0)
        {
            uint old = pendingId;
            pendingId = 0;
            pendingContextToken = null;
            RememberIgnored(old);
            session.Cancel(old);
        }

        if (!session.Connected)
        {
            refuse(ShaperLocale.Get("toasts.not_on_server"));
            return;
        }
        if (!session.Grant.CanUse)
        {
            refuse(session.Grant.Text);
            return;
        }
        if ((session.Grant.Tabs & ShaperTabs.Brush) == 0)
        {
            refuse(TerrainSampleText.NoPermission());
            return;
        }

        var target = readTarget();
        if (target is null || !target.IsAvailable)
        {
            refuse(string.IsNullOrWhiteSpace(target?.UnavailableReason) ? TerrainSampleText.NoHit() : target!.UnavailableReason);
            return;
        }
        if (target.HitEntity)
        {
            refuse(TerrainSampleText.NotTerrain());
            return;
        }

        var args = new ShaperArgs();
        if (target.Ray is { } ray)
        {
            args.Set(BrushAim.RayKey, BrushAim.FormatRay(ray.Origin, ray.Direction));
            if ((ray.Solid ?? target.SolidCell) is { } solid) args.Set("at", solid);
        }
        else if (!target.InAir)
        {
            args.Set("at", target.SolidCell ?? target.Cell);
        }
        else
        {
            refuse(TerrainSampleText.NoHit());
            return;
        }

        uint id = session.Send(BrushSampleKeys.OperationId, args);
        if (id == 0)
        {
            refuse(ShaperLocale.Get("toasts.no_server"));
            return;
        }
        pendingId = id;
        pendingForHeldBrush = forHeldBrush;
        pendingContextToken = readContextToken();
    }

    /// <summary>Processes a server result if it belongs to a current or canceled sample request. Returns true when consumed.</summary>
    public bool HandleResult(ShaperResult r)
    {
        if (ignoredIds.Remove(r.Id)) return true;
        if (pendingId == 0 || r.Id != pendingId) return false;

        bool forHeldBrush = pendingForHeldBrush;
        string? sentToken = pendingContextToken;
        pendingId = 0;
        pendingContextToken = null;

        if (!IsContextStillValid(forHeldBrush, sentToken)) return true;

        if (!r.Ok)
        {
            refuse(r.Text);
            return true;
        }

        int rawMaterial = r.Data.GetInt(BrushSampleKeys.Material, 0);
        if (rawMaterial is <= 0 or > 255)
        {
            refuse(TerrainSampleText.InvalidMaterial((byte)Math.Clamp(rawMaterial, 0, 255)));
            return true;
        }
        byte material = (byte)rawMaterial;
        string name = r.Data.GetString(BrushSampleKeys.Name);
        if (string.IsNullOrWhiteSpace(name)) name = KernelArgs.MaterialName(material);
        string category = r.Data.GetString(BrushSampleKeys.Category);
        if (string.IsNullOrWhiteSpace(category)) category = material < 128 ? "Ground" : "Blocks";
        long rawIcon = r.Data.GetLong(BrushSampleKeys.Icon, 0);
        var icon = rawIcon > 0 && rawIcon <= uint.MaxValue ? new ItemId((uint)rawIcon) : default;
        // A ground no item names keeps its plain name, also from an older server ("Cell 16"). Else this player's own name
        // for it, as in the material picker: a server knows the English names only.
        if (GroundNames.NoName(material, name)) (name, icon) = (GroundNames.Get(material), default);
        else if (!icon.IsNone && itemName(icon) is { } own && !string.IsNullOrWhiteSpace(own)) name = own;
        CellPos cell = r.Data.Get(BrushSampleKeys.Cell) is { } cellText && ShaperArgs.TryParseCell(cellText, out var parsed) ? parsed : default;

        var outcome = applySample(new TerrainSampleMatch(material, name, category, icon, cell), forHeldBrush);
        if (outcome.Notice is { } notice)
        {
            Slot.Show(notice, clock());
            say(notice.FeedbackText);
        }
        else if (!string.IsNullOrWhiteSpace(outcome.Error))
        {
            refuse(outcome.Error);
        }
        return true;
    }

    /// <summary>Processes a server refusal if it belongs to a current or canceled sample request. Returns true when consumed.</summary>
    public bool HandleRefusal(ShaperRefusal r)
    {
        if (ignoredIds.Remove(r.Id)) return true;
        if (pendingId == 0 || r.Id != pendingId) return false;

        bool forHeldBrush = pendingForHeldBrush;
        string? sentToken = pendingContextToken;
        pendingId = 0;
        pendingContextToken = null;

        if (!IsContextStillValid(forHeldBrush, sentToken)) return true;
        refuse(r.Text);
        return true;
    }

    private bool IsContextStillValid(bool forHeldBrush, string? sentToken)
    {
        if (!session.Connected || !session.Grant.CanUse || (session.Grant.Tabs & ShaperTabs.Brush) == 0) return false;
        if (forHeldBrush ? !canSampleInHeldBrush() : !canSampleInMode()) return false;
        return string.Equals(readContextToken(), sentToken, StringComparison.Ordinal);
    }

    private void RememberIgnored(uint id)
    {
        if (!ignoredIds.Add(id)) return;
        ignoredOrder.Enqueue(id);
        while (ignoredOrder.Count > MaxIgnoredIds)
            ignoredIds.Remove(ignoredOrder.Dequeue());
    }
}
