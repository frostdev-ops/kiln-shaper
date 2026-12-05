# Changelog

## 1.2.1: drain from the top down

Needs Kiln 0.2.0-dev.32.18 or newer.

- **Drain empties from the top down.** `//drain` (and Drain in the panel) now lowers the water across the whole area
  together, a layer at a time, instead of emptying it one column after another from one side to the other. Layers
  above the water are skipped, the server does the same work each tick as before, and the reply, cancel and `//undo`
  work as they did.

## 1.2.0: no size limit, faster big edits, and chests that keep their items

Needs Kiln 0.2.0-dev.32.18 or newer.

### No size limit

- **No size limit by default.** Every group can now change an area of any size, place or remove any number of objects
  and pour or drain any amount of water in one go. A server owner can still set a limit per group in
  `kiln/config/kiln-shaper-server.json` (`maxSelectionCells`, `maxPropsPerEdit`, `waterColumnsPerEdit`,
  `waterMaxHeight`; 0 means no limit), and a server whose file already has numbers keeps them. The limits on how often
  someone can make a change (changes a minute, brush dabs a second) stay as they were.
- **Very big edits go in parts.** Kiln takes up to 4,194,304 cells (4,096 a side) at a time, so Shaper hands it a
  bigger area in pieces that size, all in one undo step. Set, fill, replace, walls, clear, generated shapes and the like
  work through a very big area one part at a time, so the server holds one part in memory, not the whole area. The
  preview of such an edit says how many cells it changes and how many parts it takes instead of drawing every cell.
  Smoothing, flattening, raising and lowering still look at the whole area at once, and so does an edit that only
  changes the surface (`mask=surface`). `editPartCells` (default
  4,194,304) sets the size of a part.
- **Big edits take time and memory.** A map-sized edit can run for a long time, use a lot of memory, and stall or crash
  a server or a game. Shaper doesn't stop anyone trying: server owners who want a cap can set one.
- **No caps of Shaper's own.** Selections can be spread as far as you like, brushes, `//fill`, `//fill water`,
  `//drain`, balls and cylinders take any radius, a copy holds any number of objects, and Blueprint files can be any
  size. Blueprints still hold up to 4,194,304 cells for now: that's the most Kiln's Blueprint files take, so save a
  bigger area in parts, or use copy and paste.

### Faster big edits

- **Big edits write faster.** On Kiln 32.18 Shaper hands the game its changes a few blocks at a time instead of chunk
  by chunk. Each brush dab costs the server about half to a quarter of the time it did, and big pastes land as smoothly
  as before.

### Chests and objects

- **Undo puts objects back at their size.** Clearing or cutting resized props and then undoing brings them back at the
  size they had. One exception: a prop stretched unevenly (taller than it is wide, say) comes back at an even size, and
  so does any resized prop when the server has prop sizes switched off.
- **Undo brings back a chest's items and loot settings.** Clearing a chest that holds items still asks for `confirm`
  first, and the reply now says that undo brings the items back.
- **A chest that gets items at the last moment stays.** If someone puts items into a chest after you typed a clear,
  cut or move (without `confirm`), the chest stays where it is and Shaper says why, so nothing is destroyed.
- **Clear and cut pick objects more carefully.** Kiln now says what kind of thing each object is, so game pieces that
  only looked like world objects by their name (some campfires and gravity pickups, for example) stay where they are.

### Ctrl no longer makes you dodge

- **Ctrl shortcuts in Shaper mode no longer make your character evade (or Blink).** Kiln kept Ctrl+Z, Ctrl+Y, Ctrl+C,
  Ctrl+X and Ctrl+V for Shaper, but the Ctrl press on its own still reached the game, whose evade is on Ctrl. Shaper mode
  now holds the game's evade while it is on, so undo, copy and paste (and Ctrl + wheel) keep you standing still. Where
  Kiln can't hold it, Shaper mode works as before. Thanks HadToRegister.

## 1.1.0: smooth big edits, curves, and every object

### Big edits run smoothly

- **Big edits no longer freeze the server.** Brushes, fills, smoothing, pastes and Blueprints work out their changes
  in the background, and the server writes them a little at a time without slowing down. A 4-million-cell Blueprint
  paste used to stall the server for about a third of a second per preview and take 9 seconds to land. Now the
  server's frame stays smooth and the paste lands in about a third of a second.
- **Previews are quicker.** A large brush or paste preview shows up within a few frames. The first preview of a big
  Blueprint no longer stalls the server while the file is read.
- **Soft brush edges are faster**, and use far less memory.
- **Large spheres, cylinders, outlines and curves** are counted in the background, so making or growing a big one
  doesn't freeze the server. Players who make many new shapes very quickly are asked to wait a moment.
- **Clear and cut take any number of objects** on servers that support it, still in one undo step.
- **A new automatic preview stops the old one** instead of waiting for it to finish.
- **A cut or move goes all the way or not at all.** Cancel one partway, or have a protected area refuse part of it,
  and everything goes back as it was, so an area is never left half moved.

### Curve selections

- **Curve selections.** `//sel curve` (or the **Curve** tile in the Area card) marks an area that bends smoothly
  through points you place, for curved roads, paths, walls, tunnels and rings, with no step-by-step glitch building.
  Left click adds a point where you aim, or hold the button and sweep to draw a free curve. Right click moves the
  nearest point, <kbd>Shift</kbd> + left click removes the last one, and <kbd>Shift</kbd> + right click (or a click on
  the first point) closes it into a loop. It works in Shaper mode and with the Shaper Wand.
- **Round or flat.** A round curve is a tube; a flat one (`//sel curve flat`) is a band that stays level across, so a
  road up a hill doesn't tilt sideways, and a tall flat curve is a wall. <kbd>Shift</kbd> + wheel makes it thicker or
  thinner, <kbd>Alt</kbd> + wheel tapers it around the point you aim at, and the Area card has round and flat picks and
  sliders.
- **`//curve`** does it all by typing: `add [x y z]`, `undo`, `move`, `close`, `open`, `round`, `flat`, `thicker`,
  `thinner`, `radius=`, `width=`, `height=`, `size=` and `clear`. Tab completes the words.
- Fill, replace, walls, cut, copy, paste and Blueprint save all work on a curve. Your game draws its path, its points
  and its edges.
- **Update both sides.** Curves changed how Shaper talks to the server. A game and a server on different Kiln Shaper
  versions now say so in plain words ("Update Kiln Shaper on both the server and your game"), and Shaper stays off
  until they match.
- **Huge thin shapes can't stall the server.** A sphere, cylinder or outline can reach up to 512 × 512 × 512 cells
  (or the same room in another shape), as a curve can, and one far bigger than you may change is refused before the
  server counts it. Before, a huge thin one sent by a game or grown with `//expand` could freeze the server for
  minutes. `//set water` and `//drain` on a selection over your limit now answer at once too.

### Clearing and copying take every object

- **`//set air`, Clear and <kbd>Delete</kbd> take the objects too.** Furniture, props, crafting stations, chests, trees,
  bushes, rocks and loose pickups in the area go with the ground and blocks, in the same undo step, and the step is
  named for what it did ("Fill: 1,200 cells, 37 objects"). The preview marks each object that goes with a red post.
  Add `props=no` (or `noprops`) to leave them.
- **Copy, cut, paste, Repeat, Move and Blueprints take the same objects,** each at its own spot, turn and size,
  a tree's own size included. Before, they only took what the Props list offers.
- **A chest with items stays unless you say `confirm`.** Removing it destroys its items and undo brings it back empty,
  so Shaper leaves it and gives you the exact command to remove it anyway.
- **What can't come along stays, and the reply says so:** Flame Altars, objects with special settings, and objects
  the server can't place again at their size. A copy no longer refuses the whole area because of one of them.
- **The Props tab's Move, Turn, Copy and Remove take the same objects,** trees, stations and rocks included, by the
  same rules: Flame Altars and objects with special settings stay, a chest with items needs `confirm`, and copies of
  chests are empty. Select props picks them too.
- **Pick up, copy and place more by hand** (Avagdu's idea on Nexus). With the Props tool out in Shaper mode, aiming at an
  object shows its name in the hint row and the Props tab. <kbd>F</kbd> picks it up and <kbd>C</kbd> copies it: it then
  follows your aim like a new prop, with the same grid, surface snap, lift and turning, a left click shows it there and
  <kbd>Enter</kbd> puts it down in one undo step (<kbd>Shift</kbd> + click keeps copying). <kbd>Esc</kbd> puts it back.
  <kbd>E</kbd> loads its kind and size into the placement tool. The keys are on Kiln's Keys page and are Shaper's only
  while the Props tool is out. Flame Altars and protected objects can't be picked up, and the hint says why. Until Kiln
  can move an object in place, only an object with nothing inside and no settings can be picked up ("Moved. It was put
  down fresh; it had nothing inside and no settings."); a chest with items says why and gives the typed command. The
  typed tools keep working.
- **Undo's size note tells the truth.** For now Kiln's undo only puts back sizes Kiln set, so any resized object you
  remove or move may come back at its usual size, and the reply says so (before, Remove props only said so on some
  servers).
- **`maxPropsPerEdit` counts these objects too** (`//set air`, Clear, cut, paste, Repeat, Move). 0 means no limit, and
  admins now have no limit by default. A server that already saved 2,000 for admins keeps it.
- **Canceling while objects are being removed or placed** says "Canceled. Nothing was changed." instead of calling it
  a failure.

## 1.0.1: the Wand and the Brush work again

Needs Kiln 0.2.0-dev.32.17 or newer, on the server and in every player's game.

- **The Shaper Wand and Brush work again.** In 1.0.0 they acted like a normal game wand: right at world load, saving
  the brush's settings stopped Shaper's part of the game's tick, so the wand, the brush, the panel's keys and Shaper
  mode all went quiet. Settings now save the right way, and the Brush hologram, Keep selection shown and Preview
  detail switches save again too.
- **One broken part can't stop the rest.** The wand, the brush, the panel, the hologram, props, zones and sharing each
  run on their own: if one fails, the others keep working and kiln.log says what failed, once.

## 1.0.0: water, and Kiln 32.17

Needs Kiln 0.2.0-dev.32.17 or newer, on the server and in every player's game.

- **Water.** `//set water` fills your area, `//fill water [radius] [depth]` fills the hole around you and `//drain
  [radius]` takes water away. Each is one undo step. Server owners give `shaper.water.fill` and `shaper.water.drain`
  and choose how much one edit may change.
- **Tab knows more, at once.** Materials a data pack adds, your own Blueprints and the server's show while you type,
  with no wait after a save. The last name of a mix completes too (`stone:3,d` gives `stone:3,dirt`). `water` shows
  only to players who may pour it.
- **The Wand and the Brush answer at once.** Your game reads what is in your hand, so putting one away gives the mouse
  back on the very next frame.
- **Loot chest settings can be undone.** `//undo` puts a chest's earlier loot settings back and `//redo` brings the
  change back. Placing a chest and setting it up is one step.
- **Props keep their size.** Moving, turning, copying, pasting, stacking and Blueprints keep a resized prop's size,
  where Shaper used to refuse it. Removing one and undoing brings it back at its size.
- **Water pace per tier.** `waterColumnsPerStep` sets how many water columns the server pours or drains each tick:
  admin 64, trusted 32, builder 16, limited 8.
- **Share Blueprints on [Crucible](https://frostdev.io/kiln/crucible/blueprints).** Share one by link straight away,
  or sign in to list it for everyone.
- **Esc no longer leaves Shaper mode.** It steps back as before; with nothing left to close it goes to the game.
  <kbd>T</kbd> leaves Shaper mode.
- Undoing a change with no blocks in it (props, loot chest settings) says what it undid instead of "0 cells".

## 0.2.1: the new panel

- **Hold Tab for the tool ring.** Eight jobs sit in a ring around the crosshair: Fill & replace, Shapes, Ground, Props,
  Blueprints, Copy & paste, Area and History. Move towards one, then let go on a tool to pick it. A quick tap keeps the
  ring open so you can click. With the panel open, keys 1 to 8 open a job's card.
- **One small card**, docked at the bottom right away from the middle of the screen, holds the chosen tool's settings.
  With the panel closed, a glance card under the minimap shows the job, the material, the area and what Enter will do.
- **Loot chests, Zones, Tool tuning and Settings** are buttons under the ring. Players only see the ones their group may use.
- **Previews build by themselves.** Change a setting and the preview follows. Enter makes the change. Esc steps back one
  layer at a time: put the tool down, drop the preview, close the panel, clear the area, leave Shaper mode.
- **Saved builds are now Blueprints.** Type `//blueprint` or `//bp` (`//schem` still works). One Blueprints card lists
  the ones on this PC, your copies on the server and the server's own, with search and pictures. **Place it** puts a
  Blueprint in your hands; it follows the crosshair until you place it.
- **Brushes shape while you hold left click.** There's no Enter step. Each dab is its own undo step.
- Turning Shaper mode off closes the ring and the card.
- The old tabbed panel is gone.

## 0.2.0: the full build

- **Shaper Wand.** `//wand` puts one in your bag. Hold it to set corners without Shaper mode: left click for corner 1,
  right click for corner 2, Shift and the wheel to grow or shrink the area. Your area stays shown, a little dimmer,
  after you leave Shaper mode.
- **Material names in plain words**, with `_` for spaces: `stone`, `desert_sand`, `stone_block`. Tab completes them in
  every `//` command, and a typo gets a "did you mean".
- **Typed commands work at once**, as in WorldEdit, and Ctrl+Z still undoes them. Previews stay for the panel, the
  wand and the keys. Commands that can't be undone (zones, altars, the server library) tell you what they will do and
  ask for `confirm`.
- **`//fill <material> <radius> [depth]`** fills the hole around your feet up to where you stand.
- **Copy and paste:** copy, cut, paste, turn, mirror, repeat and move, with objects. A bare `//paste` keeps where you
  stood when you copied, as in WorldEdit.
- **Blueprints** (then called schematics): save your area, load, paste, copy one to your PC, and a server library that
  admins look after.
- **Brushes:** raise, dig, smooth, level, paint and swap material, with size, strength and a firm, fading or soft edge.
- **Tool tuning:** pickaxe size, rake, overgrowth and decay strength, mining any material and building in the shroud,
  for the whole server or per tier of players. 22 bigger building pieces (2, 3 and 4 times the size) for the game's hammer.
- **Help** in groups that fit in chat: `/sh help`, then `/sh help <group>`.
- Safer props and zones: a cap of 2,000 objects per change by default, exact checks of protected objects, and clearer zone notices.

## 0.1.0: first test build

The first working build, on Kiln 0.2.0-dev.32.16.

- Shaper mode on <kbd>T</kbd>: mark an area by clicking two corners, as a box, ball, round column or outline.
- Fill, replace, walls, floor, ceiling, outline, hollow, top layer, recolour, clear, smooth, level, raise and lower.
  Shapes: ball, hollow ball, oval, round column, cone, pyramid, arch, thick line and six kinds of room.
- Every change shows a preview first, then counts as one undo step. Undo and redo with your own history.
- Changes are kept by default. A Temporary switch makes one go away at the next restart.
- Props: place, move, turn, copy and remove objects; free hammer placement; hammer material; invisible walls.
- Loot chests with a look, loot, level, slots, rarity, refill time and an optional lock.
- Zones with their own rules (no building, no ground changes, no gliding, no respawning, visit without taking), and
  Architect altars that don't count, can be hidden, or can't be travelled to.
- Permissions and group limits for server owners.
