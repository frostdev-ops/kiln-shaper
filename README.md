<p align="center">
  <a href="https://github.com/frostdev-ops/kiln-shaper/releases"><img src="docs/readme/hero.webp" alt="Kiln Shaper, a world editor for Enshrouded" width="100%"></a>
</p>

<h3 align="center">A world editor for Enshrouded, built on Kiln.</h3>
<p align="center">Mark an area, fill it, shape it, copy it and paste it. See every change before you make it, and undo it after.</p>

<p align="center">
  <a href="https://github.com/frostdev-ops/kiln-shaper/releases"><img alt="Latest release" src="https://img.shields.io/github/v/release/frostdev-ops/kiln-shaper?include_prereleases&sort=date&style=for-the-badge&label=release&labelColor=1a120e&color=ff6a1a"></a>
  <a href="https://github.com/frostdev-ops/kiln-shaper/releases"><img alt="GitHub downloads" src="https://img.shields.io/github/downloads/frostdev-ops/kiln-shaper/total?style=for-the-badge&label=downloads&labelColor=1a120e&color=e5530a"></a>
  <a href="https://frostdev.io/kiln/download"><img alt="Needs Kiln 0.2.0-dev.33.7 or newer" src="https://img.shields.io/badge/needs%20Kiln-0.2.0--dev.33.7%2B-dccbba?style=for-the-badge&labelColor=1a120e"></a>
  <br>
  <a href="https://discord.gg/7pjr8SMTfU"><img alt="Discord" src="https://img.shields.io/discord/1568454645683195976?style=for-the-badge&logo=discord&logoColor=white&label=discord&labelColor=1a120e&color=5865F2"></a>
  <a href="https://ko-fi.com/frostdev_ops"><img alt="Support Kiln on Ko-fi" src="https://img.shields.io/badge/Ko--fi-support%20Kiln-f9c74f?style=for-the-badge&logo=kofi&logoColor=white&labelColor=1a120e"></a>
  <a href="LICENSE"><img alt="Licence" src="https://img.shields.io/github/license/frostdev-ops/kiln-shaper?style=for-the-badge&labelColor=1a120e&color=8fd6b4"></a>
</p>

<p align="center">
  <a href="https://frostdev.io/kiln/download"><b>Get Kiln</b></a> &nbsp;·&nbsp;
  <a href="https://github.com/frostdev-ops/kiln-shaper/releases">Download Kiln Shaper</a> &nbsp;·&nbsp;
  <a href="#get-started-in-5-steps">Get started</a> &nbsp;·&nbsp;
  <a href="#commands">Commands</a> &nbsp;·&nbsp;
  <a href="#for-server-owners">Server owners</a> &nbsp;·&nbsp;
  <a href="https://discord.gg/7pjr8SMTfU">Discord</a>
</p>

<p align="center"><sub><b>New.</b> Kiln Shaper is a <a href="https://github.com/frostdev-ops/kiln">Kiln</a> mod for single player, co-op and dedicated servers. What changed: <a href="CHANGELOG.md">CHANGELOG</a>.</sub></p>

<p align="center"><img src="docs/readme/divider.svg" alt="" width="100%"></p>

## What you can do

Kiln Shaper brings the tools players know from WorldEdit in Minecraft and Advanced Terrain Edit in Enshrouded, without
patching the game: every change goes through Kiln, so it keeps working when Enshrouded updates. Take the Shaper Wand in
hand, press <kbd>T</kbd>, and the world is yours to shape.

### Select, fill and shape

<p align="center"><img src="docs/readme/select-and-fill.webp" alt="A builder marks a box over a broken castle wall with the Shaper Wand; the new wall shows in green before it is made" width="100%"></p>

- **Mark an area** with two clicks: left click for one corner, right click for the opposite one. It can be a box, a
  ball, a cylinder or an outline. Turn the mouse wheel while you look at a side to push or pull it.
- **Curves:** `//sel curve` (or the **Curve** tile in the Area card) marks an area that bends through points you place:
  left click point by point, or hold the button and sweep to draw it freehand. It can be a round tube, or a flat band
  (`//sel curve flat`) for a road that stays level across, a path up a hill, or a curved wall. Close it into a loop for
  a ring road or a round moat. Every fill, replace, cut, copy, walls and Blueprint save works on it.
  For an even ramp up a hill, place just two points, one at the bottom and one at the top: every point sets the path's
  height there, so extra points copy the bumps. The band's top climbs in whole-cell steps. The band is a fixed height,
  measured up from the line between the points, so where the ground dips below that line it floats over the dip.
  Thicken it down to the ground with `//expand <cells> down`, then fill it and use `//smooth` or **Smooth area** to
  soften the steps.
- **Fill and replace:** fill the area, swap one material for another, build walls, a floor, a ceiling or a hollow
  shell, cover the top with a layer, recolour blocks, or clear it out.
- **Clearing takes the objects too.** `//set air`, **Clear** (`//excavate`) and the <kbd>Delete</kbd> key also remove
  the furniture, props, crafting stations, chests, trees, bushes, rocks and loose pickups in the area, in the same undo
  step. The preview marks each one with a red post. Add `props=no` to leave them where they are. A chest or station
  with items in it stays unless you add `confirm`, because its items go with it (undo brings the items back).
- **Shapes:** a ball, hollow ball, oval, cylinder, cone, pyramid, wedge, arch, thick line, or a room (solid, four
  walls or a floor, square or round), in any material or a mix of materials.
- **Wedge:** a ramp that is nothing at its low side and full height at the back, as wide as the area. **Face me** (the
  default) turns the low end toward you, so you walk up it from where you stand; or pick north, east, south or west, and
  <kbd>R</kbd> turns it a quarter while you aim. **Free** runs from nothing to the full height at the back, so a taller or
  shorter wedge makes the slope steeper or gentler; **15°, 30°, 45° or 60°** keeps that angle and runs flat to the back once
  it reaches the top, like a ramp up onto a plateau. Ground materials make a smooth slope, building blocks even steps. To
  sink it into the ground, move the area down with <kbd>Q</kbd> + wheel before placing (an aimed Wedge moves down the same
  way). Typed: `//wedge <material> [facing=north|east|south|west] [angle=free|15|30|45|60]` (any whole angle from 1
  to 89 works too; with no facing, the low end faces you).
- **Ground:** smooth, level, raise or lower the ground in the area. `//fill` fills the hole around your feet.
- **Water:** `//set water` fills the open space in the area with water, `//fill water` fills the hole around your feet,
  and `//replace stone water` turns only the Stone cells in your area into water. Existing air, such as a cave below
  the Stone, isn't included in the pour. In the panel, choose Water in Replace's **Into** slot or Fill's material
  picker; Drain is under Fill & replace. Filling raises the water across the whole area together, a layer at a time
  from the bottom up; draining lowers it from the top down. It's the game's own water, so it flows: some can spread
  past the area or into a cave afterwards, and lakes and rivers can flow back after a drain. Replace's cut and water
  are one undo step. Cancel puts its terrain back and keeps any water already poured, which `//undo` can take back.
- **The preview builds by itself.** Green is added, red is removed, blue is recoloured, yellow is where a paste meets
  what is already there. Press <kbd>Enter</kbd> to make the change, <kbd>Esc</kbd> to step back.

### Brushes

Pick **Ground** in the tool ring, choose **Raise, Dig, Smooth, Level, Paint** or **Swap material**, press **Start
shaping**, and hold left click on the ground. Shift and the wheel change the size, Alt and the wheel the strength, and
the edge can be firm, fading or soft. The brush acts while you hold the button. In most worlds, one undo removes
the whole stroke. See [Known limits](#known-limits) for the exceptions.

**Middle-click** the ground or a building block to sample its material into **Paint**. Check the name and swatch,
then release the button before painting. To change the shortcut, open Kiln's **Keys** page and find
**Sample terrain material into Paint**. Sampling never paints, spends materials or adds an undo step.
If the sample switched your tool to Paint, the message says so. Press <kbd>Esc</kbd> (or the mouse's Back button) right
after it to go back to the tool and material you had; once you paint with it, <kbd>Esc</kbd> puts it away as usual.

Press <kbd>Esc</kbd> to cancel a pending sample. If you aim at empty air, unloaded ground, a prop or a material
you cannot use, Shaper keeps your old selection. An active material mix stays in place until you clear it or
choose to replace it with the sample.

**Smooth** and **Level** (brush and whole area) always use the material that is already there: the material you
picked for Raise or Paint, or sampled, never goes with them. **Smooth** and **Smooth area** leave level ground alone. They move fill from bumps into supported dips.
Select both sides of a step and let the brush cover the low spot too. Both ends have to pass the mask.
A soft edge slows the transfer at the weaker end. A tall cliff or an isolated spike can stop changing
before it disappears, to keep the surface intact. Use Level for a flat cut. Smoothing still clears loose
bits and thin patches left in the air by older versions.

### The side panel

In Shaper mode a panel sits at the right edge of the screen, beside the tool ring and the cards. It never covers the
ring; where the screen has no room for both, it may cover the spot where a card first opens (drag the card away).
**Terrain** has the six ground brushes, a **Brushes | Area** switch (the tool ring's two Ground groups), and the picked tool's Size and Strength, its
materials (with **More materials** for the full picker) and the eyedropper. **Blueprints** lists your saved
blueprints; click one to place it. Undo and Redo sit at the bottom.

While you play, the panel is only a picture and never takes the mouse, so brushing is not affected. Press
<kbd>F2</kbd> to use it, and <kbd>F2</kbd>, <kbd>Esc</kbd> or the mouse's Back button to go back to the world. Picking
a tool also sends you back. With a Shaper card open you can click it straight away. Change the key on Kiln's **Keys**
page (**Shaper: use the side panel**). <kbd>Shift</kbd>+<kbd>F2</kbd> shows or hides the panel, the same switch as
**Settings → Display → Side panel** (rebind it as **Shaper: show or hide the side panel**). A pick on the panel is the same as a pick on the ring, and the ring's picks show on the
panel. The arrow at the top folds it to a small tab at the edge, and Shaper remembers that. Turn it off or move
it to the left edge under **Settings → Display → Side panel**.

### Copy and paste

<p align="center"><img src="docs/readme/copy-and-paste.webp" alt="A cottage is copied from one hill and its copy appears in green on the next" width="100%"></p>

Copy or cut the marked area, objects included (furniture, props, stations, chests, trees, bushes, rocks and pickups,
each at its own spot, turn and size), and paste it anywhere: it follows your crosshair, a click shows it in
place, and a second click or <kbd>Enter</kbd> makes it. <kbd>R</kbd> turns it, <kbd>M</kbd> mirrors it, and Q with the
wheel lifts or lowers it. **Repeat** stacks copies in a row, **Move** moves the area in one step, and *Keep existing
blocks* pastes without overwriting.

**Fitting a build to a slope.** In **Copy & Paste**, turn on **Fit build to site** or use `//paste site=yes`.
Mark which rooms and doorways to clear and which floor cells need support. Choose a material and a maximum
drop for the columns. By default, empty space outside the building leaves the hillside alone.

The preview marks additions, clearances, supports and blocked cells. Check the footprint, material cost,
longest drop, unsupported areas and nearby props before you confirm. The panel explains any refusal.
See [Site placement](docs/SITE-PLACEMENT.md) for `//site` commands and saved settings.

### Blueprints

<p align="center"><img src="docs/readme/blueprints.webp" alt="Saved builds glow on pedestals in a hall, ready to be placed" width="100%"></p>

Save a build as a **Blueprint** and place it again in any world. The Blueprints card shows the ones on your PC, your
copies on the server and the server's own library, with pictures and search. **Place it** puts one in your hands like
a paste. Admins look after the server's library, and every builder can place its Blueprints. **Data pack** exports a
Blueprint for a [Kiln data pack](https://github.com/frostdev-ops/kiln/blob/main/docs/kiln/modding/data-packs.md).
**Browse [Crucible](https://frostdev.io/kiln/crucible/blueprints)** from Blueprints. Page through results,
look up a code or narrow the list by tag or builder. Check the source, author, dimensions, terrain and props
before you choose a build. Guests with browsing access can inspect builds even without placement rights.

Shaper reuses a local copy of the same version. A different version or local edit gives you a choice to keep,
update or save a separate copy. You can reopen a saved Blueprint offline with its credits. Share by link
straight away, or sign in to list it for everyone.

<sub>The pictures in this README are art, not in-game screenshots.</sub>

### And more

<table>
<tr>
<td width="50%" valign="top"><b>Props.</b> Place furniture, lights and decorations from a picture grid, exactly where
you want them, even in the air. Move, turn, copy or remove the ones in your area. <b>Pick one up or copy it by
hand</b> and put it down like a new prop, or aim at one and <b>place more</b> of it. Place the hammer's pieces in the
air, build them in any ground material, and see the game's invisible walls.</td>
<td width="50%" valign="top"><b>Zones.</b> Mark a box, ball or cylinder, or a Flame Altar's area, with its own
rules: no building, no ground changes, no gliding, no respawning, or visit without taking. <b>Architect altars</b> can
stay out of the altar count, be hidden from other players, or be closed to fast travel.</td>
</tr>
<tr>
<td valign="top"><b>Loot chests.</b> Turn a chest into a loot chest with its own look, loot, level, slots, highest
rarity and refill time, and optionally a lock that asks for an item.</td>
<td valign="top"><b>Tool tuning.</b> Bigger pickaxe holes, stronger rakes and overgrowth and decay tools, mining any
material and building in the shroud, for the whole server or per tier of players. 22 bigger building pieces (2, 3
and 4 times the size) join the game's hammer.</td>
</tr>
<tr>
<td valign="top"><b>Undo and history.</b> Every change is one step in your own history. <kbd>Ctrl</kbd>+<kbd>Z</kbd>
undoes it, <kbd>Ctrl</kbd>+<kbd>Y</kbd> redoes it, and the History card goes back to any earlier change. Undo leaves
alone what someone else changed since.</td>
<td valign="top"><b>Kept or temporary.</b> Changes stay in the world by default. Tick <b>Temporary</b> and a change
goes away at the next restart: good for trying things out or for an event.</td>
</tr>
</table>

<p align="center"><img src="docs/readme/divider.svg" alt="" width="100%"></p>

## Get started in 5 steps

1. **Install.** Get the [Kiln launcher](https://frostdev.io/kiln/download), then drop the `kiln-shaper-<version>.kiln`
   file from [Releases](https://github.com/frostdev-ops/kiln-shaper/releases) on it. On a server, install it on the
   server too.
2. **Turn on Shaper mode.** Type `//wand` for a **Shaper Wand**, hold it, and press <kbd>T</kbd>. The wand also marks
   areas on its own. Without the wand in your hand, <kbd>T</kbd> only shows a reminder and the game keeps the key.
3. **Mark an area.** Left click one corner, right click the opposite corner. Shift and the wheel grow or shrink it.
4. **Pick a tool.** Hold <kbd>Tab</kbd>, move towards **Fill & replace**, and let go on **Fill**. Pick a material in
   the card. The preview shows up by itself.
5. **Make the change.** Press <kbd>Enter</kbd>. <kbd>Ctrl</kbd>+<kbd>Z</kbd> undoes it. <kbd>T</kbd> leaves Shaper mode.

Prefer typing? `//set stone` does the same as steps 4 and 5. `/sh help` lists everything.

**Installing the `.kiln`.** Since 1.4.0 Kiln Shaper is one file, `kiln-shaper-<version>.kiln` (the Nexus zip holds just
that file). Double-click it, drag it onto the Kiln launcher, or pick it with **Add mods**. Without the launcher, copy it
into `kiln/mods/` on the server or in your game. To update, install the new `.kiln` the same way, or replace the old
file: don't keep two versions side by side. If you copied 1.3.x or earlier in by hand, delete its `kiln-shaper` folder
from `kiln/mods/` (a folder wins over a `.kiln` with the same id). Your settings and saved Blueprints live outside the
mod and are kept.

<table>
<tr><td width="50%"><img src="docs/readme/guide-1-wand.webp" alt="Step 1: type /sh wand for a Shaper Wand, hold it, then press T for Shaper mode"></td><td width="50%"><img src="docs/readme/guide-2-mark-an-area.webp" alt="Step 2: left click corner 1, right click the opposite corner; Shift and the wheel grow or shrink the area"></td></tr>
<tr><td><img src="docs/readme/guide-3-pick-a-tool.webp" alt="Step 3: hold Tab for the tool ring, move towards a tool and let go"></td><td><img src="docs/readme/guide-4-preview-and-enter.webp" alt="Step 4: pick a material, the preview builds by itself, Enter makes the change and Esc steps back"></td></tr>
<tr><td><img src="docs/readme/guide-5-undo.webp" alt="Step 5: Ctrl+Z undoes, Ctrl+Y redoes, //undo does the same from chat"></td><td><img src="docs/readme/guide-6-copy-paste-blueprint.webp" alt="Bonus: Ctrl+C copies, R and M turn or mirror, Ctrl+V pastes with a preview, Enter places it, //bp save keeps it as a Blueprint"></td></tr>
</table>

## Keys and mouse

**Change a shortcut** on Kiln's **Keys** page. Find Kiln Shaper, select an action and press the new key
or wheel combination. You can add keyboard shortcuts for primary and secondary clicks. The original mouse
buttons still work. Shaper's tool shortcuts are active only in Shaper mode.

**In Shaper mode** the default shortcuts are

| Input | Does |
|---|---|
| Left click / right click | Corner 1 / corner 2. With a tool picked: use it (place a shape or a paste; hold for brushes) |
| Middle click | Sample the aimed terrain or building material into **Paint**. Rebind it on Kiln's Keys page. |
| Wheel | Push or pull the side of the area you look at. With no area, or aiming at the sky: move the aim point nearer or farther (2 to 64 m) |
| <kbd>Shift</kbd> + wheel | Grow or shrink the area on every side (a brush: its size) |
| <kbd>Q</kbd> + wheel | Move the area up or down (a paste, brush or prop: its height) |
| <kbd>Alt</kbd> + wheel | A brush's strength |
| <kbd>Ctrl</kbd> + wheel | The next or previous tool of the same job |
| Hold <kbd>Tab</kbd> | The tool ring: move towards a job, let go on a tool, or on a group to open it. A quick tap keeps the ring open for clicks |
| <kbd>1</kbd> to <kbd>8</kbd> | Open a job's card (while the panel is open; each ring slice shows its job's number), also with a group open |
| <kbd>G</kbd> | Open the current tool's settings without holding Tab; press again, or click Back to world, to keep working |
| <kbd>Enter</kbd> / Return | Confirm a waiting preview. With nothing pending, open the game's chat without leaving Shaper mode |
| <kbd>Esc</kbd> | Step back (in the ring and cards the mouse's Back button does too): from an open group back to its job's groups, put the tool down, drop the preview, close the panel, clear the area. With nothing left to close, it goes to the game; <kbd>T</kbd> leaves Shaper mode |
| <kbd>Delete</kbd> | Clear the area to air, objects included (preview first, then <kbd>Enter</kbd>) |
| <kbd>Ctrl</kbd>+<kbd>C</kbd> / <kbd>Ctrl</kbd>+<kbd>X</kbd> / <kbd>Ctrl</kbd>+<kbd>V</kbd> | Copy / cut / paste |
| <kbd>R</kbd> / <kbd>M</kbd> | Turn what you copied a quarter turn / mirror it (east–west, then north–south). With the Wedge aimed, <kbd>R</kbd> turns its low side |
| <kbd>Ctrl</kbd>+<kbd>Z</kbd> / <kbd>Ctrl</kbd>+<kbd>Y</kbd> | Undo / redo your own changes |
| <kbd>F2</kbd> | Use the [side panel](#the-side-panel) with the mouse; <kbd>F2</kbd> or <kbd>Esc</kbd> goes back to the world |
| <kbd>Shift</kbd>+<kbd>F2</kbd> | Show or hide the [side panel](#the-side-panel) |

A job's tools open in a curved band just outside its slice of the ring. The ready tool has a gold mark and a short
confirmation when you pick it. The band unfolds smoothly; a fast Tab flick still picks immediately. The badge shows what
is actually armed and its live settings; the small strip above the hotbar keeps **G · Tool settings** in reach. Use
sliders, arrows, edge chips and material pictures in the settings. No key needs to stay held. Tab is for picking tools.

**World tools** (Loot chests, Zones, Tool tuning and Settings) live in their own card beside the ring and in each tool
card, not under the ring. First-use tips stay inside those cards: **Got it** dismisses them, and picking a tool retires
those tips automatically for your local player. Cards stay readable with Kiln's see-through look without blurring the
world; the selection's blue outline returns when you close the UI.

The outer band shows a job's tools, with no More wedge and no third ring. Three jobs show groups there first, and
opening a group shows its tools in the same band in place of the groups: **Fill & replace** has **Fill & clear** and
**Walls & floors** (separate tools for the whole area, or for only part of it), **Shapes** has **Solids** and
**Rooms**, and **Ground** has **Brushes** and **Area**. Inside Ground's groups the tiles drop the kind (**Raise**,
**Lower**, **Smooth**, **Level**) and the middle of the ring names it (GROUND · AREA); everywhere else the tools keep
their full names, such as **Raise area**. To go back to the groups, pick the **Back** tile at the start of the band or
press <kbd>Esc</kbd> (the mouse's Back button, a controller's B). Letting go of Tab on a job's slice still picks its
first tool. With the ring open, the mouse wheel (a controller's LB and RB) moves along the band, and a click, letting go
of Tab, or A picks what is lit. The other jobs show all their tools at once. Letting go of Tab in a gap leaves your current tool unchanged. The Area job's
slice is called **MARK AREA**; its card is still **Area**, as it also resizes and moves the area.

The ring, its tool band, the strip, the badge, the hints, Plan View's bar and the names and labels on Shaper's cards
follow Shaper's own **Text size** (Settings → Display: **Same as Kiln**, the default, or 80% to 140%), so you can make
Shaper's text bigger without changing the rest of Kiln. Kiln's own buttons, switches and notes on the cards keep Kiln's
Text size. At a bigger size the ring gets a little smaller to leave the taller rows room. Tool names
never get smaller to fit: in a tight tile the picture gets smaller
first, then the name takes two lines, then the small line under the name (such as "Brush") is left out, and only then
is a long name shortened with "…". The middle of the ring always shows the full name of the tool under the pointer.

The larger cards have focused pages at the top (a choice menu in narrow cards). **Props** separates choosing a prop,
its position and turn, moving or copying existing props, and the hammer. **Loot chests** separates Look, Loot,
Lock & refill, and Saved chests. **Zones** separates rules, the world list, and Flame Altars. Preview buttons come
before the details; Enter applies the preview, not choices changed afterwards. **Tool tuning** keeps tool values
separate from bigger hammer pieces. **Settings** has Display, Saving & undo, and Kept areas pages. At a large UI scale
on a small screen, **World tools** becomes a choice menu, **Area** separates marking from resizing, and **Blueprints**
has Browse, Find & add, and Save Blueprint pages. The Apply, Back and Undo buttons stay below the scrolling contents.
Zones also separates Area & name, Rules, and Allowed groups in compact cards, so its switches stay reachable.
History uses **Applied** for changes that have not been undone; this is separate from Settings' kept save areas.

**Remove only one material:** choose **Replace**, pick the material in **Change**, then pick **Air (empty)** in
**Into** (beside Water under All materials). The preview shows what will be removed; Enter makes the change.
Fill can use Air too, to empty the whole marked area. Air is a picture tile, not a typed material number.

Movement, the camera, jumping and the glider keep working. The hotbar doesn't scroll and the bow isn't drawn while
Shaper mode is on. With a controller, LB and RB switch tools in the card and B steps back.

A prop preview outlines the actual model at the selected size and angle. If Kiln cannot read the model, a diamond
marks its placement point. Copy includes objects whose placement points are inside the selection. If a large piece
reaches in from outside, Shaper can now warn you using the model bounds, or the collision bounds on a dedicated
server. Extend the selection to the placement point to include the piece.

**With the Props tool out** in Shaper mode (a prop chosen, an object in your hands, or the Props tab open), aiming at
an object shows its name in the hint row:

| Input | Does |
|---|---|
| <kbd>F</kbd> | Pick the object up. It follows your aim like a new prop: the same grid, surface snap, lift (<kbd>Q</kbd> + wheel) and turning (the Props tab's sliders) |
| <kbd>C</kbd> | Copy it: the same, but the original stays and you place a copy at the same size and turn |
| <kbd>E</kbd> | Place more: the object's kind and size go into the placement tool, like an eyedropper |
| Left click | See it where you aim (a preview). <kbd>Shift</kbd> + left click on a copy keeps copying after it is placed |
| <kbd>Enter</kbd> | Put it down there (one undo step) |
| <kbd>Esc</kbd> | Put it back: it never moved |

<kbd>F</kbd>, <kbd>C</kbd> and <kbd>E</kbd> are Shaper's only while the Props tool is out; the rest of the time they are
the game's (take all, sneak, use). Change them on the Keys page of Kiln's menu. Flame Altars and protected objects
can't be picked up, and the hint says why. Until Kiln can move an object in place, putting one down places a fresh one
and removes the old one, so only an object with nothing inside and no settings can be picked up; anything else says why
(a chest with items also gives the typed command that moves it anyway). Copying works on anything the Props tab can copy.

**Holding the Shaper Wand** (no Shaper mode needed): left click sets corner 1, right click corner 2, and
<kbd>Shift</kbd> + wheel grows or shrinks the area. Everything else goes to the game as usual. The area, its corners and
its points show in Shaper mode, and outside it only while you hold the wand (Plan View draws its own).

**Area shapes** (the MARK AREA tiles on the tool ring or the Area card, or `//sel box|sphere|ellipsoid|cylinder|outline`): the
corners make the shape you picked until you pick another. A pick on the ring goes straight back to the world. Box, oval
and cylinder fill the box between the two corners. A sphere is its centre (left click) and a point on its edge (right
click): the radius is the distance between them. An outline is drawn point by point: left click adds a point,
<kbd>Shift</kbd> + left click removes the last one, right click (or a click on the first point) finishes it;
it is as tall as the points reach, and <kbd>Shift</kbd> + wheel makes it taller or shorter. Typed:
`//polygon [add [x y z]|undo|finish|clear]`. Picking a shape while an area is held turns that area into it (`keep` leaves
it as it is).

**In Curve mode** (`//sel curve`, or the Curve tile in the Area card), in Shaper mode and with the Shaper Wand alike:

| Input | Does |
|---|---|
| Left click | Add a point where you aim. A click on the first point (with three or more) closes the loop |
| Hold left click and sweep | Draw a free curve along what you aim at; it becomes points when you let go |
| Right click | Move the nearest point to where you aim |
| <kbd>Shift</kbd> + left click | Remove the last point |
| <kbd>Shift</kbd> + right click | Close the loop, or open it again |
| <kbd>Shift</kbd> + wheel | Thicker or thinner (a tube's radius, a flat curve's width) |
| <kbd>Alt</kbd> + wheel | Make the curve bigger or smaller around the point you aim at (a taper) |
| <kbd>Esc</kbd> | Leave Curve mode (in Shaper mode). The curve stays selected |

Picking another shape (`//sel box`, or another tile) leaves Curve mode too.

### Turn an object

In **Props**, open the placement or selection controls. Choose **Yaw**, **Pitch** or **Roll** and use
**Clockwise** or **Counterclockwise**. Pick 1°, 15° or 90° per click, or type an angle from 0.01° to 180°
with up to two decimal places. Steps between the 15° marks turn on **Turn freely**. Turn it off to snap
all three angles to 15° marks again. Preview the new turn before confirming it. The clipboard keeps whole
cells aligned by turning 90°, 180° or 270° in either direction.

## Commands

Every command works as `//action` and as `/sh action` (or `/shaper action`). Tab completes material and Blueprint
names. Typed changes happen at once, like WorldEdit, and <kbd>Ctrl</kbd>+<kbd>Z</kbd> or `//undo` takes them back.
`/sh help` lists the groups you may use; `/sh help <group>` or `/sh help <action>` tells you more.

**Materials** are the game's names in lower case, with `_` for spaces: `stone`, `desert_sand`, `stone_block`, `air`.
A mix gives weights: `stone:3,dirt:1`. **Masks** pick which cells change: `mask=surface`, `mask=solid`, `mask=air`,
`mask=ground`, `mask=blocks` or materials, joined with commas. **Switches:** `-t` temporary, `-k` kept, `-p` include
protected things (admins), `-r` props give their item back when taken apart.

**Remove floating terrain fragments without smoothing:** select the affected spot and the air above it, open
**Ground → Whole area → Smooth area**, and turn on **Clear floating bits only**. Preview and apply it as usual;
**Undo** takes it back. Commands also work: `//smooth fragments=yes` or `/sh smooth fragments=yes`.
This only clears detached components whose cells all have fill 1–40, and resets the material left on empty cells: an
empty cell right above ground takes that ground's material (as the game leaves it), and a material on an empty cell that
touches nothing is cleared. It changes no fill of connected ground, leaves buildings unchanged, and keeps anything that
reaches the edge of the read area because its support is unknown.
No material or strength is needed. Dig, Smooth and Level brushes, plus the area Smooth and Level tools, also
clear these fragments from their result, and leave the cells they empty as the game does: fill 0, keeping the
ground's material where it still touches ground (the empty cell right above ground carries that ground's material). Raise preserves low-fill cells so weak dabs can build terrain up gradually.

| Group | Commands |
|---|---|
| **Select** | `//pos1 [x y z]` · `//pos2 [x y z]` · `//sel [clear\|box\|sphere\|ellipsoid\|cylinder\|outline\|curve [round\|flat]] [keep]` · `//polygon [add [x y z]\|undo\|finish\|clear]` · `//curve [add [x y z]\|undo\|move [x y z]\|close\|open\|round\|flat\|thicker\|thinner\|clear] [radius=] [width=] [height=] [size=]` · `//wand [mode\|off]` · `//expand <cells> [up\|down\|north\|south\|east\|west\|all]` · `//contract <cells> [direction\|all]` · `//shift <cells> [direction]` |
| **Fill and shape** | `//set <material or mix> [mask=...]` (`//set air` removes objects too: `[props=no]` keeps them, `[confirm]` removes chests with items) · `//replace <from material> <material or mix or water>` · `//fill <material> <radius> [depth]` (the hole around you) · `//walls <material>` · `//outline <material>` · `//floor <material>` · `//ceiling <material>` · `//overlay <material>` · `//hollow [wall thickness]` · `//tapestry <material> [from=<material>]` |
| | Shapes, in your area or `radius` around its middle: `//sphere <material> [radius]` · `//hollowsphere <material> [radius] [thickness=]` · `//ellipsoid`, `//cyl`, `//cone`, `//pyramid <material> [radius] [height]` · `//wedge <material> [radius] [height] [facing=n\|e\|s\|w] [angle=free\|15\|30\|45\|60]` · `//arch <material> [radius] [height] [thickness=]` · `//line <material> [thickness=]` · `//masonry <material> [solid\|walls\|floor\|round\|roundwalls\|roundfloor]` |
| | Ground: `//excavate [ground\|blocks\|all] [props=no] [confirm]` (all: objects too) · `//smooth [strength 0.01-1]` · `//flatten [height]` · `//raise [cells]` · `//lower [cells]` |
| | Water: `//set water` (your area) · `//replace <from material> water` (only that material) · `//fill water [radius] [depth]` (the hole around you; radius 8 if you leave it out) · `//drain [radius]` (your area, or a circle around you; radius up to 63 at the default water height of 128). `//set air` leaves water alone: use `//drain` |
| **Brushes** | `//brush <add\|dig\|smooth\|paint\|flatten\|replace> <size> [strength 0-1] [material] [from=<material>] [edge=firm\|fading\|soft]` |
| **Clipboard** | `//copy [props=no]` · `//cut [props=no] [confirm]` · `//paste [merge=yes] [air=yes] [props=no] [site=yes] [at=x,y,z] [dx= dy= dz=]` · `//site <status\|auto\|clear\|support\|drop\|material\|replacebuildings\|reset\|export\|import>` · `//rotate <90\|180\|270>` · `//flip [east-west\|north-south\|up-down]` · `//stack <count> [direction]` · `//move <cells> [direction] [confirm]` |
| **Blueprints** | `//bp list` · `//bp save <name> [terrain=no] [props=no]` · `//bp load <name>` · `//bp paste <name>` · `//bp pull <name> [library]` (copy to your PC) · `/sh share.library list\|save\|delete\|pull <name> [confirm]` (the server library). `//blueprint` and `//schem` work too |
| **Props** | `//prop-place` · `//prop-move [confirm]` · `//prop-rotate [confirm]` · `//prop-duplicate` · `//prop-delete [confirm]` · `//props-select` · `//props-walls`. Move, turn, copy and remove work on every object, trees and stations too. The Props card is the easy way, and <kbd>F</kbd> / <kbd>C</kbd> / <kbd>E</kbd> pick up, copy and place more by hand (Keys and mouse) |
| **Zones** | `//zone action=set\|edit\|remove key=<name> source=selection\|altar noBuilding=on noTerraforming=on noGlider=on noRespawn=on visitorsOnly=on groups=<a;b>` · `//altar uncounted=on hidden=on noTeleport=on` (aim at a Flame Altar). Add `confirm` to apply |
| **History** | `//undo [steps]` · `//redo [steps]` · `//history [offset=<n>]` · `/sh cancel` (stop a running change) |
| **Chests** | `//chest action=place\|apply\|edit\|clear loot=<choice> [look=<choice>]`. The Loot chests card is the easy way |
| **Tuning** | `//tuning tier=server\|admin\|trusted\|builder\|limited field=<setting> value=<value> [confirm]` · `/sh tuning.get [tier=...]` |
| **Settings** | `//kept` (areas kept in the save) · `//release <area number\|selection>` |

## For server owners

**Install** Kiln 0.2.0-dev.33.7 or newer and Kiln Shaper on the server and in every player's game. A player who joins
without it is told what's missing, and the launcher offers the server's mods. A host has every part of Shaper.

**Survival building.** Set `requireMaterials` in `kiln/config/kiln-shaper-server.json` to `true` to check each
player's unlocks before charging for building or painting. The player needs the stock in their bag or linked Magic
chests. If the server cannot verify an unlock, the edit stops before taking any materials. Clearing to air gives
nothing back. Creative mode stays free. Set `adminsBuildFree` to `true` to exempt players with `shaper.admin`.

**Who may use it.** The host and Kiln admins can use everything. Give other players the nodes in
`kiln/config/permissions.json` ([Kiln's permissions](https://github.com/frostdev-ops/kiln/blob/main/docs/kiln/permissions.md)):

| Node | Lets a player |
|---|---|
| `shaper.use` | Use Kiln Shaper at all (outside bases) |
| `shaper.bases` | Change things inside bases they may build in |
| `shaper.props` | Place, move and remove props |
| `shaper.props.refund` | Have props they place give their item back when taken apart |
| `shaper.schematics.import` | Bring Blueprints from their PC to the server |
| `shaper.schematics.server` | Add and remove Blueprints in the server's library, and see it in the panel |
| `shaper.share` | Share Blueprints on [Crucible](https://frostdev.io/kiln/crucible/blueprints) |
| `shaper.chests` · `shaper.zones` · `shaper.tuning` | Set up loot chests, zones, tool tuning (their tier needs the tab too) |
| `shaper.water.fill` · `shaper.water.drain` | Add water (`//set water`, `//fill water`, `//replace <material> water`), take it away (`//drain`). `shaper.water.*` gives both. Without them, help and Tab leave water out and the panel greys it |
| `shaper.admin` | Everything: any base, protected things, the admin limits |

```jsonc
"groups": { "builders": { "admin": false, "inherits": ["default"], "nodes": ["shaper.use", "shaper.bases", "shaper.props"] } }
```

**Limits.** Each player gets one of four tiers in `kiln/config/kiln-shaper-server.json`. `shaper.admin` gets
**admin**; the `groups` list maps permission groups to a tier (`"groups": ["builders=trusted"]`, first match wins);
everyone else gets **builder**.

| Tier | Largest area (cells) | Changes a minute | Brush dabs a second | Water columns an edit | Water height (cells) | Water columns a tick | Other defaults |
|---|---|---|---|---|---|---|---|
| admin | no limit | no limit | no limit | no limit | no limit | 64 | every tab |
| trusted | no limit | 120 | 20 | no limit | no limit | 32 | |
| builder | no limit | 60 | 10 | no limit | no limit | 16 | |
| limited | no limit | 20 | 5 | no limit | no limit | 8 | own bases only, no props, no Blueprint imports |

**There is no size limit by default.** Set `maxSelectionCells` on a tier to cap the cells one change may touch (a
server whose file already has a number keeps it). A very big edit can run for a long time, use a lot of memory, and
stall or crash the server or a player's game: if you'd rather nobody tried, set a limit. Each tier also has
`maxPropsPerEdit` (the most objects one change may place, move or remove, `//set air`, Clear, cut and paste included),
`ownBasesOnly`, `noProps`, `noSchematicImport` and `tabs` (all tiers but admin leave out Chests, Zones and Tuning). A
cell is a 0.5 m cube. `waterColumnsPerEdit` is how many 0.5 m squares of water one water edit may fill or drain, and
`waterMaxHeight` how many cells tall (it also caps `//drain`'s radius and `//fill water`'s depth). For every one of
these, 0 means no limit, and 0 is the default. Kiln sets no water limits of its own, so these are where you set them.
`waterColumnsPerStep` (1 to 256) is how many columns the server pours or drains each tick: Kiln reads each column over
its height before and after it writes, so a bigger number finishes a big water edit sooner but makes each server tick
longer. The defaults keep a tick's water work small. `//drain` works in layers 4 m (8 cells) tall, from the top layer
down, and skips the layers above the water after reading where the water starts in each column. A layer is cheaper
than a whole column, so a drain takes more of them each tick, as many as cost the server what `waterColumnsPerStep`
whole columns would: a tick's work stays the same, and a drain takes about as long as before (less when there is air
over the water, up to about half as long again when every layer holds water). An area up to 8 cells tall drains in one
layer, exactly as before. Filling (`//set water`, `//fill water`, Replace into Water and the panel's pour) uses the
same layers and tick budget in the opposite order: the lowest layer across the area first, then the next one up.
Layers known to be solid are skipped. Counts still show distinct columns and all the water poured, and it is one undo
step even when the area takes many layers.

**Config files** (in `kiln/config/`; the Kiln Launcher's Configs window edits them too):

| File | Setting | Default |
|---|---|---|
| `kiln-shaper-server.json` | `temporaryByDefault`: new changes go at the next restart | `false` |
| | `allowPastedChestLoot` lets the game roll fresh loot in new copies of world loot chests | `false` |
| | `historyEntries` / `historyCells`: undo history kept per player (the newest change always stays undoable, however big) | 64 / 25,165,824 |
| | `editPartCells`: how many cells a very big edit reads at a time (32,768 to 67,108,864) | 4,194,304 |
| | `previewFaces`: the most faces one preview sends | 50,000 |
| | `schematicMemoryMiB`: memory for Blueprints players send, all together | 256 |
| | `unsafeProps`: more props to leave out of the picker | empty |
| | `tuning`: tool sizes and switches for the server, with overrides per tier | all 1, off |
| `kiln-shaper-client.json` | `airDistance`: how far the aim point sits in the air (m) | 8 |
| | `snapToFace`: clicks pick the cell in front of the face you look at | `false` |
| | `showHud`: the Shaper line in Shaper mode | `true` |
| | `fallbackFaceBudget`: preview detail where see-through faces aren't available | 2,000 |

Pasting, stacking, placing or duplicating a world loot chest skips its first loot roll by default.
Allowing the roll does not guarantee items. Some copied chests have no link to a loot source.
This setting never copies the original inventory and leaves ordinary storage alone.

The server library lives in `kiln/data/kiln-shaper/schematics/`, and each player's own Blueprints in
`kiln/config/kiln-shaper/schematics/` on their PC (a launcher profile with its own folders uses those instead).

**Kilnwarden.** A Kiln Shaper page for the [Kilnwarden](https://www.nexusmods.com/enshrouded/mods/419) web admin panel
(who may use Shaper, each group's tier, tier limits, tool tuning) comes in its next update. Until then, edit the files.

## Safety

- **A preview changes nothing.** It only reads the world. A change happens when you press <kbd>Enter</kbd>, click a
  placed shape or paste again, hold a brush, or type a command.
- **Undo** puts back what Shaper changed, one change at a time, and leaves alone any cell someone changed since.
- **Protected things stay.** Flame Altars and chests with items in them stop a change that would remove them. Copies
  and Blueprints leave altars out. An admin can tick *Include protected objects* (or type `-p`) for one change; even
  then, a chest or station with items stays unless the command also says `confirm`, and Flame Altars always stay.
- **What a change leaves, it says.** Objects with special settings (a loot chest's settings, say), objects Shaper can't
  place again at their size, and spawn points, zones and other things the world runs on stay where they are.
- **Bases and zones.** Changing a base needs `shaper.bases` and a base you may build in (admins: any base); a tier
  with `ownBasesOnly` works only inside such bases. Zones stop everyone but the groups you name and a world's host.
- **Water goes only where you may build.** Each column is checked as it is written, with a cell around it: Shaper
  writes no water into a base you can't build in or a protected area (admins: unless they use `-p`). After that it
  flows like the game's own water.
- **The server decides.** Your game only asks; the server checks your rights and limits before anything changes, and
  big changes run a slice at a time so the server keeps up. `/sh cancel` stops one and puts back what it did. Water
  is the exception: canceling keeps the water already poured or drained, as one step `//undo` can take back.

## Known limits

- **Water flows.** `//undo` takes back the water that is still where it was put, and puts drained water back where
  nothing has refilled it since; it says so when some had flowed or drained away. A server with undo turned off
  (`historyEntries` 0) asks you to type `confirm` first. Water outside bases and kept areas is gone after a restart
  when the change was temporary; inside them the game saves it anyway.
- **Water editing depends on the server's game build.** On a game build where Kiln can't edit water, Shaper says
  "Water editing isn't available on this server's game build."
- **Brush history.** A held stroke in Shaper mode or with the Shaper Brush uses one undo step on worlds with
  build transactions. Switching brush kind, **Kept** or **Temporary**, or **Include protected objects** starts
  a new step. Canceling, starting another edit, using history, disconnecting or stopping the server closes the stroke.
  A typed `//brush ... at=x,y,z` dab without a stroke ID gets its own step. Worlds without build transactions
  also record each dab separately. Survival material costs disable undo and redo while active.
- **Resized props after a restart** show at their size, but the game gives them their normal size to bump into.
- **Picking an object up by hand places a fresh one.** Kiln can't move an object in place yet (the game builds a fixed
  object's collision once), so putting one down removes it and places a new one in one undo step. An object with items,
  loot chest settings, altar settings or a hold can't be picked up; the hint and the Props tab say why. When Kiln can,
  Shaper will move them in place.
- **The aimed object's name** shows up to a second after you aim at it (it rides on the once-a-second wall check), and
  the server finds the object nearest the point you aim at, within 2 m of it.
- **A prop stretched unevenly** (taller than it is wide, say) can't be moved, turned or copied: it stays where it is
  (copies leave it out), and the reply says so. The game places a prop at one size. `//set air` still clears it, and
  undo brings it back unstretched.
- **Very big edits take time and memory.** There's no size limit by default, so a map-sized edit runs until it's done
  (in parts of 4,194,304 cells, the most Kiln takes at a time, all in one undo step) and can stall or crash a server or
  a game. Smoothing, flattening, raising and lowering look at their whole area at once, and so does any edit that only
  changes the surface (`mask=surface`), so they stop at about two billion cells. Clearing takes objects a few dozen a server tick, in the same undo step as the ground.
- **A chest with items needs `confirm`** to be cleared, cut or moved. Undo brings it back with its items and loot
  settings, but Shaper still asks first until a running game shows that the game doesn't also drop them on the ground.
  Without `confirm`, a chest that gets items after you typed the command stays where it is.
- **Not yet checked in a running game:** whether a removed tree grows back after a server restart, whether players
  far away still see it until they come closer, and whether undoing a cleared chest gives its items back exactly once.
- **Blueprints exported for a data pack** place their props at normal size: the game's structures keep no prop size.
- **Props keep the size they were saved at, however large.** Server owners decide who may paste Blueprints.
- **History is per session.** It is gone when the server restarts or when you leave.
- **Kept changes outside bases** show as extra Flame Altars in the game's world list. That's how the save keeps them:
  they aren't real altars. Settings lists them, and **Release** lets one go back to how the game made it.
- **Saving a Blueprint:** use **Save Blueprint** in Blueprints or Copy & Paste, give it a name, choose **Marked area**
  or **Clipboard**, toggle **Include terrain** or **Include objects** (unchecking **Include terrain** saves building blocks
  only and trims empty terrain space), then **Save to this PC**. A personal Blueprint with the same name is replaced.
  `//bp save <name> [terrain=no] [props=no]` and the server-copy **Save to this PC** action still work too.
- **Controllers** can switch tools and step back in the card; the tool ring needs a mouse.
- **Curves** hold up to 256 points. A round curve's radius goes from 0.5 to 64 cells; a flat one is 1 to 128 cells wide
  and tall, and `size=` sets a point's thickness from 10% to 400%. When your group has a selection limit, a curve far
  bigger than it is refused as you place the point that makes it so. Curve clicks, slider moves and wheel notches count
  against your brush rate.
- **Spheres, cylinders and outlines** can be spread as far as you like. When your group has a selection limit, one
  whose box holds more than four times that limit is refused before the server counts it (an outline with more than
  four corners gets a quarter of the room per four corners). A thin shape spread across a vast box takes the server a
  while to count, in the background.
- **A change looks at the whole box around a curve.** A very long curve that runs diagonally and climbs works on a big
  box though it holds few cells, so it takes longer, and with a selection limit set it can be refused as too big at
  once: split it into shorter curves. Base and kept-area checks use that box too.
- **Sweeping a free curve** reads where you aim up to 30 times a second (fewer for players with a lower brush rate),
  so sweep slowly through tight bends.
- **Zones** can be a box, a ball or a cylinder, not an oval, an outline or a curve. Props are placed at their mirrored
  spot and turn, but a lopsided object can't be truly mirrored.

## FAQ

**Do my friends need it?** Yes: everyone who joins a server with Kiln Shaper needs Kiln and the mod. Only players you
allow can use it; the rest just see the world.

**Does it work with Advanced Terrain Edit?** Both can be installed. Shaper doesn't patch the game, but ATE changes the
same building code, so if something acts up, try without one of them. ATE blueprints can't be imported.

**Does it cost materials?** By default, changes are free and give nothing back. A server can turn on
[survival building](#for-server-owners) to require unlocked materials and charge for placement and painting.

**The panel says my group can't use something.** The server's tier for you leaves that tab out, or you lack its node.
Ask the server owner.

## Troubleshooting

### <kbd>T</kbd> does nothing

Shaper mode's key works only while you hold the **Shaper Wand** (and the server lets you use Shaper). Without it you see
"Hold the Shaper Wand to use Shaper mode (type //wand to get one)" and the game gets the key. Type `//wand`, hold the wand
(it goes to your bag), then press <kbd>T</kbd>. `/sh wand mode` turns Shaper mode on without the wand, and
<kbd>T</kbd> always leaves it. If you see no reminder at all, you are not on a server that has Kiln Shaper, or it hasn't
answered yet, or you lack the `shaper.use` permission; ask the server owner.

### `//wand` does nothing

1. **Check `kiln.log` for startup and command registration.** Look for `Kiln Shaper loaded.` and the startup command
   summary line `Kiln Shaper commands: <N> registered (<M> // commands; /sh fallback available).`. If the `//` count is
   `0`, a `Kiln Shaper: //wand is taken` (or unavailable) warning appears, or `Kiln Shaper loaded.` is missing, Shaper
   did not load or `//wand` could not register.
2. **Try `/sh wand` instead.** Every Shaper action has a `/sh` fallback: type `/sh wand` for the wand item,
   `/sh wand mode` to turn Shaper mode on directly, or `/sh wand off` to turn it off.
3. **Check for typing or prefix mistakes.** Typing `/wand` (single slash) or `// wand` (space after `//`) does not
   match `//wand` and goes through to chat as ordinary text by default instead of running a command.
4. **Check for conflicting chat or command mods.** Another Kiln mod can claim `//wand` (`Kiln Shaper: //wand is taken`
   in `kiln.log`), or another chat-hooking mod or external loader can swallow `//` lines before Kiln sees them. Test
   with other chat/command mods disabled or check `kiln.log` for warnings.

<p align="center"><img src="docs/readme/divider.svg" alt="" width="100%"></p>

## How it works

Kiln Shaper is one mod with two halves. The **client half** owns Shaper mode, the aim point, the outline, previews,
the ring and card, the keys and your Blueprints on disk; the **server half** owns every change to the world. They talk
over one Kiln network channel (`kiln-shaper:main`), or directly inside a game that hosts its own world.

**Every change is a request**, from a click, a key, the panel or a typed command, and goes through one pipeline on the
server (`src/Server/RequestPipeline.cs`). It answers the first "no" in plain words: does the action exist, may the
player use Shaper (`shaper.use`), does their tier allow the action's tab, do they hold its extra node, does the action
support a preview, are props, imports, refunds and "include protected" theirs, is there an area when one is needed,
does the action's own footprint check pass, can the world be changed here, is it within the size limit, is nothing of
theirs still running, is it within the rate limit, may they build in every base it touches, and is nothing protected
in the way. Only then does the action run.

**Previews and undo come from Kiln's build journal.** An action reads the cells, plans its changes with the game-free
kernels in `core/`, and either sends the plan as preview faces (Kiln's surface mask, drawn as depth-tested faces) or
writes the same plan as one Kiln.Build job: sliced over ticks, with progress and cancel, compare-and-write (a cell that
changed since the read is left alone), and one entry in the player's own undo history. The same arguments and seed
give the same plan, so the preview is what you get.

**Actions live in a registry** (`src/Operations/OperationRegistry.cs`). At load the server finds every
`IShaperOperation` class in the mod by reflection, registers it, and gives it a `/sh` action and a `//` command; help
groups follow each action's tab. Nothing lists the actions by hand.

## Build from source

You need the .NET 10 SDK. Kiln's packages come from Kiln's public SDK feed, set in `nuget.config`
(`https://frostdev.io/kiln/downloads/0.2.0-dev.33.7/sdk/feed/index.json`); everything else from nuget.org. Run every
command from the repo's root or the named folder.

```sh
dotnet build -c Release                                            # the mod (0 warnings: warnings are errors)
(cd tests && dotnet test --blame-hang --blame-hang-timeout 60s)    # mod tests with Kiln.TestKit, one at a time
(cd core.tests && dotnet test)                                     # the game-free core's tests
dotnet build -c Release -t:KilnPack -p:KilnPackageOutputPath=dist/ # dist/kiln-shaper-<version>.kiln and its release .zip
```

The mod tests run one at a time on purpose (`tests/AssemblyInfo.cs`): they load the mod through Kiln's real loader,
which shares state across the process. No test needs the game.

## Project layout

| Path | What |
|---|---|
| `KilnShaper.csproj`, `src/KilnShaperMod.cs` | The mod and its entry point |
| `src/Server/` | The request pipeline, permissions and tiers, server settings, the Kiln.Build adapter, kept areas |
| `src/Client/` | Shaper mode, keys, aim, the HUD line, client settings |
| `src/Protocol/`, `src/CommandLine/` | The network messages and the channel; the typed command parser |
| `src/Operations/`, `src/Ops/` | The action interface and registry; selection, fill, terrain, shape, clipboard, Blueprint, brush and history actions |
| `src/Panel/`, `src/Preview/` | The tool ring, the card, the Blueprints card; preview pages and faces |
| `src/Tools/` | The Shaper Wand, typed command trees with Tab completion, material names, `//fill` |
| `src/Props/`, `src/Chests/`, `src/Zones/`, `src/Tuning/`, `src/Share/` | Props, loot chests, zones and altars, tool tuning, Blueprint files and sharing |
| `core/` | The game-free library: selections, masks, patterns, kernels, clipboard transforms, Blueprint thumbnails and headers |
| `tests/`, `core.tests/` | Mod tests (Kiln.TestKit, fakes in `tests/Fakes/`) and core tests (plain xunit) |
| `blocks/`, `icons/`, `art/` | The bigger hammer pieces, the wand's icon, the wand model's source |

## Adding an operation

Most actions are a kernel in `core/` plus a small class in `src/`. For example, a post every four cells:

```csharp
// core/Ops/EditOperations.cs: a pure function, tested in core.tests/Kernels/
public static List<CellChange> Posts(CellVolume volume, Selection selection, CellMask mask, ICellPattern pattern) =>
    Set(volume, selection, mask.And(new((_, p, _) => p.X % 4 == 0 && p.Z % 4 == 0)), pattern);
```

```csharp
// src/Ops/PostsOperation.cs (usings as in src/Ops/FillOperations.cs)
public sealed class PostsOperation : PatternKernelOperation
{
    public override string Id => "posts";
    public override string DisplayName => "Posts";
    public override string Usage => "posts <material or mix> [mask=...]";
    protected override Func<SCellVolume, CoreSel, CellMask, ICellPattern, List<SCellChange>> Kernel => EditOperations.Posts;
}
```

That's all: the registry finds the class, `//posts` and `/sh posts` exist, Tab completes the material (the usage
starts with `<material`), the help lists it under its tab's group, and the pipeline, preview and undo come from
`KernelOperation`. For other actions, derive from `ShaperOperation` and set `Tab`, `Traits` (`Edits`, `Destructive`,
`NeedsSelection`, `Props`, `Read`...), `PermissionNode` and `Footprint`; write only through `OperationContext.World`,
and change nothing when `PreviewOnly` is set. To show it in the panel, add a variant to `src/Panel/ShaperJobs.cs`.
Write the test first: kernels against fixed cell arrays, actions against the fakes.

## Kiln APIs used

| Kiln | For |
|---|---|
| `Kiln.Build`: `BeginTransaction`, `StartJob`, `Undo`/`Redo`/`History`, `Surface`, `PlaceProp`, `Release` | Every world change, its undo entry, previews, props, kept areas |
| `Kiln.Water`: `Fill`, `Clear`, `Column`, `WaterOptions.ColumnsPerStep` | `//set water`, `//fill water`, `//drain` (top down, reading where the water starts), in the same undo entry as the rest, at the tier's pace |
| `BuildOptions.Scale`, `Build.PropScaleAvailable` | Props placed again at their size: moved, turned, copied, pasted, from Blueprints |
| `LootChests.SetPolicy` / `ClearPolicy` | Loot chest settings in the undo history, in the same step as the chest |
| `Arg.Suggest` (Kiln.Chat) | Tab completion that reads the names when you type: materials, your Blueprints, `water` |
| `GameInput.HeldItem` (Kiln.Client) | Whether the Shaper Wand or Brush is in your hand, read by your game |
| `ToolInput` (Kiln.Client) | Shaper mode and the wand: the mouse, the wheel and keys held back from the game |
| `Render.CreateFaces`, `Crosshair`, `Render.Camera`, `Hud` | Preview faces, the aim point, the HUD line and toasts |
| `Ui` with UiKit, `KeyBindings`, `KeyInput` | The ring, the card, the <kbd>T</kbd> key, number keys |
| `Network.Channel`, `Commands` (`//` names), `Chat`, `Permissions`, `Config` | Requests and results, commands with Tab completion, nodes, settings files |
| `Bases.MayBuild`, `Build.Bases`, `Items`, `Blocks` | Base rights, protected objects, the Shaper Wand item |
| `BuildCursor`, `HammerMaterials`, `ScaledShapes` | Free hammer placement, hammer material, the bigger pieces |
| `LootChests`, `RuleZones`, `AltarClasses`, `Rules` | Loot chests, zones, Architect altars, tool tuning |

Shaper 1.4.0 needs Kiln 0.2.0-dev.32.23 (mod API 0.2.47): it ships as a `.kiln` package, and Kiln's Blueprint files
no longer have a cell cap. Shaper 1.2.0 needed Kiln 0.2.0-dev.32.18. `BuildPatchSet`, `Build.ApplyPatches`, `Build.ReadInto`, `Build.TryRemoveProp`,
`BuildOptions.KeepFilledContainers` and `TemplateInfo.Family` are new in that release; `Kiln.Water`,
`BuildOptions.Scale`, `LootChests.SetPolicy`, `Arg.Suggest` and `GameInput.HeldItem` came in 0.2.0-dev.32.17; the rest
has been in Kiln since 0.2.0-dev.32.16. See the
[Kiln API reference](https://frostdev.io/kiln/api/).

<p align="center"><img src="docs/readme/divider.svg" alt="" width="100%"></p>

## Community

Get help, show what you built and follow new releases on the [Kiln Discord](https://discord.gg/7pjr8SMTfU). Bugs
and ideas are welcome on [GitHub Issues](https://github.com/frostdev-ops/kiln-shaper/issues) too.

## Support

[![Support Kiln and our mods on Ko-fi](https://frostdev.io/kiln/support/ko-fi-banner.png)](https://ko-fi.com/frostdev_ops)

Kiln and our mods are free. If Kiln Shaper helps you build, you can support us on [Ko-fi](https://ko-fi.com/frostdev_ops).

## Licence and credits

MIT, see [LICENSE](LICENSE).

Inspired by **WorldEdit** for Minecraft (EngineHub) and **Advanced Terrain Edit** for Enshrouded
([Nexus Mods, mod 206](https://www.nexusmods.com/enshrouded/mods/206)), whose tools showed what players want from a
world editor.

Enshrouded is a trademark of Keen Games GmbH. Kiln Shaper is unofficial and not affiliated with Keen Games.
