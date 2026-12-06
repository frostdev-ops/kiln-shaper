namespace KilnShaper.Panel;

/// <summary>A preview must finish before the same, frozen draft may be applied.</summary>
public enum PreviewPhase { Empty, Loading, Ready, Applying }
public sealed record PanelDraft(string Operation, bool Temporary = false, ulong Seed = 0,
    IReadOnlyDictionary<string, string>? Parameters = null, bool IncludeProtected = false, bool Refund = false);

/// <summary>Client-only intent. This type never edits the world. Request ids reject replies to old previews.</summary>
public sealed class PanelState
{
    public bool Open { get; private set; }
    public PreviewPhase Phase { get; private set; }
    public PanelDraft? Draft { get; private set; }
    public uint PreviewId { get; private set; }
    public void Toggle() => Open = !Open;
    public void Close() => Open = false;
    public void Stage(uint id, PanelDraft draft)
    {
        if (id == 0) throw new ArgumentOutOfRangeException(nameof(id));
        if (Phase == PreviewPhase.Applying) throw new InvalidOperationException("An edit is still running.");
        ArgumentNullException.ThrowIfNull(draft);
        Draft = draft.Parameters is null ? draft : draft with
        { Parameters = new System.Collections.ObjectModel.ReadOnlyDictionary<string, string>(new Dictionary<string, string>(draft.Parameters)) };
        PreviewId = id;
        Phase = PreviewPhase.Loading;
    }
    public bool Ready(uint id)
    {
        if (id != PreviewId || Phase != PreviewPhase.Loading) return false;
        Phase = PreviewPhase.Ready;
        return true;
    }
    public PanelDraft? Apply()
    {
        if (Phase != PreviewPhase.Ready) return null;
        Phase = PreviewPhase.Applying;
        return Draft;
    }
    public void Drop()
    {
        if (Phase == PreviewPhase.Applying) return;
        Draft = null;
        PreviewId = 0;
        Phase = PreviewPhase.Empty;
    }
    public bool Finish(uint id)
    {
        if (id != PreviewId || Phase == PreviewPhase.Empty) return false;
        Phase = PreviewPhase.Empty;
        Draft = null;
        PreviewId = 0;
        return true;
    }
}

/// <summary>Progress belongs to one request. Cancel asks the server once; rollback remains visible until its result.</summary>
public sealed class JobView
{
    public uint Id { get; private set; }
    public float Fraction { get; private set; }
    public bool CanCancel { get; private set; }
    public string Text { get; private set; } = "";
    public bool Active => Id != 0;
    public void Start(uint id)
    {
        if (id == 0) throw new ArgumentOutOfRangeException(nameof(id));
        Id = id; Fraction = 0; CanCancel = true; Text = ShaperLocale.Get("panel.job.waiting");
    }
    public bool Update(uint id, long done, long total, string text, bool rollingBack = false)
    {
        if (!Active || id != Id) return false;
        Fraction = total <= 0 ? 0 : (float)Math.Clamp((double)done / total, 0, 1);
        Text = text;
        if (rollingBack) CanCancel = false;
        return true;
    }
    public bool Cancel()
    {
        if (!CanCancel) return false;
        CanCancel = false; Text = ShaperLocale.Get("panel.job.cancelling");
        return true;
    }
    public bool Complete(uint id)
    {
        if (!Active || id != Id) return false;
        Id = 0; CanCancel = false;
        return true;
    }
}
