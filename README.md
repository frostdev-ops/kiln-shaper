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

<p align="center"><sub>Kiln Shaper is a <a href="https://github.com/frostdev-ops/kiln">Kiln</a> mod for single player, co-op and dedicated servers. What changed: <a href="CHANGELOG.md">CHANGELOG</a>.</sub></p>

<p align="center"><img src="docs/readme/divider.svg" alt="" width="100%"></p>

## What you can do

Kiln Shaper brings the tools players know from WorldEdit in Minecraft and Advanced Terrain Edit in Enshrouded. It doesn't
patch the game: every change goes through Kiln. Take the Shaper Wand in hand, press <kbd>T</kbd>, and the world is yours
to shape.

### Select, fill and shape

<p align="center"><img src="docs/readme/select-and-fill.webp" alt="A builder marks a box over a broken castle wall with the Shaper Wand; the new wall shows in green before it is made" width="100%"></p>

- **Mark an area** with two clicks: a box, a ball, an oval or a cylinder. Or draw an outline or a curve point by point.
- **Fill it** with any material or a mix, swap one material for another, build walls, a floor, a ceiling or a hollow
  shell, lay a layer on top, recolour it, clear it out, or take only its objects away.
- **Build shapes:** balls, ovals, cylinders, cones, pyramids, wedges, arches, thick lines and whole rooms.
- **Shape the ground:** smooth, level, raise or lower it, lay a path along a curve, or clear a cube where you aim.
- **Pour and drain water.** It's the game's own water, so it flows.

You see every change before you make it. **Green** is added, **red** is removed, **blue** is recoloured, and **yellow**
is where a paste meets what is already there. <kbd>Enter</kbd> makes the change, <kbd>Esc</kbd> steps back.

### Brushes

Hold left click and paint on the ground: **Raise, Dig, Smooth, Level, Paint** and **Swap material**, at any size, with a
firm, fading or soft edge. [More about brushes](#brushes-and-materials).

### Copy and paste

<p align="center"><img src="docs/readme/copy-and-paste.webp" alt="A cottage is copied from one hill and its copy appears in green on the next" width="100%"></p>

Copy or cut an area with everything in it: ground, blocks, furniture, stations, chests, trees, bushes, rocks and
pickups. Turn it, mirror it, lift it and paste it anywhere. **Repeat** puts copies in a row, and **Move** moves the area
in one step. On a slope, **Fit it to the ground** gives the build supports and [clears only what you
choose](#copying-pasting-and-moving).

### Blueprints

<p align="center"><img src="docs/readme/blueprints.webp" alt="Saved builds glow on pedestals in a hall, ready to be placed" width="100%"></p>

Save a build as a **Blueprint** and place it again in any world. One card shows the Blueprints on your PC, your copies on
the server, the server's own library and [Crucible](https://frostdev.io/kiln/crucible/blueprints), where players share
their builds. [More about Blueprints](#saving-and-sharing-blueprints).

<sub>The pictures in this README are art, not in-game screenshots.</sub>

### And more

<table>
<tr>
<td width="50%" valign="top"><b>Props.</b> Place furniture, lights and decorations from a picture grid, exactly where
you want them, even in the air. Pick one up or copy it by hand, or place more of the one you aim at. Place the hammer's
pieces in the air, build them in any ground material, and put up invisible walls, floors and roofs in your own sizes, or
a whole row of props along a line you draw.</td>
<td width="50%" valign="top"><b>Zones.</b> Give a box, a ball, a cylinder or a Flame Altar's area its own rules: no
building, no ground changes, no gliding, no respawning, or visitors who can't take things. <b>Architect altars</b> can stay out of
the altar count, be hidden from other players, or be closed to fast travel.</td>
</tr>
<tr>
<td valign="top"><b>Loot chests.</b> Turn a chest into a loot chest with its own look, loot, level, slots, highest
rarity and refill time, and a lock that asks for an item if you like.</td>
<td valign="top"><b>Tool tuning.</b> Bigger pickaxe holes, stronger rakes and overgrowth and decay tools, mining any
material and building in the shroud, for the whole server or per tier of players. 22 bigger building pieces (2, 3
and 4 times the size) join the game's hammer.</td>
</tr>
<tr>
<td valign="top"><b>Undo and history.</b> Every change to the ground, blocks, water and objects is one step in your own
history. Undo it, redo it, or go back to any earlier change in the History card.</td>
<td valign="top"><b>Kept or temporary.</b> Changes stay in the world. Choose <b>Temporary</b> in Settings and a change
to the ground, blocks or water goes away at the next restart: good for trying things out or for an event.</td>
</tr>
</table>

<p align="center"><img src="docs/readme/divider.svg" alt="" width="100%"></p>

## Get started in 5 steps

1. **Install.** Get the [Kiln launcher](https://frostdev.io/kiln/download), then drop the `kiln-shaper-<version>.kiln`
   file from [Releases](https://github.com/frostdev-ops/kiln-shaper/releases) on it. On a server, install it on the
   server too.
2. **Turn on Shaper mode.** Type `//wand` for a **Shaper Wand**, hold it, and press <kbd>T</kbd>. A **Shaper Brush** in
   your hand works too. With neither, <kbd>T</kbd> only shows a reminder and the game keeps the key.
3. **Mark an area.** Left click one corner, right click the opposite corner. The wheel makes a flat area taller. Shift
   and the wheel grow or shrink it on every side. A click more than 512 m away starts a new area.
4. **Pick a tool.** Hold <kbd>Tab</kbd>, move towards **Fill & replace**, and let go: you have **Fill**. Pick a material
   in its card. The preview shows up by itself.
5. **Make the change.** Press <kbd>Enter</kbd>. <kbd>Ctrl</kbd>+<kbd>Z</kbd> undoes it. <kbd>T</kbd> leaves Shaper mode.

Prefer typing? `//set stone` does the same as steps 4 and 5. `/sh help` lists everything.

**Installing without the launcher.** Copy the `.kiln` file into `kiln/mods/` on the server or in your game. (The Nexus zip
holds just that file.) To update, replace the old file; don't keep two versions side by side. A `kiln-shaper` folder in
`kiln/mods/` from version 1.3 or older has to go, because Kiln takes the folder over the file. Your settings and
Blueprints are kept.

<table>
<tr><td width="50%"><img src="docs/readme/guide-1-wand.webp" alt="Step 1: type //wand for a Shaper Wand, hold it, then press T for Shaper mode"></td><td width="50%"><img src="docs/readme/guide-2-mark-an-area.webp" alt="Step 2: left click corner 1, right click the opposite corner; in Shaper mode the wheel makes it taller or moves the side you look at, Shift and the wheel grow or shrink every side"></td></tr>
<tr><td><img src="docs/readme/guide-3-pick-a-tool.webp" alt="Step 3: hold Tab for the tool ring, move towards a tool and let go"></td><td><img src="docs/readme/guide-4-preview-and-enter.webp" alt="Step 4: pick a material, the preview builds by itself, Enter fills it, and Esc steps back or stops a change"></td></tr>
<tr><td><img src="docs/readme/guide-5-undo.webp" alt="Step 5: Ctrl+Z undoes, Ctrl+Y redoes, //undo does the same from chat"></td><td><img src="docs/readme/guide-6-copy-paste-blueprint.webp" alt="Bonus: Ctrl+C copies, Ctrl+V takes the copy in your hand, R and M turn or mirror it, a click shows it there and a click on it places it, a right click picks it up again, //bp save keeps it as a Blueprint"></td></tr>
</table>

## Keys and mouse

**Change a shortcut** on Kiln's **Keys** page: find Kiln Shaper, select an action and press the new key, wheel
combination or controller button. You can add shortcuts for primary and secondary clicks, on the keyboard or on a
controller button. The original mouse buttons still work. Walking, the camera, jumping and the glider keep working in
Shaper mode; the hotbar doesn't scroll and your weapon isn't drawn.

**In Shaper mode**

| Input | Does |
|---|---|
| Left click / right click | Corner 1 / corner 2. With a shape, a copy or a prop in your hand: [preview it there](#copying-pasting-and-moving) / pick it up again. A brush: hold left click |
| Middle click | [Take the material](#brushes-and-materials) you aim at |
| Wheel | Push or pull the side of the area you look at. An area marked flat grows up first. With no area yet, or with something in your hand: move the aim point nearer or farther (2 to 64 m) |
| <kbd>Shift</kbd> + wheel | Grow or shrink the area on every side. With a brush or a shape in your hand: its size |
| <kbd>Q</kbd> + wheel | Move the area up or down. With something in your hand: its height |
| <kbd>Alt</kbd> + wheel | A brush's strength. With a prop in your hand: [turn it](#turn-an-object) 5°, with <kbd>Shift</kbd> 1° |
| <kbd>Ctrl</kbd> + wheel | The next or previous tool of the same kind |
| Hold <kbd>Tab</kbd> | [The tool ring](#the-tool-ring-and-the-cards). A quick tap keeps it open for clicks |
| <kbd>1</kbd> to <kbd>8</kbd> | Open a card while the ring or a card is open (each slice of the ring shows its number) |
| <kbd>G</kbd> | Open the current tool's settings. Again: back to the world |
| <kbd>Enter</kbd> | Make the change you see. With nothing waiting, it opens the game's chat |
| <kbd>Esc</kbd> | One step back: stop a running change, drop the preview, put the tool away, close the card, unmark the area. With nothing left, it goes to the game. The mouse's Back button does the same |
| <kbd>Delete</kbd> | Clear the area, objects included (you see it first) |
| <kbd>Ctrl</kbd>+<kbd>C</kbd> / <kbd>X</kbd> / <kbd>V</kbd> | Copy the area / cut it (you see it first) / take your copy in your hand |
| <kbd>R</kbd> / <kbd>M</kbd> | Turn your copy a quarter turn / mirror it. <kbd>R</kbd> also turns a Wedge, an Arch or a prop in your hand |
| <kbd>Ctrl</kbd>+<kbd>Z</kbd> / <kbd>Y</kbd> | Undo / redo your own changes |
| <kbd>F2</kbd> | Use [the side panel](#the-side-panel) with the mouse. Again: back to the world |
| <kbd>Shift</kbd>+<kbd>F2</kbd> | Show or hide the side panel |
| <kbd>F6</kbd> | Open or leave [Plan View](#plan-view), the overhead view |

**With the Shaper Wand in hand**, outside Shaper mode, left click sets corner 1, right click corner 2, and
<kbd>Shift</kbd> + wheel grows or shrinks the area. Everything else goes to the game as usual.

**Controllers** work in the card and in the open tool ring: the left stick points, LB and RB move along the band, A picks
and B goes back. Open the ring with Tab, with a controller button you set for it on Kiln's Keys page, or with the ring
button at the top left of a card. To mark corners, use tools, confirm and undo you need the mouse and keyboard, or
controller buttons you set on the same page.

### The tool ring and the cards

The ring has eight slices: **Fill & replace**, **Shapes**, **Ground**, **Props**, **Blueprints**, **Copy & paste**,
**Mark area** and **History**. Point at one and its tools show in a band around it. Let go of <kbd>Tab</kbd> on a tool to
pick it, on a slice for its first tool, or in a gap to change nothing. The wheel moves along the band.

Three slices show groups first. Let go on a group to open it. The **Back** tile or <kbd>Esc</kbd> brings the groups back.

| Slice | Groups |
|---|---|
| **Fill & replace** | **Fill & clear** (tools for the whole area) and **Walls & floors** (tools for part of it) |
| **Shapes** | **Solids** and **Rooms** |
| **Ground** | **Brushes** and **Area** (the whole marked area at once) |

Every tool has its settings on a **card** and keeps its own size and height. **World tools**, beside the ring and at the
top of their own cards, are Loot chests, Zones, Tool tuning and Settings. Big cards have pages at the top. The badge at
the top of the screen shows the tool in your hand. The rows at the bottom say what it is set to and what each key does
right now.

**Settings → Display** has a **Text size** for the text Shaper draws itself: the same as Kiln, or 80% to 140%.
**Show control reminders** turns off the <kbd>Tab</kbd> reminder at the bottom and the first tip beside the ring.
**Show the first tip again** brings that tip back.

### The side panel

In Shaper mode a panel sits at the edge of the screen. **Ground** has the ground brushes and area tools with their size,
strength and materials. **Blueprints** lists your saved ones; click one to place it. Undo and Redo are at the bottom. It
always shows the same tool as the ring.

While you play, the panel is only a picture and never takes the mouse. Press <kbd>F2</kbd> to use it. Picking a tool,
<kbd>F2</kbd> or <kbd>Esc</kbd> takes you back to the world. With a card open, you can click the panel straight away.

The arrow at its top folds it to a small tab. **Settings → Display → Side panel** turns it off or moves it to the left.

### Plan View

<kbd>F6</kbd> in Shaper mode shows the world from above, for marking and building with the pointer. Your character stays
where it is, and you can build as far from it as in the normal view.

| Input | Does |
|---|---|
| Clicks | The same as in Shaper mode, where the pointer is |
| <kbd>W</kbd> <kbd>A</kbd> <kbd>S</kbd> <kbd>D</kbd> | Move the view |
| <kbd>Left</kbd> / <kbd>Right</kbd> | Turn the view |
| Wheel | Zoom. With <kbd>Shift</kbd>, <kbd>Alt</kbd> or <kbd>Q</kbd> it does what it does in Shaper mode |
| <kbd>Home</kbd> | Back to your area, or to your character |
| <kbd>F6</kbd> | Leave |

The bar at the top has buttons to go back to the area, for **Move at the edge** and to leave. With that on, the view moves
when the pointer is near the edge of the picture. Shaper remembers it. The keys are on Kiln's **Keys** page. Speeds, zoom
and angle are in `kiln-shaper-plan-view-client.json`. Typed: `/sh plan [on|off|toggle|center|reset]`.

### Area shapes

Pick a shape under **Mark area** on the ring, or type `//sel box`, `sphere`, `ellipsoid`, `cylinder`, `outline` or `curve`.

- **Box, Oval, Cylinder** fill the box between the two corners.
- **Ball:** left click its centre, right click a point on its edge.
- **Outline:** left click adds a point, <kbd>Shift</kbd> + left click takes the last one back. Right click, or a click on
  the first point, finishes it. It is as tall as its points reach; <kbd>Shift</kbd> + wheel makes it taller or shorter.
- **Curve:** a round tube or a flat band that bends through your points, for roads, moats and curved walls.

If you already have an area, it turns into the shape you pick (typed with `keep`, it stays as it is).

**The area and the ground.** A click marks the cell in front of the surface you aim at, so an area marked on flat ground
stands on top of it and holds none of it. A pink line on its sides shows where ground and buildings cross it, and the
Area card says when there is nothing in it. To change the ground itself, hold <kbd>Q</kbd> and turn the wheel down to
lower the area.

**Block grid.** Turn on **Show block grid** on the Area card to see the marked area in squares, one for each block. The
middle is gold, with a post on it: a block when the side has an odd number of cells, a line when it has an even number.
The grid stays when you leave Shaper mode, as long as you are within 64 m of the area, so you can build by hand to it. It
also shows in Plan View and while you aim the second corner of a Box, Oval or Cylinder. Far away it draws only every
eighth line. A Curve has no grid.

A round shape you type with a radius always has a middle block, so it sits exactly in the middle only when the area's
sides are odd.

**While you draw a Curve**, in Shaper mode or with the wand:

| Input | Does |
|---|---|
| Left click | Add a point where you aim. On the first point (with three or more): close the loop |
| Hold left click and sweep | Draw a free curve along what you aim at |
| Right click | Move the nearest point to where you aim |
| <kbd>Shift</kbd> + left click | Remove the last point |
| <kbd>Shift</kbd> + right click | Close the loop, or open it again |
| <kbd>Shift</kbd> + wheel | Thicker or thinner |
| <kbd>Alt</kbd> + wheel | Bigger or smaller around the point you aim at (a taper) |
| <kbd>Esc</kbd> | Stop drawing (in Shaper mode). The curve stays marked |

### Props by hand

**While you use the Props tool**, the hint row names the object you aim at (it can take a second). Then:

| Input | Does |
|---|---|
| <kbd>F</kbd> | Pick it up. It follows your aim like a new prop |
| <kbd>C</kbd> | Copy it at the same size and turn |
| <kbd>E</kbd> | Place more of the same kind, size and turn |
| Left click | See it where you aim. With <kbd>Shift</kbd> on a copy, you keep copying after it is placed |
| <kbd>Enter</kbd>, or a click on the preview | Put it down |
| Right click | Take it off the spot and aim again |
| <kbd>Esc</kbd> | Drop the preview. Again: put it back, it never moved |

The rest of the time, <kbd>F</kbd>, <kbd>C</kbd> and <kbd>E</kbd> are the game's.

### Turn an object

With a prop in your hand, <kbd>R</kbd> turns it a quarter turn. <kbd>Alt</kbd> + wheel turns it 5° a notch around the
upright axis, with <kbd>Shift</kbd> 1°: wheel up is counterclockwise, and it works the same in [Plan View](#plan-view).
**Place more** (<kbd>E</kbd>) takes over the turn of the object you aim at, so the next ones stand exactly like it; the
turn you had set yourself comes back with another kind of prop. For exact angles and for tilting open **Props**,
**Position**: choose **Yaw**, **Pitch** or **Roll**, set the angle, or pick 1°, 5°, 15°, 45° or 90° under
**Degrees per click** and press **Clockwise** or **Counterclockwise**. Objects you chose in the world, or with nothing
chosen the one you aim at, turn the same way under **Move & copy**, **Turn**. **Turn freely** allows angles between the
15° marks; turn it off to snap to them again.
What you copied turns by quarter turns only.

### Invisible walls and floors

Shaper has invisible walls and floors of its own, 1, 2, 3, 4, 6, 8, 12, 16, 24 or 32 m each way and half a metre thick.
Use a floor as a roof or a ceiling too. In **Props**, pick **Invisible wall** or **Invisible floor**: they come first in
the category **Invisible walls**, and a search for wall, floor, roof or ceiling finds them.

| Input | Does |
|---|---|
| **Width** and **Height** or **Length** on the card | Set the size |
| <kbd>Shift</kbd> + wheel | Wider or narrower |
| <kbd>Shift</kbd> + <kbd>Q</kbd> + wheel | Taller, or longer for a floor |
| **Holds water** on the card | On: water can't run through it. Off: it does |

With **On a surface** it stands or lies on the ground you aim at, hangs under a ceiling, and touches a wall you aim at
from the side. With **On the grid** and a straight turn its faces lie on the grid. To change the size of one that
stands, pick it up with <kbd>F</kbd>, set the size and put it down: it is replaced, and Undo brings the old one back.
<kbd>C</kbd> copies it, also in another size, and <kbd>E</kbd> places more of the same size and turn. Nobody sees a
piece in the game; Shaper draws its outline while you use the Props tool.

**Holds water** is off until you turn it on. To change a wall or floor that stands, also one from before 1.14.0, pick it
up, turn the switch and put it down. Water finds every gap, so let the pieces of a basin touch each other and the ground:
**On the grid** and a straight turn do that. Walls at a slant have to reach half a metre into each other where they meet, or
water gets through there. [Along a line](#along-a-line) does all of that for you around any shape. Build it inside a base if
it is to stay: elsewhere the game removes the pieces at the next restart, like all props.

These pieces are part of Kiln Shaper: a world loses them when the mod is removed, or when an older version is put back.

### Along a line

Invisible walls, floors and other props can follow a line you draw. First mark the line with **Curve** or **Outline**
(see [Area shapes](#area-shapes)). Then open **Props**, **Position** and set **Put it** to **Along the line**. What is in
your hand now goes to the place on the line nearest to where you aim, with its width along the line. Your own turn and
**Up or down** still count. The places are those a whole row would have, so neighbours touch.

| On the card | Does |
|---|---|
| **One at a time** | Place them one by one |
| **Whole line** | A row along the whole line: preview it, then <kbd>Enter</kbd> or a click places it. One Undo takes all of it away. For a new prop, not one you picked up or copied |
| **Straight between points** | For a Curve: the row goes straight from each of your points to the next, not along the bend. An Outline is always straight |

Gold outlines show every place before you commit (on a very long line, the 256 nearest).

- **They go by the ground you clicked.** Props and walls stand on it, and a floor's top is level with it. A wall that
  **Holds water** goes half a metre into the ground, so half a metre less of it shows.
- **Invisible walls and floors leave no gap**, at corners and around bends too: they overlap where they have to. With
  **Holds water** on, a closed line of walls makes a basin.
- **On a slope** each wall stands at the lowest point under it, and where it gets steep, more walls go on top. Floors
  lie level and make steps. A row along an Outline is all at one height, that of its lowest point, so use a Curve on
  uneven ground.
- **Other props don't overlap.** As many as fit are spread evenly. A straight part at least half as long as the prop is
  wide still gets one, even if that one then reaches into the next part.

A row is one change of that many objects. Rights, zones and bases are checked for every place, and the limit of objects
in one change counts the whole row. If a row fails or you stop it halfway, what already stands is taken away again.

## The tools in detail

### Filling and clearing

- **Clearing takes the objects too.** `//set air`, **Clear** (`//excavate`) and <kbd>Delete</kbd> also remove the
  furniture, props, stations, chests, trees, bushes, rocks and loose pickups in the area, in the same undo step. The
  preview marks each one with a red post. `props=no` leaves them all. A chest or station with items in it stays unless
  you type `confirm`; undo brings the items back. For an admin the card then offers **Also take chests that may hold
  items**, for that one change.
- **Only the objects:** **Remove objects** takes the objects out of the area and leaves the ground and the blocks.
- **Remove one material:** choose **Replace**, pick the material in **Change** and **Air (empty)** in **Into**.
- **Clear cube** clears a cube where you aim, without marking an area first.
- **Filling a hole:** `//fill <material> <radius> [depth]` fills the hole around your feet. When your group has a
  selection limit, it looks through at most four times that many cells, from your feet down. If the hole goes on below
  that, use a smaller radius or depth.
- **Floating bits:** old edits can leave specks of ground in the air. Mark the spot and the air above it, choose
  **Ground → Area → Smooth**, and turn on **Clear floating bits only** (`//smooth fragments=yes`). It removes only
  loose specks: cells less than half full (fill 1 to 127) that touch no firm ground. The shape of the ground and your
  buildings stay as they are. **Dig**, **Smooth** and **Level** clear such specks by themselves.
- **Raise, lower or level an area:** mark the ground and choose the tool under **Ground → Area**. **Level area** brings
  it to the height of your first corner. The three follow the ground you marked and leave cellars, caves and cliffs
  alone.

### Shapes

Shapes go where you aim, or fill the area you marked with **Fit the marked area**. **Thick line** goes from one point to
another: left click where it starts, then where it ends.

**Wedge** is a ramp: nothing at its low side, full height at the back, as wide as the area. **Face me** turns the low side
toward you; or pick north, east, south or west, and <kbd>R</kbd> turns it a quarter while you aim. **Free** climbs evenly
to the back. **15°, 30°, 45°** or **60°** keeps that angle and runs flat to the back once it is at full height. Ground
materials make a smooth slope, building blocks make steps.

**Arch** stands across your view, and <kbd>R</kbd> turns it. **Depth** is how far it goes in from front to back. **Open
the wall** empties the space under it, so an arch set into a wall makes a doorway.

### Paths and curves

- **Make path** paints a path of your material along a Curve, up and down hills. The ground keeps its shape. The card
  sets how deep the material goes and how much to clear above it. The Curve sets its width.
- **A flat Curve** (`//sel curve flat`) keeps its own height instead: a road that stays level across, a ramp or a wall.
  For an even ramp, place one point at the bottom and one at the top. Where the ground dips below it, the band floats:
  `//expand <cells> down` takes it down to the ground.

### Brushes and materials

Pick **Ground → Brushes** on the ring, choose a brush, and hold left click on the ground. The circle lies on the slope or
wall you aim at, and the brush reaches what is inside it. With Kiln 0.2.0-dev.33.27 or newer and one of the game's
upscalers on, it follows the ground itself, over every bump. (With the brush's card open, press <kbd>G</kbd> first.) One
held stroke is one undo step. `//brush`, or **Get it as a Shaper Brush** on the card, gives you a **Shaper Brush**, which
paints outside Shaper mode too.

**Several brushes.** There are up to eight: **Shaper Brush**, **Shaper Brush 2** and so on, each with its own colour and
its own tool, size, strength, edge, material and mask. Put them side by side on the hotbar, say one that digs only one
material and one that smooths. To get another, type `//brush new` with what it should do (`//brush new dig 2 mask=stone`),
or hold the Shaper Wand and use the card's button. Holding a brush, `//brush` and **Set up Shaper Brush 2 like this** on
the card change that one. The setup is yours, so a brush you give away works with the other player's own setup. The server and your game both need a Kiln Shaper that has
them: with an older one on either side, only the first **Shaper Brush** works.

- **Smooth** moves ground from bumps into the dips beside them, so let the brush cover the low spot too. Level ground
  stays as it is. For a flat cut, use **Level**.
- **Smooth** and **Level** always use the material that is already there: ground they add looks like the ground on top.
  **Raise** does too until you pick one. Where **Level**, **Lower** or **Dig** cuts into a hill you see what is inside it,
  mostly soil under the grass. **Top layer** covers it again.
- **Taking a material:** middle click ground or a block, and the tool in your hand uses its material. Nothing changes in
  the world. For **Replace**, **Recolour** and **Swap material** the first click sets **Change**, the next one **Into**.
  With nothing in your hand, or a tool that needs no material, it goes to **Paint**, and <kbd>Esc</kbd> takes you back
  to what you had until you paint. The **Shaper Brush** does the same. A mix stays in use until you clear it or choose
  **Replace mix with** the new material.
- **Shroud goo, lava, toxic goo and tar** have no item in the game. Middle click takes them as any material, and typed
  commands call them `shroud_goo`, `lava`, `toxic_goo` and `tar`. The material picker doesn't offer them.

### Water

Pour it with Fill's material picker (**Water**), or turn one material into water with Replace (**Into → Water**). Typed:
`//set water`, `//fill water`, `//replace stone water`. **Drain** is under Fill & replace.

Water rises from the bottom up and drains from the top down. It's the game's own water: some can flow past the area
afterwards, and lakes and rivers can flow back after a drain. When a good part of it is back already, the answer says how
much, so you can drain again. Undoing a drain brings back only part of the water (about 40 to 70 % of a pool), and
the answer says how much; `//set water` fills it up again. Replace changes only the cells of that material, not a cave beside them.

### Copying, pasting and moving

Your copy follows your crosshair. A click shows it in place. A click on that preview, or <kbd>Enter</kbd>, makes it; a
click somewhere else moves it there, and a right click picks it up again. Shapes, Blueprints, props and Clear cube work
the same way. A copy or Blueprint shows its whole box: gold in your hand, light blue once it is set down.

**Lining pieces up.** Turn on **Line up with the last piece**, and the piece you placed last keeps a pale box. Point
beside it and the next one goes right next to it, at the same height and without a gap. Point at it and the next one goes
on top. Point farther away to place freely. After an undo, the piece before it counts. Blueprints that should fit together
need **Include terrain** on when you save them: without it, a Blueprint is cut down to its building.

**An exact spot.** `//sel`, `//shift`, `//expand` and `//contract` also say where the marked area starts, as `at=x,y,z`.
Type that after `//paste`, and the lowest corner of your copy goes exactly there. `at=` counts cells, two to a metre; for a
place in metres, from a map for example, type `x= y= z=` instead. `//pos1` and `//pos2` take both too. Without typing: mark the corner and
press **Put it on the marked corner** on the Paste page, and the preview stands with its lowest corner on it (on the
lowest corner of a marked area). It stays there while you turn or lift it, so you can look from anywhere and press
<kbd>Enter</kbd>.

**It replaces** on the card says what a paste may overwrite: **What it touches**, **Its whole box** or **Nothing**.
Every object keeps its spot, turn and size. An object belongs to the area when the point it stands on is inside; if a
big one only reaches in, Shaper says so.

**Fitting a build to a slope.** Turn on **Fit it to the ground** in **Copy & paste** or beside a Blueprint, or type
`//paste site=yes`. Choose what to clear inside it, where its floor gets supports, their material and how deep they may
go. Outside the build, the hillside stays. The preview shows additions, clearances, supports and what is in the way, and
the card says why it can't go somewhere. All of it: [Site placement](docs/SITE-PLACEMENT.md).

### Saving and sharing Blueprints

**Save:** choose **Save Blueprint** in Blueprints or Copy & paste, give it a name, take the **Marked area** or **Your
copy**, and switch **Include terrain** or **Include objects** off if you don't want them. If you already have a
Blueprint of that name, it asks before it replaces it. `//bp save <name>` saves a copy on the server. It doesn't ask: it
replaces your copy of the same name there and says "replaced".

**Place:** **Place it** puts one in your hand, like your copy. The small button beside it sets it down on the marked
corner, as **Put it on the marked corner** does for a copy: the way to place a big build piece by piece at exact spots.
Admins look after the server's library, and every builder can place what is in it.

**Delete:** under **On this PC**, **Delete** removes the Blueprint's file from your PC, and the copy the server made of it
when you saved or placed it. Under **Your server copy** it removes just that copy; those also go when you leave. It asks
first; there is no undo.

**Share:** **Share** gives you a code to pass on. On Crucible you can also sign in and list the build for everyone.
Browse Crucible by tag or builder, or look up a code. What you take from there is kept on your PC with its credits. If
Crucible has another version, or you changed yours, you choose which one to keep.

**Data pack** exports a Blueprint for a
[Kiln data pack](https://github.com/frostdev-ops/kiln/blob/main/docs/kiln/modding/data-packs.md). The game's structures
keep no prop size, so its props come out at their normal size.

## Commands

Type a command as `//action` or `/sh action` (`/shaper action` works too). Typed changes happen at once, without a
preview; `//undo` takes them back. Tab completes names. `/sh help` lists the groups you may use, and `/sh help <group>`
or `/sh help <action>` tells you more.

**Materials** are the game's names in lower case, with `_` for spaces: `stone`, `desert_sand`, `stone_block`, `air`.
A mix gives weights: `stone:3,dirt:1`. **Masks** pick which cells change: `mask=surface`, `solid`, `air`, `ground`,
`blocks` or materials, joined with commas. **Switches:** `-t` temporary, `-k` kept, `-p` include protected things
(admins), `-r` props give their item back when taken apart.

| Group | Commands |
|---|---|
| **Select** | `//pos1 [x y z in cells or x= y= z= in metres]` · `//pos2` (the same) · `//sel [clear\|box\|sphere\|ellipsoid\|cylinder\|outline\|curve [round\|flat]] [keep]` · `//polygon [add [x y z]\|undo\|finish\|clear]` · `//curve [add [x y z]\|undo\|move [x y z]\|close\|open\|round\|flat\|thicker\|thinner\|clear] [radius=] [width=] [height=] [size=]` · `//wand [mode\|off]` · `//expand <cells> [up\|down\|north\|south\|east\|west\|all]` · `//contract <cells> [direction\|all]` · `//shift <cells> [direction]` · `//plan [on\|off\|toggle\|center\|reset]` |
| **Fill** | `//set <material or mix> [mask=...] [props=no] [confirm]` · `//replace <from material> <material or mix or water>` · `//fill <material> <radius> [depth]` · `//walls`, `//outline`, `//floor`, `//ceiling`, `//overlay <material>` · `//hollow [wall thickness]` · `//tapestry <material> [from=<material>]` · `//excavate [ground\|blocks\|all] [props=no] [confirm]` · `//clearcube [size] [height=] [anchor=bottom\|center] [at=x,y,z] [props=no] [confirm]` |
| **Shapes** | In your area, or `radius` around its middle: `//sphere <material> [radius]` · `//hollowsphere <material> [radius] [thickness=]` · `//ellipsoid`, `//cyl`, `//cone`, `//pyramid <material> [radius] [height]` · `//wedge <material> [radius] [height] [facing=n\|e\|s\|w] [angle=free or 1 to 89]` · `//arch <material> [radius] [height] [thickness=] [facing=n\|e\|s\|w\|me] [depth=] [open=yes] [props=no] [confirm]` (`open=yes` empties the space under it) · `//line <material> [thickness=] [start=x,y,z end=x,y,z]` (as thick as you set it, also past the edge of the marked box) · `//masonry <material> [solid\|walls\|floor\|round\|roundwalls\|roundfloor] [anchor=x,y,z]` (with an anchor it stands on that cell instead) |
| **Ground** | `//smooth [strength 0.01-1] [fragments=yes]` · `//flatten [height]` · `//raise [cells] [material=]` · `//lower [cells]` · `//path <material or mix> [width=] [depth=] [clear=]` (along your Curve) |
| **Water** | `//set water` (your area) · `//replace <from material> water` · `//fill water [radius] [depth]` (the hole around you) · `//drain [radius]` (your area, or a circle around you). `//set air` leaves water alone |
| **Brushes** | `//brush [new] <add\|dig\|smooth\|paint\|flatten\|replace> <size> [strength 0-1] [material] [from=<material>] [edge=firm\|fading\|soft]` (the size is the radius in cells; it sets up the Shaper Brush you hold, `new` gives you another) |
| **Copy** | `//copy [props=no]` · `//cut [props=no] [confirm]` · `//paste [merge=yes] [air=yes] [props=no] [site=yes] [at=x,y,z in cells or x= y= z= in metres] [dx= dy= dz=]` · `//site` ([its own page](docs/SITE-PLACEMENT.md#commands)) · `//rotate <90\|180\|270>` · `//flip [east-west\|north-south\|up-down]` · `//stack <count> [direction] [props=no]` · `//move <cells> [direction] [props=no] [confirm]` |
| **Blueprints** | `//bp list` · `//bp save <name> [terrain=no] [props=no]` · `//bp load <name>` · `//bp paste <name>` · `//bp pull <name> [library]` (copy to your PC) · `/sh share.library list\|save\|delete\|pull <name> [confirm]` (the server's library). `//blueprint` and `//schem` work too |
| **Props** | `//prop-place` · `//prop-move`, `//prop-rotate`, `//prop-delete [confirm]` · `//prop-duplicate` · `//props-select` · `//props-walls`. The Props card is the easy way |
| **Zones** | `//zone action=set\|edit\|remove key=<name> source=selection\|altar noBuilding=on noTerraforming=on noGlider=on noRespawn=on visitorsOnly=on groups=<a;b>` · `//altar uncounted=on hidden=on noTeleport=on` (aim at a Flame Altar). Add `confirm` to apply |
| **History** | `//undo [steps]` · `//redo [steps]` · `//history [offset=<n>]` · `/sh cancel` (stop a running change) |
| **Chests** | `//chest action=place\|apply\|edit\|clear loot=<choice> [look=<choice>]`. The Loot chests card is the easy way |
| **Tuning** | `//tuning tier=server\|admin\|trusted\|builder\|limited field=<setting> value=<value> [confirm]` · `/sh tuning.get [tier=...]` |
| **Settings** | `//kept` (areas kept in the save, and where they are) · `//release <area number\|selection>` · `//survival [status\|on\|off\|admins-free\|admins-pay]` (admins) |

## For server owners

**Install** Kiln 0.2.0-dev.33.7 or newer and Kiln Shaper on the server and in every player's game, the same version of
Shaper everywhere. A player who joins without it is told what's missing, and the launcher offers the server's mods.

**Who may use it.** The host and Kiln admins can use everything. Give other players the nodes in
`kiln/config/permissions.json` ([Kiln's permissions](https://github.com/frostdev-ops/kiln/blob/main/docs/kiln/permissions.md)):

| Node | Lets a player |
|---|---|
| `shaper.use` | Use Kiln Shaper at all (outside bases) |
| `shaper.bases` | Change, copy and save things inside bases they may build in |
| `shaper.props` | Place, move and remove props |
| `shaper.props.refund` | Have props they place give their item back when taken apart |
| `shaper.schematics.import` | Bring Blueprints from their PC to the server |
| `shaper.schematics.server` | Add and remove Blueprints in the server's library, and see it in the panel |
| `shaper.share` | Share Blueprints on [Crucible](https://frostdev.io/kiln/crucible/blueprints) |
| `shaper.chests` · `shaper.zones` · `shaper.tuning` | Set up loot chests, zones, tool tuning (their tier needs the tab too) |
| `shaper.water.fill` · `shaper.water.drain` | Add water, take it away. `shaper.water.*` gives both |
| `shaper.admin` | Everything: any base, protected things, the admin limits |

```jsonc
"groups": { "builders": { "admin": false, "inherits": ["default"], "nodes": ["shaper.use", "shaper.bases", "shaper.props"] } }
```

**Limits.** Each player has one of four tiers in `kiln/config/kiln-shaper-server.json`. `shaper.admin` gets **admin**. The
`groups` list gives permission groups a tier (`"groups": ["builders=trusted"]`, the first match wins). Everyone else gets
**builder**. A line whose tier isn't one of the four gives its group **limited**, and the server log names the line.

| | Setting | admin | trusted | builder | limited |
|---|---|---|---|---|---|
| Changes a minute | `operationsPerMinute` | no limit | 120 | 60 | 20 |
| Brush dabs a second | `brushStrokesPerSecond` | no limit | 20 | 10 | 5 |
| Brush reach from the player (m) | `brushReachMetres` | no limit | 128 | 128 | 128 |
| Largest area (cells) | `maxSelectionCells` | no limit | no limit | no limit | no limit |
| Objects in one change | `maxPropsPerEdit` | no limit | no limit | no limit | no limit |
| Water: columns in one change | `waterColumnsPerEdit` | no limit | no limit | no limit | no limit |
| Water: height (cells) | `waterMaxHeight` | no limit | no limit | no limit | no limit |
| Water: columns a tick (1 to 256) | `waterColumnsPerStep` | 64 | 32 | 16 | 8 |
| Only in bases they may build in | `ownBasesOnly` | no | no | no | yes |
| No props | `noProps` | no | no | no | yes |
| No Blueprints from their PC | `noSchematicImport` | no | no | no | yes |

A cell is a 0.5 m cube, and 0 means no limit. `tabs` picks the tabs a tier may use; all tiers but admin leave out Chests,
Zones and Tuning. `waterMaxHeight` also caps the depth of `//fill water` and the width of `//drain`. A refusal names bases and
protected things only within `brushReachMetres` of the player (128 m when it is 0; admins see all of them).

**There is no size limit by default.** A very big change can run for a long time, use a lot of memory, and stall or crash
the server or a player's game. If you'd rather nobody tried, set `maxSelectionCells`. `//fill water` and `//path` then
also refuse to look through far more ground than the limit. A higher `waterColumnsPerStep` finishes big water changes
sooner but makes each server tick longer.

**Survival building.** `/sh survival on` makes building and painting cost materials: a player needs them unlocked, and in
their bag or linked Magic chests. If the server can't check an unlock, nothing is changed or taken. Clearing gives nothing
back, Creative mode stays free, and undo is off while costs are on. Leave before a paid build ends, and the materials it
didn't use come back the next time you use Shaper. `/sh survival admins-free` lets players with `shaper.admin` build for
free.

**Config files** are in `kiln/config/`. The Kiln launcher's Configs window edits them too.

| `kiln-shaper-server.json` | Does | Default |
|---|---|---|
| `requireMaterials` / `adminsBuildFree` | Survival building / admins don't pay | `false` |
| `temporaryByDefault` | New changes go at the next restart | `false` |
| `allowPastedChestLoot` | Copies of the world's loot chests may roll fresh loot. Copying never copies what was inside | `false` |
| `historyEntries` / `historyCells` | Undo steps and cells kept per player. The newest change always stays undoable; 0 entries turns undo off | 64 / 25,165,824 |
| `editMsPerTick` | Server time one big change may use each tick, in milliseconds (0.25 to 50); all big changes running at once share at most four times this | 2 |
| `editChunksPerTick` | The most pieces of the world one change writes each tick (0: only the time counts) | 0 |
| `editObjectsPerTick` | The most objects one change places or removes each tick (1 to 4,096). Moving, turning or copying chosen props is done in one tick | 64 |
| `editPartCells` | How many cells a very big change reads at a time (32,768 to 67,108,864) | 4,194,304 |
| `previewFaces` | The most faces one preview sends (at most 50,000) | 50,000 |
| `schematicMemoryMiB` | Memory for Blueprints players send, all together | 256 |
| `unsafeProps` | More props to leave out of the picker | empty |
| `tuning` | Tool sizes and switches for the server, with overrides per tier | all 1, off |

| `kiln-shaper-client.json` (each player's own) | Does | Default |
|---|---|---|
| `airDistance` | How far the aim point sits in the air (2 to 64 m) | 8 |
| `snapToFace` | Clicks pick the cell in front of the face you look at | `false` |
| `textSize` | Shaper's text size: 80, 100, 120 or 140, or 0 to follow Kiln's | 0 |
| `showHud` | Shaper's hint row, and in Shaper mode the badge at the top and the ring on the crosshair | `true` |
| `controlReminders` | Show the <kbd>Tab</kbd> reminder at the bottom and the first tip beside the ring | `true` |
| `sidePanel` / `sidePanelLeft` | Show the side panel / put it at the left edge | `true` / `false` |
| `showBrushHologram` | Show what the Shaper Brush in your hand would change | `true` |
| `showBlockGrid` | Show a grid of blocks in the marked area, with its middle in gold | `false` |
| `lineUpPieces` | Put the next copy or Blueprint right beside the last one, or on top of it | `false` |
| `fallbackFaceBudget` | Preview detail where see-through faces aren't available | 2,000 |

The server's library is in `kiln/data/kiln-shaper/schematics/`. Each player's own Blueprints are in
`kiln/config/kiln-shaper/schematics/` on their PC (a launcher profile with its own folders uses those instead).

**Kilnwarden.** The [Kilnwarden](https://www.nexusmods.com/enshrouded/mods/419) web admin panel, 0.2.9 or newer, has a
Kiln Shaper page: who may use Shaper, each group's tier, the limits, tool tuning and the server's settings.

## Safety

- **A preview changes nothing.** A change happens when you press <kbd>Enter</kbd>, click the preview, hold a brush, or
  type a command.
- **Undo** puts back what Shaper changed, one step at a time, and leaves alone what someone else changed since. It follows
  the same base and protection rules as any other change: a step you may not make now stays in your history. **Zones,
  altar rules, tool tuning and Release have no undo.**
- **Bases.** Changing or copying a base needs `shaper.bases` and a base you may build in (admins: any base). Saving it as
  a Blueprint needs the same. The row of blocks that touches a base counts as part of it when you change something, so
  right beside someone else's base Shaper refuses and names the base; copying that row is fine. Water keeps one more row
  away from someone else's base. A tier with `ownBasesOnly` works only inside such bases.
- **Zones** stop everyone but the groups you name and a world's host. An admin can change everything in one with
  *Include protected objects and zones* (typed: `-p`), except with **Fit it to the ground**: exempt a group for that. To
  release a kept area there, an admin presses **Preview releasing it anyway** in Settings or types `-p`.
- **Flame Altars and chests with items** stop a change that would remove them or take away the ground they stand on, and
  they stop the release of a kept area they stand in or on. Painting or swapping the material under them is fine. An admin
  can turn on *Include protected objects and zones* for one change (typed: `-p`); with a brush it stays on until you turn
  it off. Turned on for another tool, it goes off when you pick a brush. Even with it on, a chest or station with items
  stays [unless you say so too](#filling-and-clearing), and Flame Altars always stay. Copies and Blueprints leave altars
  out.
- **Admins:** when something protected stops a prop, its card offers **Include protected objects and zones** for that one
  change, and **History** offers **Undo it anyway** or **Redo it anyway** for that one step. When it stops a blueprint, the
  **Blueprints** card has the switch until your next change.
- **A change says what it leaves behind:** objects with special settings, objects Shaper can't place again at their size,
  and what is protected.
- **Water** goes only where you may build. After that it flows like the game's own water.
- **The server decides.** Your game only asks. Big changes run a slice at a time so the server keeps up. <kbd>Esc</kbd>
  or `/sh cancel` stops one; what it already changed stays, as one step `//undo` can take back. A cut or move goes back
  whole.

## Known limits

**Objects**

- **Props outside a base go at the next restart.** The game keeps placed objects only inside a base. Shaper says so when
  you place, move or copy one outside; build a Flame Altar there first if it should stay.
- **Props, loot chests and copies fitted to the ground can't be temporary.**
- **Picking an object up by hand places a fresh one** where you put it down, so an object with items or special settings
  can't be picked up. The hint says why.
- **An object can come back without its item.** When you undo or redo a move after the object was taken apart, it comes
  back but gives nothing when it's taken apart, because its item was already given.
- **A loot chest of the world loses its loot when you move, turn or remove it** before anyone has opened it. Shaper says
  so first.
- **A prop stretched unevenly** (taller than it is wide, say) can't be moved, turned or copied. `//set air` still clears
  it, and undo brings it back unstretched.
- **Resized props after a restart** show at their size, but the game gives them their normal size to bump into.
- **Mirroring** turns and moves each object to its mirrored spot, but a lopsided object can't be truly mirrored.
- **Things standing on an object** you take away, such as a lantern on a table: outside a base the game breaks them a
  moment later, and undo can't bring them back. So choose them too. The game also takes away an object you put in the
  air there. In a base they all stay where they are.
- **The invisible walls** show while you use the Props tool. **Always show wall outlines** in Props shows them with every
  tool.

**Undo and saving**

- **History is per session.** It is gone when the server restarts or when you leave.
- **Survival building turns undo and redo off.** So does a server with `historyEntries` 0.
- **Undoing water** takes back the water that is still where it was put, and says so when some has flowed away.
- **Temporary water** inside bases and kept areas stays anyway, because the game saves it.
- **Kept changes outside bases** show as extra Flame Altars in the game's world list. That's how the save keeps them; they
  aren't real altars. Settings lists what the save keeps, and **Release** lets one of yours go back to how the game made
  it. Areas of other mods show for admins only. When a world's kept areas take more than 64 boxes, Kiln saves them in
  fewer, larger ones, and ground you released between them can still be there after a restart.

**Size**

- **Very big changes take time and memory.** They run in parts, all in one undo step. Smoothing, levelling, raising and
  lowering look at the whole area at once, and so does `mask=surface`, so they only work on an area that fits in
  the server's memory. Your undo steps take up memory too, most of all after draining big lakes. They go when you leave the
  server.
- **Fit it to the ground** takes a building of up to 4,194,304 cells with its supports, at most 4,096 along one side. Kiln
  checks and makes the whole building at once, so a very big one holds up the server for a second or two.
- **Curves** hold up to 256 points. A round one has a radius of 0.5 to 64 cells; a flat one is 1 to 128 cells wide and
  tall. `size=` makes a point 10% to 400% as thick. Sweep slowly through tight bends.
- **Long diagonal curves** take longer than their size suggests, because Shaper reads the whole box around them. Split a
  very long one. Bases, zones, protected objects and kept areas go by the cells the curve really reaches; only a huge
  shape near one still counts by its box.
- **With a selection limit**, a shape much bigger than the limit is refused before the server counts its cells.

**Zones and language**

- **The row of blocks touching a zone** is refused with it, on every side, while the server runs Kiln 0.2.0-dev.33.25 or
  older, and water keeps one more row away. From 33.26 you can build right beside a zone; only water and new objects keep
  half a metre away from it.
- **On a dedicated server, chat answers name materials in English**, and object names are English in all of the server's
  messages. Typed commands take the English names.

**Removed trees** stay gone after a server restart. Not yet checked in a running game: whether players far away still see one
until they come closer.

## FAQ

**Do my friends need it?** Yes: everyone who joins a server with Kiln Shaper needs Kiln and the mod. Only players you
allow can use it; the rest just see the world.

**Does it work with Advanced Terrain Edit?** You can install both. They change the same parts of the world, so if
something acts up, try without one of them. ATE blueprints can't be imported.

**Does it cost materials?** Not by default. A server can turn on [survival building](#for-server-owners).

**The panel says my group can't use something.** The server's limits for you leave it out. Ask the server owner.

**Water editing isn't available?** Then Kiln can't edit water on the server's build of the game yet.

## Troubleshooting

### <kbd>T</kbd> does nothing

Shaper mode's key works only while you hold the **Shaper Wand** or a **Shaper Brush** (and the server lets you use
Shaper). Without one of them you see "Hold the Shaper Wand or the Shaper Brush to use Shaper mode. Type //wand to get a
wand." and the game gets the key. Type `//wand`, take the wand from your bag into your hand, then press <kbd>T</kbd>.

If you see no reminder at all, the server doesn't have Kiln Shaper, hasn't answered yet, or doesn't let you use it: ask
the server owner for `shaper.use`.

`/sh wand mode` turns Shaper mode on without the wand, and <kbd>T</kbd> always leaves it. If you removed the key,
`/sh wand off` leaves it.

### `//wand` does nothing

1. **Try `/sh wand`.** Everything you can type with `//` works with `/sh` too.
2. **Check what you typed.** `/wand` (one slash) and `// wand` (a space) go to chat as ordinary text.
3. **Look in `kiln.log`.** You should find `Kiln Shaper loaded.` and
   `Kiln Shaper commands: <N> registered (<M> // commands; /sh fallback available).`. If the first line is missing, Shaper
   didn't load. If `<M>` is 0, or you find `//wand is taken`, another mod has the command or `//` is off.
4. **Try without other chat or command mods.** One of them can take `//` lines before Kiln sees them.

<p align="center"><img src="docs/readme/divider.svg" alt="" width="100%"></p>

## How it works

*From here on, this README is for modders.*

Kiln Shaper is one mod with two halves. The **client half** has Shaper mode, the aim point, the outlines and previews, the
ring, cards and side panel, the keys, Plan View and the Blueprints on your PC. The **server half** makes every change to
the world. They talk over one Kiln network channel (`kiln-shaper:main`), or directly in a game that hosts its own world.

**Every change is a request**, from a click, a key, the panel or a typed command, and goes through one pipeline on the
server (`src/Server/RequestPipeline.cs`). The first "no" is the answer, in plain words. In this order:

1. The game and the server speak the same version of the protocol, and the action exists.
2. The player may use Shaper, the action's tab and its extra node, and what the request asks for: a preview, props, an
   import, refunds, protected things.
3. There is an area if the action needs one, it stays inside the world, and the world can be changed here.
4. Nothing else of theirs is still running, and they are within the rate limit.
5. The action's own check of what it is about to touch passes, and that is within the size limit.
6. They may build in every base it reaches, and no protected zone or object is in the way.

A change refused at once doesn't count against the rate limit.

**One plan for preview and change.** An action reads the cells and works out its changes with the game-free code in
`core/`. A preview sends that plan as coloured faces. A change writes the same plan in one Kiln.Build transaction, a few
blocks at a time over many ticks (`src/Ops/CellIo.cs`), with progress and cancel, and skips a cell that someone changed in
the meantime. That makes it one step in the player's undo history. The same arguments and seed always give the same plan.

**Nobody lists the actions by hand.** When the mod loads, the server finds every `IShaperOperation` class
(`src/Operations/OperationRegistry.cs`) and gives it a `/sh` action, a `//` command and a line in the help of its tab.

## Build from source

You need the .NET 10 SDK. Kiln's packages come from its public feed, set in `nuget.config`. Run every command from the
repository's root.

```sh
dotnet build -c Release                                            # the mod (warnings are errors)
(cd core.tests && dotnet test)                                     # the game-free core's tests
(cd tests && dotnet test --blame-hang --blame-hang-timeout 60s)    # the mod's tests, with Kiln.TestKit
dotnet build -c Release -t:KilnPack -p:KilnPackageOutputPath=dist/ # dist/kiln-shaper-<version>.kiln and its .zip
```

No test needs the game. The mod's tests run one at a time on purpose: they load the mod through Kiln's real loader, which
shares state across the process.

## Project layout

| Path | What |
|---|---|
| `KilnShaper.csproj`, `src/KilnShaperMod.cs`, `src/ShaperFeatures.cs` | The mod, its entry point and the parts it starts |
| `src/Server/` | The request pipeline, permissions and tiers, settings, material costs, kept areas, the way to Kiln.Build |
| `src/Client/`, `src/PlanView/` | Shaper mode, keys, aim, the hint row, client settings; the overhead view |
| `src/Protocol/`, `src/CommandLine/` | The messages between the two halves; the reader for typed commands |
| `src/Operations/`, `src/Ops/` | What an action is, the registry and the pipeline's traits; the actions, and reading and writing cells |
| `src/Panel/`, `src/Preview/` | The ring, cards and side panel; preview pages and faces |
| `src/Selections/`, `src/Tools/` | Area shapes and curves; the wand, the `//` commands with Tab completion, material names |
| `src/Site/`, `src/WaterOps/` | Fit it to the ground; water |
| `src/Props/`, `src/Chests/`, `src/Zones/`, `src/Tuning/`, `src/Share/` | Props, loot chests, zones and altars, tool tuning, Blueprint files and sharing |
| `src/Texts/`, `locales/` | Every text a player reads, and [how to add or translate one](locales/README.md) |
| `core/`, `src/Adapters/` | The game-free library (selections, masks, patterns, the maths of every edit, Blueprint files), and the bridge to it |
| `tests/`, `core.tests/`, `perf/` | The mod's tests (fakes in `tests/Fakes/`), the core's tests, speed measurements |
| `blocks/`, `icons/`, `art/` | The bigger hammer pieces, the item icons, the wand model's source |

## Adding an operation

Most actions are a function in `core/` and a small class in `src/`. As an example, a post every four cells:

**1. The function.** Add it to the `EditOperations` class in `core/Ops/EditOperations.cs`:

```csharp
public static List<CellChange> Posts(CellVolume volume, Selection selection, CellMask mask, ICellPattern pattern) =>
    Set(volume, selection, mask.And(new((_, p, _) => p.X % 4 == 0 && p.Z % 4 == 0)), pattern);
```

**2. The action.** Make a new file, `src/Ops/PostsOperation.cs`:

```csharp
using KilnShaper.Core;
using KilnShaper.Core.Masks;
using KilnShaper.Core.Ops;
using KilnShaper.Core.Patterns;
using KilnShaper.Core.Selections;

namespace KilnShaper.Ops;

public sealed class PostsOperation : PatternKernelOperation
{
    public override string Id => "posts";
    public override string DisplayName => "Posts";
    public override string Usage => "posts <material or mix> [mask=...]";
    protected override Func<CellVolume, Selection, CellMask, ICellPattern, List<CellChange>> Kernel => EditOperations.Posts;
}
```

**3. Its texts.** Add the name and the usage to `locales/en.json`, in the top-level group `"ops"`, word for word as
in the class. Add the same keys to `locales/ko.json`, in English if you don't speak Korean:

```jsonc
"posts": {
  "name": "Posts",
  "usage": "posts <material or mix> [mask=...]"
},
```

**4. Its tests.** Test the function in `core.tests/Kernels/OperationTests.cs` and the action in `tests/KernelTests.cs`; the
tests of Walls in both show how. Then run both test commands from [Build from source](#build-from-source).

Now `//posts` and `/sh posts` work. Tab completes the material because the usage starts with `<material`. The help lists
it, and preview, undo, limits and protection come from `KernelOperation`.

**A tile in the panel** is a separate step. Search `src/Panel/`, both language files and `tests/RingGroupsTests.cs` for
`overlay`, and add your action wherever that tool stands in a list.

**Other kinds of actions** derive from `ShaperOperation`. Set `Tab`, `Traits` (`Edits`, `Destructive`, `NeedsSelection`,
`Props`, `Read` and so on), `PermissionNode` and `Footprint`: the pipeline makes its checks from them. Write only through
`OperationContext.World`, and change nothing when `PreviewOnly` is set.

## Kiln APIs used

All of them are in Kiln 0.2.0-dev.33.7 (mod API 0.2.63), the oldest version Shaper runs on, but for two that Shaper uses
where the running Kiln has them: locked windows (33.25) and rings on the ground (`Render.CreateRings`, 33.27). See the
[Kiln API reference](https://frostdev.io/kiln/api/).

| Kiln | For |
|---|---|
| `Build`: `BeginTransaction`, `ApplyPatches`, `ReadInto`, `Load` | Reading the world, and writing a change as one undo step |
| `Build`: `Undo`, `Redo`, `History`, `Release`, `KeptChunks` | Undo, the History card, kept areas |
| `Build`: `PlaceProp`, `TryRemoveProp`, `PropsOverlapping`, `PropColliderBounds`; `BuildOptions.Scale` | Objects at their size and turn, and how far they reach |
| `Build`: `PlanSite`, `ApplySite`, `CheckPlacement`, `CheckPlacementZones` | Fit it to the ground, and what stands in the way |
| `Water`: `Fill`, `Clear`, `Column` | Pouring and draining |
| `Bases`, `RuleZones`, `AltarClasses`, `LootChests`, `Rules` | Base rights, zones, Architect altars, loot chests, tool tuning |
| `Schematic` | Blueprint files |
| `Permissions`, `Config`, `Players`, `Items`, `Blocks` | Nodes, settings files, who asks, material costs, the wand and the brush |
| `Network.Channel`, `Commands`, `Arg.Suggest`, `Chat` | Requests and answers, typed commands with Tab completion |
| `ToolInput`, `GameInput.HeldItem`, `KeyBindings`, `KeyInput` | Shaper mode's mouse and keys, what is in your hand, the Keys page |
| `Render`, `Crosshair`, `Camera`, `Hud` | Previews, the aim point, Plan View, the hint row and messages |
| `Ui` | The ring, the cards and the side panel |
| `BuildCursor`, `HammerMaterials`, `WorldTables` | Build in the air, any material on the hammer, the bigger pieces |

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
