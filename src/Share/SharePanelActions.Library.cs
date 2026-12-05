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
        ui.TextWrapped(source == 2 ? "Blueprints saved for this server. The server chooses who may manage this library."
            : "Blueprints you copied or sent during this visit. Save them to your PC to keep them after you leave.");
        if (Choose(ui, "server.refresh", "Refresh", disabled: Busy)) RefreshServer(0);
        foreach (var row in serverRows)
            if (ui.Card("##server." + row.Name, new UiCardContent { Title = row.Name, Subtitle = row.Author,
                Caption = row.Bytes > 0 ? $"{row.Bytes:N0} bytes" : "Your server copy" }, new() { Width = 300, Selected = selectedServer == row.Name }))
            { selectedServer = row.Name; serverConfirmation = null; }
        if (selectedServer is { } name)
        {
            if (Choose(ui, "server.download", "Save to your PC", disabled: Busy)) Pull(name, source == 2);
            if (source == 2)
            {
                if (Choose(ui, "server.delete", "Remove from server library", disabled: Busy, beside: true)) ChangeServerLibrary("delete", name);
            }
            else if (Choose(ui, "server.save", "Add to server library", disabled: Busy, beside: true)) ChangeServerLibrary("save", name);
        }
        if (serverConfirmation is { } confirmation)
        {
            PanelLayout.Note(ui, (confirmation.Action == "delete" ? "Remove " : "Replace ") + confirmation.Name + " in the server library? This cannot be undone.");
            if (Choose(ui, "server.confirm", "Confirm", disabled: Busy)) ChangeServerLibrary(confirmation.Action, confirmation.Name, confirm: true);
            if (Choose(ui, "server.cancel", "Keep it", disabled: Busy, beside: true)) serverConfirmation = null;
        }
        if (Choose(ui, "server.first", "First page", disabled: Busy || serverOffset == 0)) RefreshServer(0);
        if (Choose(ui, "server.next", "Next page", disabled: Busy || (long)serverOffset + serverRows.Count >= serverTotal, beside: true)) RefreshServer(serverOffset + serverRows.Count);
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
            Say(data.GetBool("confirm") ? "Nothing has changed. Choose Confirm to continue."
                : action == "delete" ? "Blueprint removed from the server library."
                : data.GetBool("replaced") ? "Blueprint replaced in the server library." : "Blueprint saved in the server library.");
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
            int count = data.GetInt("count"); if (count is < 0 or > 12) throw new InvalidDataException("The server sent an invalid blueprint list.");
            var rows = Enumerable.Range(0, count).Select(i => (data.GetString($"row.{i}.name"), data.GetString($"row.{i}.author"), data.GetLong($"row.{i}.bytes"))).ToArray();
            lock (gate) if (source == which) { serverRows = rows; serverOffset = offset; serverTotal = Math.Max(0, data.GetInt("total")); }
            Say(rows.Length == 0 ? "No saved blueprints here yet." : "Choose a blueprint.");
        });
    }
    public bool CanSave => Available && session.Connected && session.Grant.CanUse && (session.Grant.Tabs & ShaperTabs.Schematics) != 0;
    public void SaveBlueprint(string name, bool fromSelection)
    {
        if (!CanSave) { Say("Blueprint saving isn't available on this server."); return; }
        string safe = ShareServerLibrary.PlainName(name);
        if (!ShareServerLibrary.SafeName(safe)) { Say("Use a name with letters, numbers, spaces, dashes or underscores (up to 64 characters)."); return; }
        var selection = session.Selection.Selection;
        if (fromSelection && selection is null) { Say("Mark an area first, or choose the clipboard."); return; }
        if (selection is not null) selection = selection with { Polygon = selection.Polygon.ToArray() };
        Run(async cancel =>
        {
            var saved = await SendAsync("schem", new ShaperArgs().Set("action", "save").Set("#0", "save").Set("name", safe).Set("#1", safe)
                .Set("clipboard", !fromSelection), cancel, fromSelection ? selection : null).ConfigureAwait(false);
            // The inbox keeps spaces while disk names use underscores. A replacement also keeps its earlier stored spelling.
            await PullAsync(saved.GetString("saved.name", safe.Replace('_', ' ')), false, cancel).ConfigureAwait(false);
        });
    }

    internal void Pull(string name, bool library) => Run(cancel => PullAsync(name, library, cancel));
    private async Task PullAsync(string name, bool library, CancellationToken cancel)
    {
            string token = Guid.NewGuid().ToString("N");
            try
            {
                var info = await SendAsync(library ? "share.library" : "share.transfer", new ShaperArgs().Set("action", "pull").Set("phase", "begin").Set("token", token).Set("name", name), cancel).ConfigureAwait(false);
                int length = info.GetInt("length"); string hash = info.GetString("sha256");
                if (length is < 20 or > ShareFiles.MaxFileBytes || hash.Length != 64 || hash.Any(c => !char.IsAsciiHexDigit(c))) throw new InvalidDataException("The server blueprint is too large or invalid.");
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
                    if (part.Offset != bytes.Length || bytes.Length + part.Bytes.Length > length) throw new InvalidDataException("The server blueprint pages are out of order.");
                    bytes.Write(part.Bytes); pages++; Say($"Saving blueprint to your PC… {bytes.Length:N0} of {length:N0} bytes");
                }
                byte[] file = bytes.ToArray();
                if (!Convert.ToHexString(SHA256.HashData(file)).Equals(hash, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The server blueprint changed while downloading.");
                string plain = ShareServerLibrary.PlainName(name), safeName = ShareServerLibrary.SafeName(plain) ? plain : "building_" + hash[..16].ToLowerInvariant();
                bool replaced = File.Exists(Path.Combine(personalDirectory, safeName + ".kschem"));
                SharePersonalFiles.Save(personalDirectory, safeName, file, cancel);
                Say(replaced ? "Blueprint saved to your PC, replacing the copy with the same name. Refresh your blueprints to see it."
                    : "Blueprint saved to your PC. Refresh your blueprints to see it.");
            }
            finally
            {
                // Also drop after a lost begin reply: the server may have allocated its slot already.
                tickQueue.Enqueue(() => { if (session.Connected && !disposed) session.Send("share.transfer", new ShaperArgs().Set("action", "pull").Set("phase", "drop").Set("token", token)); });
            }
    }
}
