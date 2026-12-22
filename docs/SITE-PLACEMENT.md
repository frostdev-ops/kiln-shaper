# Site-fit placement

Site-fit placement, **Fit it to the ground** on the cards, lets you see how a copied building or Blueprint will sit on sloped or uneven terrain before you place it, without erasing the surrounding yard or landscape.

Requires **Kiln 0.2.0-dev.33.7** or newer on both the server and client.

## How it works

Ordinary copy and paste (`//paste`, `//paste merge=yes`, `//paste air=yes`) and existing clipboards work exactly as before. Site-fit placement is opt-in: turn on **Fit it to the ground** in Copy & paste or beside a Blueprint, or type `//paste site=yes`.

- **Exterior air stays untouched by default.** Only explicitly marked interior rooms and doorway openings are cleared, so gardens, fences, and terrain beside a cottage are preserved.
- **Bottom-layer supports grow down to solid bearing ground.** Select which solid bottom-layer floor cells may drop supports (perimeter, full floor, corners, or custom cells), set a maximum drop depth (`0–256` cells), and pick a support material visually from the material picker. On the card: **Clear inside it**, **Supports under the floor** and **Deepest supports (cells)**.
- **Non-color 3D preview & panel diagnostics.** Alongside colored surface layers (green additions, red clearances, blue supports, amber blocked cells), the 3D overlay draws distinct shapes, drop lines, wireframes, and labels:
  - Square (`ADD`) — structural additions
  - Diamond (`CLEAR`) — selective interior/doorway clearances
  - Triangle + vertical drop line (`SUP -N`) — floor support columns with drop depth
  - Cross + wireframe box (`BLOCKED` / `PROP BLOCKED`) — blocked cells, unsupported spans, or props at risk
- **Panel summary & confirmation.** The Copy & Paste card displays the footprint, material bill, deepest support column, unsupported span explanation, props at risk, and exact refusal reason. Confirming (`Enter` or **Place it**) displays the active mode and costs, and stays disabled whenever a site preview is blocked.
- **Quick reset.** Click **Reset these settings** in the Copy & Paste card (or run `//site reset`) to restore clean defaults.

## Commands

| Command | Does |
|---|---|
| `//site status` | Show current clipboard site settings (clearance cells, support points, max drop, material, replace buildings). |
| `//site auto [clear=auto\|enclosed\|none] [support=perimeter\|all\|corners\|none] [drop=8] [material=<mat>] [replacebuildings=yes\|no]` | Detect interior/doorway clearance and bottom-layer supports automatically on the current clipboard. |
| `//site clear <auto\|enclosed\|none\|add\|remove> [x,y,z] [x2,y2,z2]` | Pick a clearance preset or mark/unmark specific local interior air cells. |
| `//site support <perimeter\|all\|corners\|none\|add\|remove> [x,z] [x2,z2]` | Pick a support preset or mark/unmark bottom-layer floor support cells. |
| `//site drop <0-256>` | Set the maximum support column drop in cells. |
| `//site material <material>` | Choose the material used for grown support columns. |
| `//site replacebuildings <yes\|no>` | Allow or forbid replacing existing building blocks at structure and clearance cells. |
| `//site reset` | Clear site metadata from the clipboard and return to ordinary paste mode. |
| `//site export` / `//site import` | Export or import version-pinned (`kiln.shaper.site` v1) site metadata for the current clipboard. |
| `//paste site=yes [site.clear=...] [site.support=...] [site.drop=...] [site.material=...] [site.replace_buildings=yes\|no] [terrain=no] [props=no]` | Preview or place the clipboard using site-fit mode (use `site=no` to force legacy paste). |

## Safety, survival costs and undo

- **Server-authoritative planning and revalidation.** The server reconstructs and validates every site plan against live voxels, authored prop colliders, bases (`OwnBasesOnly`), protected objects (Flame Altars, filled chests), zones, and server grants. If another player changes a footing, doorway, or prop between preview and confirm, the stale commit is rejected cleanly with zero writes.
- **Single undo step and partial failure recovery.** Structure, interior clearance, grown supports, and placed props commit in one reversible Kiln transaction. If history capture cannot reserve the entry, the edit refuses before changing any cells or spending any materials. If a write fails partway through or readback is unverified, the single `JournalId` undo handle is preserved so Undo can revert whatever landed.
- **Survival unlocks and costs.** Survival building checks unlocks and charges for both structural and support materials from the player's bag and linked Magic chests. Clean refusals and complete rollbacks refund in full; verified partial failures refund only unwritten materials (accounting for both painted and unpainted building blocks), while unverified readbacks withhold refunds so items are never duplicated.
- **Pasted loot chests.** Pasted world loot chests keep random-loot suppression enforced even after a partial write; if suppression fails, the single site transaction is undone and unused survival materials are refunded.
- **Version-pinned Blueprint storage (`KLSITE` v1).** Saving a clipboard with site metadata (`//bp save <name> clipboard=yes` or `//bp save <name> site=yes`) wraps the intact `.kschem` v1 payload and SHA-256-bound site metadata inside a `KLSITE` v1 container. Older Kiln/Shaper readers reject `KLSITE` immediately instead of silently ignoring the site masks and running a full-box erase. Ordinary Blueprints without site metadata remain standard `.kschem` v1 files. A `KLSITE` Blueprint can be kept on the PC and in the server library like any other; sharing it on Crucible or exporting a data pack uses the ordinary Blueprint inside, without the site settings.

## Known limits

- Temporary edits (`-t` / Temporary) are not supported in site-fit mode.
- Resized props are not placed in site-fit mode yet; turn off objects (`props=no`) or use ordinary paste.
- Site-fit placement needs to know how much room each object takes. A copy brings what the server measured while copying. For a loaded Blueprint or a mirrored copy the server uses the game's own placement box of each kind of object, never numbers from the file. When the game has none for an object, the refusal names it: turn off objects with `props=no` or use ordinary paste.
- Quarter-turn rotations (`90°`, `180°`, `270°`) are supported; other angles are not.
