# Changelog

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
