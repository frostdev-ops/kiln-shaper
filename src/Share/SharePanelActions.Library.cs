using System.Diagnostics;
using System.Security.Cryptography;
using Kiln;
using KilnShaper.Panel;
using KilnShaper.Protocol;

namespace KilnShaper.Share;

public sealed partial class SharePanelActions
{
    private (string Action, string Name)? serverConfirmation;
    private void SelectSource(int value)
    {
        source = value; galleryStarted = false; selectedServer = null; serverRows = []; serverConfirmation = null;
    }
    private void DrawServerLibrary(UiDraw ui)
    {
        if (!galleryStarted && !Busy) { galleryStarted = true; RefreshServer(0); }
        ui.TextWrapped(source == 2 ? ShaperLocale.Get("share.server.library_about")
            : ShaperLocale.Get("share.server.copies_about"));
        if (Choose(ui, "server.refresh", ShaperLocale.Get("share.server.refresh"), disabled: Busy)) RefreshServer(0);
        foreach (var row in serverRows)
            if (ui.Card("##server." + row.Name, new UiCardContent { Title = row.Name, Subtitle = row.Author,
                Caption = row.Bytes > 0 ? ShaperLocale.Get("share.server.bytes", row.Bytes) : ShaperLocale.Get("share.server.copy") }, new() { Width = 300, Selected = selectedServer == row.Name }))
            { selectedServer = row.Name; serverConfirmation = null; }
        if (selectedServer is { } name)
        {
            if (Choose(ui, "server.download", ShaperLocale.Get("share.server.download"), disabled: Busy)) Pull(name, source == 2);
            if (source == 2)
            {
                if (Choose(ui, "server.delete", ShaperLocale.Get("share.server.remove"), disabled: Busy, beside: true)) ChangeServerLibrary("delete", name);
            }
            else if (Choose(ui, "server.save", ShaperLocale.Get("panel.blueprints.actions.add_to_library"), disabled: Busy, beside: true)) ChangeServerLibrary("save", name);
        }
        if (serverConfirmation is { } confirmation)
        {
            PanelLayout.Note(ui, confirmation.Action == "delete" ? ShaperLocale.Get("share.server.confirm_remove", confirmation.Name) : ShaperLocale.Get("share.server.confirm_replace", confirmation.Name));
            if (Choose(ui, "server.confirm", ShaperLocale.Get("share.server.confirm"), disabled: Busy)) ChangeServerLibrary(confirmation.Action, confirmation.Name, confirm: true);
            if (Choose(ui, "server.cancel", ShaperLocale.Get("share.server.keep"), disabled: Busy, beside: true)) serverConfirmation = null;
        }
        if (Choose(ui, "server.first", ShaperLocale.Get("share.gallery.first"), disabled: Busy || serverOffset == 0)) RefreshServer(0);
        if (Choose(ui, "server.next", ShaperLocale.Get("share.gallery.next"), disabled: Busy || (long)serverOffset + serverRows.Count >= serverTotal, beside: true)) RefreshServer(serverOffset + serverRows.Count);
    }
    internal void ChangeServerLibrary(string action, string name, bool confirm = false)
    {
        Run(async cancel =>
        {
            var data = await SendAsync("share.library", new ShaperArgs().Set("action", action).Set("name", name).Set("confirm", confirm), cancel).ConfigureAwait(false);
            lock (gate)
            {
                serverConfirmation = data.GetBool("confirm") ? (data.GetString("action"), data.GetString("name")) : null;
                if (serverConfirmation is null) { galleryStarted = false; selectedServer = null; serverRows = []; }
            }
            Say(data.GetBool("confirm") ? ShaperLocale.Get("share.server.pending")
                : action == "delete" ? ShaperLocale.Get("share.library.removed")
                : data.GetBool("replaced") ? ShaperLocale.Get("share.server.replaced") : ShaperLocale.Get("share.library.saved"));
        });
    }
    private void RefreshServer(int offset)
    {
        int which = source; selectedServer = null; serverConfirmation = null;
        Run(async cancel =>
        {
            var args = new ShaperArgs().Set("offset", offset);
            if (which == 2) args.Set("action", "list"); else args.Set("action", "pull").Set("phase", "list");
            var data = await SendAsync(which == 2 ? "share.library" : "share.transfer", args, cancel).ConfigureAwait(false);
            int count = data.GetInt("count"); if (count is < 0 or > 12) throw new InvalidDataException(ShaperLocale.Get("share.server.bad_list"));
            var rows = Enumerable.Range(0, count).Select(i => (data.GetString($"row.{i}.name"), data.GetString($"row.{i}.author"), data.GetLong($"row.{i}.bytes"))).ToArray();
            lock (gate) if (source == which) { serverRows = rows; serverOffset = offset; serverTotal = Math.Max(0, data.GetInt("total")); }
            Say(rows.Length == 0 ? ShaperLocale.Get("share.server.none") : ShaperLocale.Get("share.server.choose"));
        });
    }
    public bool CanSave => Available && session.Connected && session.Grant.CanUse && (session.Grant.Tabs & ShaperTabs.Schematics) != 0;
    public void SaveBlueprint(string name, bool fromSelection) =>
        SaveBlueprintWithOptions(name, fromSelection, includeTerrain: true, includeProps: true);

    public void SaveBlueprintWithOptions(string name, bool fromSelection, bool includeTerrain, bool includeProps) =>
        SaveBlueprintAs(name, fromSelection, includeTerrain, includeProps, replace: true);

    private string? savedName, takenName;
    /// <summary>The name the last save got on this PC; null while one runs, and after one that failed.</summary>
    internal string? SavedName { get { lock (gate) return savedName; } }
    /// <summary>The name that stopped the last save, because it is taken and the player hadn't said to replace it.</summary>
    internal string? TakenName { get { lock (gate) return takenName; } }

    /// <summary>ux-library: without <paramref name="replace"/> nothing is saved over a Blueprint of that name, neither on this PC nor
    /// among the player's copies on the server: both are looked at again right before the save, whatever the panel knew.</summary>
    public void SaveBlueprintAs(string name, bool fromSelection, bool includeTerrain, bool includeProps, bool replace)
    {
        lock (gate) savedName = takenName = null;
        if (!CanSave) { Say(ShaperLocale.Get("panel.save.unavailable")); return; }
        string safe = ShareServerLibrary.PlainName(name);
        if (!ShareServerLibrary.SafeName(safe)) { Say(ShaperLocale.Get("share.server.bad_name")); return; }
        var selection = session.Selection.Selection;
        if (fromSelection && selection is null) { Say(ShaperLocale.Get("panel.save.no_area")); return; }
        if (selection is not null) selection = selection with { Polygon = selection.Polygon.ToArray() };
        Run(async cancel =>
        {
            if (!replace && await IsTakenAsync(safe, cancel).ConfigureAwait(false))
            {
                lock (gate) takenName = safe;
                Say(ShaperLocale.Get("panel.save.taken", safe));
                return;
            }
            var args = new ShaperArgs().Set("action", "save").Set("#0", "save").Set("name", safe).Set("#1", safe)
                .Set("clipboard", !fromSelection);
            if (!includeTerrain) args.Set("terrain", "no");
            if (!includeProps) args.Set("props", "no");
            var saved = await SendAsync("schem", args, cancel, fromSelection ? selection : null).ConfigureAwait(false);
            // The inbox keeps spaces while disk names use underscores. A replacement also keeps its earlier stored spelling.
            string kept = await PullAsync(saved.GetString("saved.name", safe.Replace('_', ' ')), false, cancel, replace).ConfigureAwait(false);
            lock (gate) savedName = kept;
        });
    }

    /// <summary>Whether a Blueprint of this name is on this PC or among the player's copies on the server.</summary>
    private async Task<bool> IsTakenAsync(string safe, CancellationToken cancel)
    {
        if (File.Exists(Path.Combine(personalDirectory, safe + ".kschem"))) return true;
        ShaperArgs copies;
        try { copies = await SendAsync("share.transfer", new ShaperArgs().Set("action", "pull").Set("phase", "list").Set("offset", 0), cancel).ConfigureAwait(false); }
        // a server that doesn't list them: what the panel knew must do
        catch (ShareGalleryException e) when (e.Error != TooManyRequests) { return false; }
        int count = Math.Clamp(copies.GetInt("count"), 0, 12); // a server keeps fewer copies a player than one page holds
        for (int i = 0; i < count; i++)
            if (ShareServerLibrary.PlainName(copies.GetString($"row.{i}.name")) == safe) return true;
        return false;
    }

    internal void Pull(string name, bool library) => Run(cancel => PullAsync(name, library, cancel, replace: false));
    /// <summary>Saves a server blueprint on this PC and answers the name it got. Without <paramref name="replace"/> another blueprint
    /// of that name stays, and this one gets the next free name.</summary>
    private async Task<string> PullAsync(string name, bool library, CancellationToken cancel, bool replace)
    {
            string token = Guid.NewGuid().ToString("N");
            try
            {
                var info = await SendAsync(library ? "share.library" : "share.transfer", new ShaperArgs().Set("action", "pull").Set("phase", "begin").Set("token", token).Set("name", name), cancel).ConfigureAwait(false);
                int length = info.GetInt("length"); string hash = info.GetString("sha256");
                if (length is < 20 or > ShareFiles.MaxFileBytes || hash.Length != 64 || hash.Any(c => !char.IsAsciiHexDigit(c))) throw new InvalidDataException(ShaperLocale.Get("share.server.bad_pull"));
                using var bytes = new MemoryStream(); var window = Stopwatch.StartNew(); int pages = 0;
                while (bytes.Length < length)
                {
                    // Stay below both the server's byte and request budgets, even on a loopback connection.
                    if (pages == 32)
                    {
                        var wait = TimeSpan.FromSeconds(1) - window.Elapsed;
                        if (wait > TimeSpan.Zero) await Task.Delay(wait, cancel).ConfigureAwait(false);
                        pages = 0; window.Restart();
                    }
                    var part = ShareTransferPages.Decode(await SendAsync("share.transfer", new ShaperArgs().Set("action", "pull").Set("phase", "part").Set("token", token).Set("offset", bytes.Length), cancel).ConfigureAwait(false));
                    if (part.Offset != bytes.Length || bytes.Length + part.Bytes.Length > length) throw new InvalidDataException(ShaperLocale.Get("share.server.out_of_order"));
                    bytes.Write(part.Bytes); pages++; Say(ShaperLocale.Get("share.server.saving", bytes.Length, length));
                }
                byte[] file = bytes.ToArray();
                if (!Convert.ToHexString(SHA256.HashData(file)).Equals(hash, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(ShaperLocale.Get("share.server.changed"));
                string plain = ShareServerLibrary.PlainName(name), safeName = ShareServerLibrary.SafeName(plain) ? plain : "building_" + hash[..16].ToLowerInvariant();
                string there = Path.Combine(personalDirectory, safeName + ".kschem");
                bool taken = File.Exists(there);
                if (taken && !replace && string.Equals(BlueprintProvenance.TryHashFile(there), hash, StringComparison.OrdinalIgnoreCase))
                { Say(ShaperLocale.Get("share.server.already_saved", safeName)); return safeName; }
                if (!replace)
                {
                    string got = Path.GetFileNameWithoutExtension(SharePersonalFiles.SaveNew(personalDirectory, safeName, file, cancel));
                    Say(got == safeName ? ShaperLocale.Get("share.server.saved") : ShaperLocale.Get("share.server.saved_as", got, safeName));
                    return got;
                }
                SharePersonalFiles.Save(personalDirectory, safeName, file, cancel);
                Say(taken ? ShaperLocale.Get("share.server.saved_replaced") : ShaperLocale.Get("share.server.saved"));
                return safeName;
            }
            finally
            {
                // Also drop after a lost begin reply: the server may have allocated its slot already.
                tickQueue.Enqueue(() => { if (session.Connected && !disposed) session.Send("share.transfer", new ShaperArgs().Set("action", "pull").Set("phase", "drop").Set("token", token)); });
            }
    }
}
