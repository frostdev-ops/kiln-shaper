# Changelog

## 1.14.0 — Walls that hold water, and props along a line

Update the server and every player's game together. Kiln 0.2.0-dev.33.7 or newer is required.

- Invisible walls and floors can hold water. Turn on "Holds water" beside their size in Props: a pool, an aquarium or a dam then keeps its water. Inside a base it does so after a restart too; outside one the game removes the pieces then, like all props. Water finds every gap, so let the pieces touch each other and the ground. Slanted walls have to reach half a metre into each other.
- The walls and floors you already placed stay as they are: water runs through them. To change one, pick it up, turn "Holds water" on and put it down. Undo brings the old one back.
- Pieces that hold water are part of Kiln Shaper too: a world loses them if you remove the mod or go back to an older version of it.
- Walls and props can follow a line you draw. Mark a Curve or an Outline, and in Props set "Put it" to "Along the line": what you hold goes to the line, turned along it.
- "Whole line" puts a row along all of it in one go, and one Undo takes it away. Invisible walls and floors leave no gap, also at corners and bends. Walls and props stand on the ground you clicked, and a floor's top is level with it. On a curve, "Straight between points" makes the row go straight from point to point.

## 1.13.1 — Remove what you aim at

Update the server and every player's game together. Kiln 0.2.0-dev.33.7 or newer is required.

- Move, Turn, Copy and Remove in Props work on the object you aim at, without selecting it first. Before, the button stayed grey although the object's name and frame were shown. The card says which object it changes. A selection or a marked area still comes first.
- Alt + wheel no longer switches the game's shortcut bar. Before, holding Alt could put the wand away and end what you were placing. In Shaper mode, with a Shaper Brush in your hand, and while you draw an outline or a curve with the wand, Alt belongs to Shaper.
- The list in Props shows about 1,500 more objects: everything Shaper can copy, such as the huge waterwheels, trees, rocks and crafting stations. Loot and the game's unused leftovers stay out.

## 1.13.0 — Invisible walls, floors and roofs in your sizes

Update the server and every player's game together. Kiln 0.2.0-dev.33.7 or newer is required.

- Shaper has its own invisible walls and floors now. In Props, pick "Invisible wall" or "Invisible floor" and set its size, from 1 to 32 m each way. A floor works as a roof or a ceiling too.
- Set the size on the card, or with Shift + wheel (width) and Shift + Q + wheel (height or length).
- A piece stands on the ground you aim at, hangs under a ceiling, or touches a wall from the side. "On the grid" lines its faces up with the grid.
- To change the size of one that stands, pick it up, set the size and put it down. Undo brings the old one back.
- The game's own invisible walls are still there, now called "Game's invisible wall" and "Game's invisible block", with their sizes.
- The new pieces are part of Kiln Shaper: a world loses them if you remove the mod or go back to an older version of it.
- `//pos1` and `//pos2` take a place in metres too: `//pos1 x=100 y=20 z=300`. Before, they ignored those numbers and marked the spot you stood on. The points of `//polygon` and `//curve` take it as well, and `at=x,y,z` in cells works for all of them, as it does for `//paste`.
- The Position page in Props fits without scrolling while you move or copy something, also with the largest text.

## 1.12.1 — Invisible walls at their real size

Update the server and every player's game together. Kiln 0.2.0-dev.33.7 or newer is required.

- The outline of an invisible wall shows its real size and place. Before, it was much too small. The normal wall is 8 m wide and 12 m high, and starts 3 m below the point you put it on.
- An invisible wall in your hand shows the same outline, so you see where it will stand. Before, it was only a dot.

## 1.12.0 — Big builds, set down exactly

Update the server and every player's game together. Kiln 0.2.0-dev.33.7 or newer is required.

- New button for copies and Blueprints: "Put it on the marked corner". It's on the Paste page, and a small one sits beside "Place it" on a Blueprint. It sets the preview down with its lowest corner exactly on your mark (on a marked area: its lowest corner). Look at it from anywhere, turn or lift it, and press Enter. Good for putting a big build together piece by piece.
- With a prop in your hand, Alt + wheel turns it 5° a notch, and Alt + Shift + wheel 1°. It works in Plan View too.
- "Place more" (E) takes the object's rotation as well now, so the next ones stand exactly like it.
- Alt + wheel no longer moves your aim point, or resizes a shape or a copy with Shift, when what you hold can't use it.
- A pink line round the marked area shows where it meets the ground and buildings.
- The card says when the marked area holds no ground or blocks, and whether it stands on top of them or hangs above the ground.
- When Replace would change nothing because the material lies just under the area, it says so and how to lower the area.
- Shroud goo, lava, toxic goo and tar are called by name instead of "Cell 16". You can type `shroud_goo`, `lava`, `toxic_goo` and `tar` in commands too.
- The material picker no longer offers Water to tools that can't use it.
- Deleting a Blueprint on your PC also takes the copy the server made of it. Before, that copy stayed in the list, without a Delete button.
- Blueprints under "Your server copy" have a Delete button too.
- In a world you host, those copies go when you close the world. Before, they stayed until you closed the game.
- The help line of `//paste` says that `at=x,y,z` counts cells and that `x= y= z=` takes metres, as a map shows them.

## 1.11.2 — Aim at big objects

Update the server and every player's game together. Kiln 0.2.0-dev.33.7 or newer is required.

- You can put the crosshair anywhere on a big object to aim at it. Before, Shaper only found an object close to its own middle or foot, so a tall tree or a big wheel was hard to pick. A frame around a big object shows which one you aim at.
- Some of the huge waterwheels out in the world were missing from Shaper's list of objects. You can select, copy, move and remove those too now, and an area takes them when their axle is in it.
- With several objects close together, Shaper takes the one the crosshair is on. Before, it was the one whose middle was nearest.

## 1.11.1 — The right button on the Props card

Update the server and every player's game together. Kiln 0.2.0-dev.33.7 or newer is required.

- With a prop set down, the button under Move & copy > Remove said "Place it" and placed another prop. Now it is the button for removing again. The prop you were placing stays in your hand.
- When you open the Props card while a prop is set down, it shows that prop's page.
- Picking another prop on the card ends the preview of the last one. Before, "Place it" could still place the old one.

## 1.11.0 — Line up your Blueprints

Update the server and every player's game together. Kiln 0.2.0-dev.33.7 or newer is required.

- New switch for copies and Blueprints: "Line up with the last piece". The next one goes right beside the one you placed last, or on top of it.
- A copy or Blueprint shows its whole box, also after you set it down. Big ones have larger corners.
- Type `//sel` or `//shift`, and Shaper also says where the marked area starts, ready for `//paste at=`.

## 1.10.0 — A block grid for your area

Update the server and every player's game together. Kiln 0.2.0-dev.33.7 or newer is required.

- The Area card has a new switch, "Show block grid". It draws a square for each block of the marked area and shows the middle in gold: a block when the side has an odd number of cells, a line when it has an even number.
- The grid stays when you leave Shaper mode, as long as you are within 64 m of the area, so you can build by hand to it. It also shows in Plan View and while you aim the second corner of a Box, Oval or Cylinder.

## 1.9.1 — A Delete button for Blueprints

Update the server and every player's game together. Kiln 0.2.0-dev.33.7 or newer is required.

- Blueprints under "On this PC" have a Delete button. It asks before it deletes the file.
- Admins: when something protected stops a blueprint, the Blueprints card now has the switch "Include protected objects and zones". The message named "More options", which that card doesn't have.
- The same message after Delete or Ctrl+X names the tool whose card has the switch.
- Admins: picking a brush turns "Include protected objects and zones" off if you had turned it on for another tool. Turned on with a brush, it stays on until you turn it off, as before.
- The outline of the block you aim at before you set the first corner is brighter and thicker.

## 1.9.0 — Several Shaper Brushes

Update the server and every player's game together. Kiln 0.2.0-dev.33.7 or newer is required.

- Up to eight Shaper Brushes: Shaper Brush, Shaper Brush 2 and so on. Each keeps its own tool, size, strength and material, so you can have them side by side on your hotbar. `//brush new` gets you another, and so does the card's button while you hold the Shaper Wand. For Shaper Brush 2 to 8, the server and your game both need this version. With an older one on either side, only the first Shaper Brush works.
- A brush's circle lies on the ground itself, over every bump, edge and wall, where it was a flat circle before. This needs Kiln 0.2.0-dev.33.27 or newer in your game and one of the game's upscalers (DLSS, FSR, ...) on. Without them you see the flat, tilted circle of 1.8.1.

## 1.8.1 — Brushes lie on slopes and walls

Update the server and every player's game together. Kiln 0.2.0-dev.33.7 or newer is required.

- A brush's circle lies on what you aim at: tilted on a slope, upright on a wall, upside down on a ceiling. What is inside it is what the brush reaches. Before, it always stayed level.
- A big brush follows the ground around it and doesn't tip over every bump. Far away, the circle turns as soon as your aim rests.
- In Plan View the circle stays level, as you look from above.

## 1.8.0 — Easier tools, safer bases

Update the server and every player's game together. Kiln 0.2.0-dev.33.7 or newer is required.

We went through every part of Shaper for this version. These are the things you may notice.

**New and easier**

- Shapes, copies, Blueprints and props are placed the same way: click to see it there, click the preview or press Enter to make it, right click to pick it up again.
- The tool cards fit on the screen without scrolling, also on a small screen with big text, and their main button is always in view.
- Each tool remembers its own size, height and amount.
- The rows at the bottom show your tool, its size and material, and what each key does right now. A controller button you set shows beside its key.
- The tool ring has bigger names and says what each tool does.
- Buttons say what they do: "Fill it", "Clear it", "Place it".
- A preview no longer runs out while you look at it, and Esc stops a change that is being made.
- Ctrl+V puts your copy in your hand at the crosshair.
- The outline in your hand is the real shape, also for copies, arches and lines.
- Middle click gives the material you aim at to the tool you hold.
- New: Remove objects takes the objects and leaves the ground and the blocks.
- Arch stands across your view, as deep as you like, and can open the wall it stands in. An arch of even width now fills its area to the top.
- Thick line can run from one point to another.
- Raise, Lower and Level for an area follow the ground you marked and leave cellars, caves and cliffs alone.
- An arrow at the marked area shows which way Move and Repeat go, and the low side of a Wedge. Chosen props move left, right, towards you or away, no longer by compass.
- Blueprints, Props and Settings open on what you came for.
- Saving a Blueprint from its card never replaces another without asking.
- "Site fit" is now called "Fit it to the ground" and stands on the Paste card as one switch. Its details are under More options.
- History has Undo and Redo side by side, calls every change by its tool's name and shows how long ago it was.
- Refusals stay until you can read them and say what to do next. Admins read which switch includes protected objects.
- Admins can place, move and remove props, undo and redo past something protected from the panel, one change at a time, without typing a command.
- Chests that may hold items stay, and the card tells you. An admin can take them along for that one change; Undo brings them back with everything in them.
- Clearer words everywhere, in English and Korean.

**Bases, zones and protection**

- Protected zones now stop ground and block changes too, not just objects and water. An admin can still change everything inside one with "Include protected objects and zones", objects as well, except when a copy is fitted to the ground. You can build right beside a zone when the server runs Kiln 0.2.0-dev.33.26 or newer; only water and new objects keep half a metre away. On an older one, the blocks touching a zone count as part of it, and water keeps one more row away.
- A protected zone also stops a new loot chest and releasing a kept area, however small the zone is. Undo and redo of objects, water and loot chests follow the zones too.
- Undo and redo follow the same rules as every other change: other players' bases, own bases only, and protected Flame Altars and chests. A step that isn't allowed stays in your history.
- Copying a build in a base, or saving it as a Blueprint, now needs the same right as changing it. Admins copy anywhere.
- Building in the row of blocks right beside a base works when you may build in that base. Beside someone else's base the preview already says no and names the base; before, it looked fine and Enter was refused. Water keeps one more row away from it.
- Brushes, Make path, Fill hole and round areas are checked only where they reach, not in the whole box around them. A full chest in a cellar under the path, or a Flame Altar, a zone or someone's base beside it, no longer stops them.
- Move is stopped only by what lies at the old or the new place, not by a base, a zone or a Flame Altar between the two.
- A change that is partly inside a protected area says so instead of "done". Replace into Water does too.
- A chest whose contents can't be checked counts as protected.
- Clear, Lower, Dig, Cut, Move and every other tool that takes ground away no longer take it from under a full chest or a Flame Altar that stands right on top of the area. You can still repaint or swap the floor under it, and smooth it as long as it sinks less than 3 cm.
- Undo and redo don't take the ground from under a full chest or a Flame Altar that was put there since. The step stays in your history. One that stood there before your change doesn't stop its undo.
- Releasing a kept area is refused while a full chest or a Flame Altar stands in it or right on top of it. An admin can include it, as with a zone.
- "Include protected objects and zones" goes off when you change servers or lose your admin rights. Before, the server then refused every change.

**Big changes and what happens when they stop**

- Marking a very large Ball, Oval, Cylinder, Outline or Curve no longer freezes the game or the server. Its cells are counted in a moment, and Stop, `/sh cancel` or marking another area ends the count.
- On Linux and on servers that run under Wine or Proton, big edits, previews, copies, water and Blueprints no longer make the game or the server stand still while Shaper works on them.
- A click more than 512 m from the rest of an area starts a new one there, and Shaper says so. A corner you left behind before travelling no longer makes an area across half the map. An outline or a curve of three or more points only goes at a second click. What you type still goes any distance.
- When a paste, cut, move or fill has to stop partway, Shaper says how much stands, and that Undo takes it back where undo is on. Before, it could say that nothing was changed, and a piece could stay behind after an undo.
- When you cancel a change, what is already made stays, as one step you can undo. A cut or move goes back whole, also when part of its area unloads or when you leave the server. If the server itself stops in the middle of a move, no block is lost any more; some may be there twice. Objects on their way then can still be missing.
- Clearing, cutting, moving or pasting a furnished room outside a base no longer loses the small things that stand on its tables and shelves, also right after a paste or an undo. With many objects placed a moment ago, Shaper first waits a moment, until the game knows what each one stands on.
- Replace into Water no longer leaves an empty hole now and then. Where the game takes no water yet, Shaper pours again a moment later, and if it takes none at all, your blocks come back.
- Clear and Fill work on a big area too when the server's free memory is in small pieces. Before, they could say there wasn't enough.
- When a change, copy, paste or blueprint finds no room in the server's memory, Shaper frees what isn't used and tries once more before it says no.
- Survival building gives back exactly the materials that weren't used, also when you cancel, or leave before a build ends. What it still owes you comes the next time you use Shaper.
- Stop and `/sh cancel` also end a copy, turning a big copy, a preview, a row of undos, an area that is still loading, and work on a Blueprint you save, send, fetch or fit to the ground. A preview you drop stops on the server too.
- The preview of a very big area is no longer given up after 25 seconds, and Enter says when the preview isn't ready yet. For a huge area the preview says how many cells it changes at the most.
- Big changes in a Ball, Oval or Cylinder skip the empty corners around it, so they finish sooner.
- Changes, undo and the preview of a copy you move about cause shorter hitches on a server with many trees, rocks and props. The first use of a tool after a server start makes the server pause for less time too.
- Smooth, Level, Raise and Lower area, copies, moves and saving a Blueprint tell you right away when an area can't fit in the server's memory, before they load it. When the memory runs out later, Shaper says that too instead of giving no answer. When your own undo steps take up a lot of it, as after draining big lakes, it says that as well: they go when you leave the server.
- Filling, replacing or removing more than the server's memory can hold stops while it can still be undone, and says how many cells it changed. If an undo runs out of memory partway, undo again and it goes on.
- When many players edit at once, their edits share the server's time instead of adding up. You can run one copy or Blueprint save at a time, next to one change.
- An area that goes past the edge of the world is refused at once.
- A change that is refused at once no longer uses up one of your changes a minute.

**Undo and kept areas**

- Releasing a kept area no longer releases other areas inside its outline, such as another player's build in the corner of an L. Release always takes the area you looked at, and asks you to look again if it changed since. A typed `/sh release` needs a number you have seen in `/sh kept`.
- The list of kept areas shows what the save really keeps, and `/sh kept` says where each area is.
- The History card goes back to any change it lists, shows every change the server keeps, and stays where you scrolled to.
- An undo that stops because part of the area isn't loaded says so. Go closer and undo again to finish it.

**Shapes and ground**

- An aimed shape is built exactly as its ghost shows. A tall Oval was cut off at its width, one with an even height came out too narrow, and a Thick line came out thicker than its ghost.
- Raise, Lower and Top layer follow natural slopes. They used to turn them into steps, or leave a hollow layer or a gap.
- Raise, Smooth and Level, and the ground brushes, add the material you see on top when you pick none, not the soil under the grass.
- Thin slanted lines have no gaps, and hollow shapes with thick walls take a moment instead of a minute.
- `//fill` looks through less ground. `//fill`, `//fill water` and `//drain` stop at the bottom of the world.
- Drain goes over a pool or a small lake again when part of the water flowed back in the meantime, still as one undo step. When a good part of a wide lake is left at the end, it says how much, so you can drain again. Undoing a drain brings back only part of the water, more than before; the answer says how much.
- Recolour gives the same answer for the same mix every time.
- Smooth area and Level area work after you turned a brush's strength down to 0 %.
- `//masonry` with `anchor=` builds the whole shape on the anchor. A path leaves everything alone that your mask leaves out.

**Tools, cards and the side panel**

- When the server turns something down, you hear why: for a copy, a corner, a brush stroke, a shape or a Blueprint, also with the card closed. A held brush says it once, not at every step.
- Picking one material ends an older mix. Before, the card named the new material and the change still used the mix. While a mix is on, the card and the side panel say so.
- The material picker shows every material, in your game's language, finds them by their English names too, and starts at the top after a new search.
- Long messages and the names of tools, materials and objects are no longer cut off, also with large text.
- With Kiln 0.2.0-dev.33.25 or newer, the side panel stays where it is: it can't be dragged away or resized by accident.
- The side panel says why a tool is greyed out, its hints show your own keys, and all of Undo and Redo can be clicked at every Windows display scaling.
- After "Clear UI placement" in Kiln's settings, Shaper's cards fit themselves to each tool again without a restart. The side panel follows "Match game UI scale" at once.
- Shaper does less work while you don't use it, and its ring, cards and big previews are less work for your PC.

**Keys, mouse and controller**

- In Shaper mode, sampling a material with the middle click works reliably again. It was cancelled a moment after the press, before the server could answer.
- With the Shaper Wand or Brush in hand, clicks no longer swing your weapon after you have opened a menu or the chat.
- T (or your own key) turns Shaper mode on with the Shaper Brush in your hand too, and always turns it off again.
- If a sample switched your Shaper Brush to Paint, Esc takes you back to the tool you had. Once you paint, Esc is the game's again.
- Shaper's shortcuts work on controller buttons in Shaper mode; set them on Kiln's Keys page. With a controller, tools, materials and buttons say what they are and why one is locked.
- A slow mouse can take the tool ring back from the stick or the wheel.
- Changing how far the aim point sits in the air counts right away, without a restart.
- Opening Kiln's menu ends a held brush stroke. It used to go on painting behind the menu.
- When you join another server, your marked area there shows at once, Curve mode is off, and nothing from the last server is left waiting for Enter.

**Blueprints**

- "Fit it to the ground" works for loaded Blueprints that have objects in them. When it can't go somewhere, it says why in your language. While the ground there is still loading, the preview looks again by itself.
- A Blueprint keeps the shape of a sphere, curve or outline. Pasting it with air clears only that shape, not the box around it, and one saved without terrain no longer digs out the ground. This counts for Blueprints saved from this version on.
- Pasting something right where you copied it no longer puts a second copy of every object on top of the first.
- A click on a Blueprint always places the one you clicked, also after you replaced it with its newer version. Moving a slider afterwards no longer swaps it for the ground brush. If its file was changed or deleted since Shaper read it, Shaper says so and shows the new list. If the server doesn't answer, you can try again after 30 seconds.
- The Blueprints card has room for its list again, no longer cuts names short, and opens without a hitch when you have many saved Blueprints. Server libraries with more than 96 Blueprints are listed completely.
- Every player can send and fetch Blueprints at the same time. Before, four transfers blocked everyone else.
- Fetching a share code again keeps your own changes to that Blueprint. The download is saved next to it. The key that lets you take back a Blueprint you shared is no longer lost when its file can't be read for a moment.
- A Blueprint with settings for fitting it to the ground can be saved to your PC and to the server library; sharing it leaves those settings out. Blueprints with more than 50,000 objects can be saved.
- Loading Blueprints from your PC no longer pushes out the copies you saved on the server.
- A file that claims far more cells than there is memory for is refused before it is opened.

**Props, loot chests and zones**

- When a zone stops you from placing, moving or removing an object, the answer names the zone. An admin reads how to do it anyway.
- Undo and redo no longer give an object's item, or a loot chest's loot, a second time, also after several moves in a row. When an object comes back without its item, Shaper tells you. You no longer lose an item either when equal objects stood on the same spot.
- Shaper no longer promises that props outside a base stay: the game removes them at the next restart. Placing, moving or copying one there says so before and after.
- Moving, turning or removing a loot chest of the world that nobody has opened yet now says that its loot is lost, so you can open it first.
- Removing many props no longer makes the server stutter, and moving, turning or copying many makes it stutter less. One that somebody else used in the meantime stays where it is.
- A large marked area no longer stops you from placing a prop, or from moving the one you aim at, hold or have chosen. The number of chosen props is right again after you remove some, undo, or mark another area.
- The outlines of the game's invisible walls show only while you use the Props tool or its card. To see them with every tool, turn on "Always show wall outlines" on that card or in Settings.
- Setting a zone with a name that already exists says that it replaces that zone and its rules. Jumping to a zone puts you on the ground at its middle, foot or top. If there is none, you go back to where you were, and the Zones card says so.
- Messages about loot chests you set up say where to clear their settings.
- Searching in Props and Loot chests no longer fails when you type a longer word.

**Plan View**

- Holding a brush now paints while you move the pointer, on any connection, and a click always lands on the cell you clicked.
- Previews, brush rings, ghosts and props now show and go where you point. Before, they were drawn for your character's view.
- It no longer opens without its overhead picture after you closed it, or opened a menu or the chat, while the view was moving.
- The view no longer keeps moving after Alt+Tab with a key held, and no longer stops finding the ground after you turned the wheel while looking at the sky.
- Shift + wheel and Alt + wheel change the brush instead of zooming, and "Move at the edge" is remembered.
- The pointer also says when a protected zone is in the way, long messages beside it wrap, and it looks again by itself where the ground wasn't loaded yet.
- `/sh plan on` typed in the chat works.

**Language**

- Blueprint tags and more messages are in your game's language, also why an object can't be placed or removed. On a dedicated server the panel now names materials in your language as well: costs, what is missing and the brush's settings. Chat and typed commands still use the English names.
- Korean: the replies to grow, shrink and move, and the brush's left click, use the right words.

**For server owners**

- A group with a misspelled tier in the settings gets the limited tier instead of builder, and the server log names the line.
- Changed limits and undo depth reach players who are already online.
- A tier's size limit now covers every box, and how much ground `//fill water` and `//path` look through.
- A refusal names only the bases, altars and full chests near the player, also when a copy is fitted to the ground and in Plan View.
- Uploads need the right to import and are limited in size.
- `/sh help` leaves out object actions for a group that may not change objects.
- Shaper no longer offers Undo where it is off, or while players pay for materials. When the server's store of temporary changes is full, it says so and names Kept as the way on.
- Copying, saving Blueprints, the server library, aiming a copy that fits itself to the ground and very large water areas are less work for the server.

## 1.7.2 — Lighter brushes

Update the server and every player's game together. Kiln 0.2.0-dev.33.7 or newer is required.

- Brushes are much less work for the server. Since 1.7.0, every dab of a held brush measured all the objects in the loaded world to look for Flame Altars and full chests. That could make the server stutter and pull you back while you move and shape at the same time. Thanks to Wulfhram for the report.
- A brush now looks for Flame Altars and full chests by where they stand, as it did before 1.7.0. One that stands inside the brush's reach still stops it; one that stands just outside no longer does, even if part of it sticks in. Area tools, shapes and pastes still count the whole object.
- Moving the pointer in Plan View is less work for the server in the same way.
- Copying, cutting or saving an area with many objects in it measures them together instead of one by one, which is less work for the server too.

## 1.7.1 — Side panel fixes

Update the server and every player's game together. Kiln 0.2.0-dev.33.7 or newer is required.

- The side panel fits its words now. On many screens, for example with Windows display scaling above 100 %, its tabs broke words in two, the Brushes | Area switch, the third column of tools and its messages were cut off on the right, and it scrolled when it did not need to. Thanks to Echo D. Void for the report.
- The gold frame around the side panel, bigger than the panel itself, is gone, and the check mark no longer covers the words on the tabs.
- Where there is little room, the side panel keeps as much of your Text size as fits. It may cover the spot where a card first opens (you can drag the card away) or use the other edge of the screen.
- With a Shaper card open, the side panel says "Pick a ground tool here" instead of naming the card as if it were the tool in your hand.
- New: Shift+F2 shows or hides the side panel in Shaper mode, and a message says how to get it back. Change the key on Kiln's Keys page (Shaper: show or hide the side panel). Thanks to Echo D. Void for the idea.
- Undo and redo now say when something was left behind, such as an object that changed since, a container with items in it, or items that didn't come back into a container.

## 1.7.0 — Tool ring groups, the Wedge and a side panel

Update the server and every player's game together. Kiln 0.2.0-dev.33.7 or newer is required.

- The tool ring's outer band is shorter. Fill & replace, Shapes and Ground show groups first: Fill & clear and Walls & floors, Solids and Rooms, Brushes and Area. Opening a group shows its tools in the same band, in place of the groups. There is no third ring.
- To go back to the groups, pick Back at the start of the band, or press Esc (B on a controller). With the ring open, the mouse wheel (LB and RB on a controller) moves along the band.
- The mouse's Back button goes back one step in the tool ring and Shaper's cards, like Esc.
- Letting go of Tab on a job's slice still picks its first tool, and the number keys still open each job's card.
- Inside Ground's groups the tiles say Raise, Lower, Smooth and Level, and the middle of the ring says which kind (GROUND · AREA or GROUND · BRUSHES). The badge, toasts, strip, undo and cards keep the full names.
- Pointing at a group or a tool in it, the middle of the ring says what that group does. Fill & clear and Walls & floors hold separate tools: for the whole area, or for only part of it.
- The middle of the ring no longer cuts its description short at bigger Text sizes. Where room is short, the number key under it makes way first.
- The Area slice of the ring is now called MARK AREA. Its card is still called Area.
- Round column is now called Cylinder everywhere, zones included.
- Thanks to HadToRegister for the design and the Back button.
- New **Wedge** shape (Shapes → Solids): a ramp that starts at nothing on its low side and is full height at the back. By default its low end faces you (Face me); you can also pick north, east, south or west in its card, or press R to turn it while you aim. Ground materials make a smooth, even slope, and building blocks make even steps.
- The Wedge's slope is **Free** (make it taller or shorter for a steeper or gentler slope) or 15°, 30°, 45° or 60°. With an angle, it climbs at that angle and then runs flat to the back once it reaches the top, like the roof options in the building tool. While you size it, the tool strip shows the slope, for example "Slope 27° · rises 0.5 per block". To sink a wedge into the ground, move it down with Q + wheel before you place it.
- Typed: `//wedge <material> [radius] [height] [facing=north|east|south|west] [angle=free|15|30|45|60]`. Any whole angle from 1 to 89 works too. Thanks to HadToRegister and Wulfhram for the idea.
- Names under the picture tiles in Shaper's cards are no longer cut short at bigger Text sizes: the tiles spread out to make room.
- New: a side panel at the edge of the screen in Shaper mode. Its Terrain tab has the ground brushes (Raise, Dig, Smooth, Level, Paint, Swap material) and the area tools, with their Size and Strength, materials, the eyedropper, and Undo and Redo. Its Blueprints tab shows your saved blueprints: click one to place it. It uses the tool ring's names, and a pick on either one shows on the other.
- The side panel never takes the mouse while you play. Press F2 to use it, and F2, Esc or the mouse's Back button to go back (change the key on Kiln's Keys page). With a Shaper card open you can click it straight away. Fold it to a small tab, move it to the left edge, or turn it off under Settings → Display → Side panel.
- Thanks to Echo D. Void for the idea.
- A curve or round area no longer refuses because a Flame Altar, a full chest or someone else's base sits near it but outside the area. Only what the change really reaches counts. When something is in the way, the message says how far and which way it is. Thanks to Wulfhram for the report.
- A Flame Altar or a full chest whose middle is just outside the area, but whose body reaches into it, is now protected too. Masonry still checks the whole box around a curve or round area, because it builds in all of it.
- For admins, that message now says how to change it anyway: in the panel, "Include protected objects in this change" under More options on the tool's card (it turns off after each change, and now says so); in a typed command, add -p.
- The Curve card says how to build your road or wall and has a button to fill it. Thanks to Wulfhram.
- The bottom of every card fits its words: no more scrolling or half-cut messages, and the messages there are shorter. Esc's button says what Esc really does next, and a message about another tool goes away when you switch cards. The material picker's Done button stays in view while its materials scroll, and each material in it shows its name when you point at it (thanks to Echo D. Void). More options stays open when you switch cards while one of its choices is on.
- When the middle-click sample switches your tool to Paint, the message now says so plainly: it names Paint and the material, and how to go back ("Esc: back to Level"). Press Esc right after it to go back to the tool and material you had before (and your mix, if the sample replaced it). Once you paint or pick another tool, Esc puts the tool away as before. The Shaper Brush held outside Shaper mode says it switched to Paint too.
- In Shaper mode, the mouse's Back button (Mouse4) now goes back one step in the world as Esc does, as it already did in the tool ring, the cards and the side panel. It is left to the game when Shaper has nothing to go back from, when you gave Back another key, or when Mouse4 is one of Shaper's own keys.
- Korean: the material sample's texts now use the same words as the tools (칠하기, 재료).
- Holding the Shaper Brush from `//brush`, the hint row now shows that the mode key (T) opens Shaper mode, where the tool ring and its settings are.
- Level and Smooth from the ring, the cards or the side panel always reshape the ground with the material already there. A material picked for Paint or Raise, or sampled with the middle click, never goes with them.
- Hovering a material in the side panel shows its name.
- Thanks to Echo D. Void for the report.

## 1.6.1 — Bigger text in the tool ring

Update the server and every player's game together. Kiln 0.2.0-dev.33.7 or newer is required.

- Shaper has its own Text size setting (Settings → Display: Same as Kiln, 80%, 100%, 120% or 140%), so the tool ring and Shaper's text can be bigger without changing the rest of Kiln. By default it follows Kiln's Text size. Thanks to HadToRegister for the request.
- The tool ring and the rest of the text Shaper draws itself follow that size: the tool strip, the Shaper mode badge and its messages, the hint row, Plan View's bar and the names and labels Shaper draws on its cards (Kiln's own buttons, switches and notes on the cards keep Kiln's Text size). At a bigger size these rows get taller and the ring gets a little smaller to make room for them.
- Tool names in the ring's outer band no longer get smaller to fit. When a tile is tight, its picture gets smaller first, then the name takes two lines, then the small line under the name (such as "Brush") is left out, and only then is a long name shortened with "…". The middle of the ring always shows the full name of the tool under the pointer.

## 1.6.0 — Building on slopes, Paint and Blueprints

Update the server and every player's game together. Kiln 0.2.0-dev.33.7 or newer is required.

- Preview a prop at its model's size, orientation and offset as you aim and before you confirm. Missing model data leaves a marker at the placement point. Thanks to Avagdu for the request.
- Survival edits check the player's material unlocks before taking items. Thanks to HadToRegister for the request.
- Fit a pasted build to a slope. Choose where to clear space and where to add supports, then preview the cost and any blocked areas before placing it.
- Middle-click to sample terrain or building material into Paint. You can rebind the shortcut. An active mix stays in place until you choose to replace it.
- Browse more than 24 Crucible results, find builds by code, tag or builder, and preview a Blueprint before placing it. Saved copies keep their credits offline. Shaper asks before replacing a changed copy.
- Clearer, more responsive menus. Buttons and tiles light up on hover, press in when clicked and mark the chosen option. Locked tools show a padlock and say why. A status light shows when a preview is building, ready for Enter, placing, done or turned down.
- The tool ring opens, highlights and closes with smooth motion, and its centre names the tool under the pointer. The tool strip slides in and shows the tool's state.
- No more gold box while brushing. A brush shows a ring on the ground at its size, with its edge and strength, and each dab ripples. Aimed tools show a box that follows your aim, the second corner shows the area it will make, and the prop under the crosshair is highlighted.
- Plan View can be turned on from Settings → Display.
- Sphere, oval and round column areas are now made in their own shape. Before, the corners always made a box. A sphere is its centre (left click) and a point on its edge (right click). Outline areas are drawn point by point. The Area card shows the steps for the chosen shape.
- The area and its points show in Shaper mode, and outside it only while you hold the Shaper Wand. The "Keep selection visible" setting is gone.
- Picking an area shape on the tool ring takes you straight back to the world to make it, and a toast says the clicks. The Area card's "… where I aim" buttons put the corner, centre, edge or outline point where you aim, not where you stand.

## 1.5.2 — Smooth ground, custom shortcuts and precise turns

Update the server and every player's game together. Kiln 0.2.0-dev.32.23 or newer is required.

- Smooth brushes and Smooth area now move terrain from peaks into supported dips. Level ground stays level
  through repeated passes, including across brick edges. Thanks to Reaper8U for the slope and hole report.
- Change Shaper's shortcuts in Kiln's Keys page, including the tool ring, panel actions, wheel combinations and
  tool controls. You can also bind keys for the two mouse actions. Thanks to ewabsgm for the request.
- Choose yaw, pitch or roll, enter the degrees per click and turn props clockwise or counterclockwise.
  The clipboard turns in either direction in quarter turns. Thanks to Avagdu for the suggestion.
- Pasted world loot chests now skip the first loot roll by default. Server owners can enable
  `allowPastedChestLoot` to let the game roll. Copying a chest never duplicates its inventory.
- The launcher can find new releases on GitHub and open Shaper's Nexus page.

## 1.5.1: copy takes the game's landmark pieces, T tells you to hold the Shaper Wand, and R, M and Q + wheel move the paste preview

Needs Kiln 0.2.0-dev.32.23 or newer, as 1.5.0. Update both the server and every player's game: the copy, chat and
`//rotate` fixes below are the server's (a 1.5.1 game on a 1.5.0 server gets the rest).

- **Pressing `T` without the Shaper Wand now says what to do.** Since 1.5.0, `T` turns Shaper mode on only while you hold
  the Shaper Wand, and without it the key did nothing at all. It now shows "Hold the Shaper Wand to use Shaper mode (type
  //wand to get one)", once per press and at most every few seconds, and the game still gets the key. Nothing else
  changes: with the wand in hand `T` works as in 1.5.0, `T` always leaves Shaper mode, and `/sh wand mode` still turns it
  on without the wand. Thanks to AlphaNovaLight for the report.
- **R, M and Q + wheel now change a paste preview you can see.** When you placed a blueprint from the Blueprints window
  (or used Paste or Ctrl+V), the preview stayed as it was: `R` and `M` turned the copy only for the next paste, and
  `Enter` still placed it unturned. Now the preview turns or mirrors as soon as the server answers, and `Enter` places
  what you see: pressed right after `R` or `M`, it waits for the new preview ("The preview isn't ready yet") instead of
  placing the old one. `Q` + wheel moves the preview up or down instead of hiding it (a fast wheel asks the server a few
  times a second, so `Enter` waits for the last move). With no preview showing, `R` and `M` say that the copy was turned.
  Thanks to AlphaNovaLight for the report.
- **A copy now takes the game's own landmark pieces, and says when one is out of reach.** Copying a Shroud Elixir Well's
  entry tower brought the pillars and the spiked log but not the spiky crescent crown on top, without a word. The crown
  (and the game's big statues and the lore monolith) is a game object whose name Shaper didn't count as an object, so
  every area edit passed over it like the world's hidden logic. Copy, cut, move, Blueprint save and `//set air` now take
  them like any other object. Shaper takes an object by the point it stands on, and the crown's point is 43 m below it,
  near the well's floor: a copy of only the tower's top now says "1 large game piece was left out ... Select down to that
  point to copy it". Thanks to the player who sent the screenshots.
- **Long answers stay up longer and also go to chat.** A copy's answer with its notes (what was left out and why) faded
  after 4 seconds, too soon to read. Messages now stay up for as long as they take to read (up to 15 seconds), and a long
  answer of several sentences to a copy, Blueprint save or edit from Shaper mode or the panel is also put in your chat
  (up to three in a row, then one every four seconds, so a repeating tool can't fill it). Short answers, previews and
  brush strokes stay out of chat.
- **`//rotate` and `//flip` typed in chat now turn a paste preview you can see.** They turned the copy on the server, but
  the preview on screen kept the old one, and `Enter` placed it unturned. The preview is now built again from the turned
  copy, as after `R` or `M`; and if `Enter` reaches the server before the new preview, it places nothing and says "The
  clipboard turned or changed after this preview". The same goes for a preview made before a new copy, cut or Blueprint
  load: preview the paste again.

## 1.5.0: survival costs, paths, clear cube, wand gate, smooth fix, and terrain=no blueprints

Needs Kiln 0.2.0-dev.32.23 or newer, as 1.4.0 and 1.4.1. Update both the server and every player's game.

- **Blueprint `terrain=no` / `noterrain` option.** Save and export building-only blueprints without terrain voxels via
  `//bp save <name> terrain=no` (or `noterrain`) and matching toggles in the Blueprints panel and export UI (thanks
  kasperfinn).
- **Survival material costs.** Optional survival mode requires and deducts building materials from your bag and base
  storage, hardened against undo duplication, overbuilding, and container access.
- **Follow-ground path tool (`//path`).** Build curved terrain or block paths that follow the ground along a curve
  selection.
- **Point-and-clear Clear Cube tool (`//clearcube`).** Aim and clear a cube area around your target with a dedicated tool
  and command.
- **Wand-gated Shaper mode (`T`) & `//wand` diagnostics.** Pressing `T` now checks that you are holding the Shaper Wand
  (with server-verified mode grants), startup logs report registered command counts cleanly, and docs/help clarify the
  `/sh wand` fallback.
- **Smoother terrain without ghost voxels.** The Smooth brush no longer inflates flat air across brick boundaries and
  decays leftover sub-isosurface haze cleanly.

## 1.4.1: the tool window stays where you put it

Needs Kiln 0.2.0-dev.32.23 or newer, as 1.4.0. Update every player's game. The server can stay on 1.4.0, unless it is
set to turn away players whose mod versions differ from its own: then update it too.

- **The tool window now stays where you put it and keeps its size** when you close and reopen it or switch tools, and
  after you restart the game. The same goes for the material picker. Until you move or resize them, Shaper still places
  them for you. If you change your resolution or UI size and a window would end up off the screen, it is moved back
  onto the screen instead of being reset. Thanks to McConnen for the report.

## 1.4.0

Needs Kiln 0.2.0-dev.32.23 or newer. Update both the server and every player's game.

- **Kiln Shaper speaks Korean (한국어).** Shaper's menus, hints and messages follow the game's language, and a server
  answers each player in their own language. The Korean texts are machine-drafted; corrections are welcome. Other
  languages need only one more file in `locales/`.
- **Kiln Shaper now ships as a single `.kiln` file.** Install or update it in one step: double-click it, drag it onto
  the Kiln launcher, or copy it into `kiln/mods/`. Your settings and saved blueprints are kept. If you copied an older
  Shaper in by hand, delete its `kiln-shaper` folder, or the old folder is used instead of the new file.
- **Blueprints and copies can now be larger than about 4 million cells (needs Kiln 32.23).** `//bp save` and loading
  a blueprint no longer stop at 4,194,304 cells; only an area too big to hold in one piece (about 2 billion cells) is
  refused. A big blueprint can use more than your usual share of the server's blueprint memory: only your own older
  blueprints make room for it, and the server owner's memory setting still applies.
- **The Tab tool ring waits for you to move the mouse**, follows the pointer inside the game picture, and cancels when you let go in the centre or outside the tools.
- **Choosing or copying a prop puts the other tool away**, so clicks work on the prop alone and the tool strip shows what you are really using.
- **Dig, Smooth and Level now leave the material on empty ground cells as the game does**, without showing those invisible changes as blue repaints; this may help with dark patches on smoothed soil.
- **Clear floating bits only also repairs leftover material on empty ground cells**, without reshaping connected ground or changing building blocks.

## 1.3.3: clean building blocks

Needs Kiln 0.2.0-dev.32.18 or newer. Update the server (in single player, your game is the server).

- **Building blocks come out clean.** Fill, Walls, shapes, curves, Replace and brushes placed building materials (refined
  stone, bricks, planks ...) with the game's full weathered look: moss, broken blocks and rubble. They now come out
  clean, like blocks placed with the hammer. To clean a wall you already made, fill or Set it again with the same
  material. Recolour still keeps a block's existing look.

## 1.3.2: the tool ring stays open while you hold Tab

Needs Kiln 0.2.0-dev.32.18 or newer. Update every player's game (the server can stay on 1.3.1).

- **Holding Tab keeps the tool ring open again.** Since 1.3.0 the ring could open and close at once while Tab was
  still held. Now it stays open until you let go; release over a tool to pick it. A quick tap still leaves it open
  for clicks, and Tab again closes it. Alt-tabbing away while holding Tab puts the ring away without picking anything.

## 1.3.1: clear floating bits

Needs Kiln 0.2.0-dev.32.18 or newer. Update both the server and every player's game; the repair needs the server on 1.3.1.

- **Smooth, Level and Dig no longer leave tiny floating bits of ground** just above the surface, which may cause dark
  shadow patches. Weak Smooth now always keeps making progress instead of stalling. Weak Raise brushes still build up
  ground in the air as before.
- **Clear floating bits without changing the shape.** Open **Ground → Whole area → Smooth area**, mark the spot and
  the air above it, and turn on **Clear floating bits only** (or type `//smooth fragments=yes`). It removes only
  detached, nearly empty bits; connected ground and buildings stay. Preview and apply it like other area tools; Undo
  takes it back.

## 1.3.0: a new tool ring, clearer cards, and water that fills and replaces

Needs Kiln 0.2.0-dev.32.18 or newer. Update both the server and every player's game.

### The tool ring

- **Clearer tool picking.** Tools unfold in a concentric, curved outer band following the hovered slice, with real gaps
  instead of overlapping squares. Every tool is on the band, with no More wedge; it reaches farther around the ring
  as needed. Brushes and whole-area tools have a wider gap between them and distinct names. The ready tool is marked
  in gold, picks give a short confirmation, and brushes use the same plain name in their tiles, badge and undo. Ring, arc, highlights, badge text, confirmation and tool-strip
  changes use short, interruptible, time-based ease-out transitions. Fast Tab flicks always use the final hit regions.
- **Chat while shaping.** Return opens the game's chat unless a preview is waiting for confirmation. Only then does the
  hint row show **Enter · Make change**. A held confirmation keeps its matching key release before input ownership changes.
- **Settings without holding Tab.** A small tool strip stays visible while working. Press **G** to open the current
  tool's visual settings and press it again to return to the world. The badge shows live size and brush strength,
  including wheel changes. Tab still opens the tool picker; keys 1–8 still open job cards.
- **Less clutter.** One contextual hint row, with World tools in a card beside the ring and in each tool card instead
  of a crowded row under the ring. First-use help stays inside those cards, can be dismissed with **Got it**, and
  retires when you pick a tool (remembered per player on this PC), clear of the game's area banners.
- **Clearer small details.** The picker shows one close hint and a mouse button for picking. Tool wedges say whether
  they use a brush, the whole area or the aim point. History calls completed edits **Applied**, not Kept, and Area
  explains why All sides can grow or shrink the area but cannot move it.

### Cards and Blueprints

- **Readable Shaper cards.** Cards and material pickers keep at least 85% background opacity, even with Kiln's
  see-through look, without blurring the world. The selection outline hides while Shaper cards or the Kiln menu are open.
- **Easier tool cards.** Props, loot chests, zones, tool tuning and Settings have focused pages, with preview actions
  before the details. Narrow cards use a choice menu instead of a tall pile of tabs. Numbers have a wrapped label,
  slider and arrows that stay inside the card. Curves explain why a loop is unavailable; Water explains its flow.
- **Clearer loading and errors.** Props, loot chests, zones and tool tuning say when they are loading. Failed
  requests no longer leave an empty form or a permanent loading message; a refused water check explains what happened.
- **Clearer Blueprints.** Server copies and the server library show their saved isometric previews and dimensions.
  Place, save and library actions stay above the picture; missing previews use a small crisp placeholder instead of
  an enlarged icon. The browser fits its cards to the available space, Crucible imports say **Add from code**, and
  status messages have their own row. All Crucible cards get previews, and saving to this PC refreshes the local list.
- **Remove just one material from the panel.** Pick **Air (empty)** beside Water in the material picker. Fill leaves
  empty space; Replace changes only the material in **Change** into air, keeping the rest of the area.
- **Save Blueprint without chat.** Blueprints and Copy & Paste have **Save Blueprint**: give it a name, choose the marked
  area or the clipboard, and save to this PC through the existing checked download flow.
- **Cards fit their controls.** Cards use their actual text/control scale, capped to the viewport, instead of shrinking
  with the ring while leaving their text large. Material pickers stay beside the card; long bodies and footers scroll
  in their own bounded regions without pushing the actions off screen. Small screens at a large UI scale use shorter
  headers, a World tools menu and compact action buttons. Area has separate marking and resizing pages; Blueprints
  keeps browsing separate from finding, code imports and saving. Tool tuning keeps its value controls near the top;
  Props leaves room for pictures, and Zones separates its area, rules and allowed groups.

### Water

- **Replace a material with water.** `//replace <material> water`, or Water in Replace's **Into** slot, cuts only the
  matching cells and pours into their places, not air that was already there. The cut and water share one undo step;
  cancel puts the terrain back and keeps any water already poured for `//undo` to take back. Water still flows.
- **Water fills from the bottom up.** Fill, `//set water`, `//fill water` and Replace into Water now raise the level
  across the whole area together in horizontal layers, with the same work budget each tick and one undo step.

### Fixes

- **Undo takes back a whole brush stroke.** Holding a brush (Smooth, Raise, Dig, Level, Paint ...) and letting go is
  now one undo step. Before, every dab was its own step, so Undo, Ctrl+Z or the panel's Undo button took back only the
  last little dab and smoothing seemed not to undo at all. Thanks Wulfhram.
- **Ctrl+Z and Ctrl+Y work with the held Shaper Brush**, outside Shaper mode too, without making you evade.
- **The tool you pick is the tool you get.** In Shaper mode, opening Ground or Shapes now readies the highlighted brush
  or shape, and switching a brush back from "Whole area" to "Brush" keeps it ready, so clicks shape the ground instead
  of placing another selection corner. A click no longer applies another tool's preview, an old Props or Curve tool no
  longer keeps the mouse after you pick a panel tool, and a tool refused for the material (Water) comes back when you
  pick a solid material. The badge and the hint row name the tool that is actually ready; after Esc they say Select.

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
