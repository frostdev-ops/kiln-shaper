# Shaper Wand model

The Shaper Wand ships for now with the game's ice wand as its model (`Like`). It has a brass tint and its own icon
(`icons/shaper-wand.png`, the mod icon). This folder holds its own model, ready to cook. Cooking reads the installed game,
so it can't be done on a machine without one. Nothing here is shipped: the build copies only `assets/`, `icons/` and the
other mod folders.

- `make_model.py`: writes `src/shaper-wand.gltf`. It needs only Python's standard library.
- The model is a brass surveyor's rod with dark graduation bands, a leather grip and an ember crystal (the mod icon's)
  held in four prongs.
  - 540 triangles, 4 materials (Brass, Grip, Band, Ember; Ember glows).
  - About 0.68 m long, from -0.14 to +0.54 on glTF +Y, with the origin at the grip.
  - It follows the weapon conventions in `docs/kiln/modding/models.md`.
- `cook.json`: the recipe, to copy to `assets/cook.json`. It has one `model` step, `"mode": "new"` and
  `"materials": "gltf"`, so it needs no game base or material.
  - The model's GUID follows from `kiln-shaper:model:assets/models/shaper-wand`, which gives
    `4453540d-dea5-53af-97f9-ce88613d6554` (`ShaperWandItem.ModelGuid`).

The glTF was checked offline with modelcook's own reader (`cook/gltf.read`) and material step (`cook/material.from_gltf`).
That check gave 4 primitives and 4 material blocks, with no warnings. Nothing has been cooked or seen in a game yet.

## Steps to switch the wand to its own model

Do these on a machine with the game installed, in the mod's folder:

1. `python3 art/shaper-wand/make_model.py`. Skip this unless you changed the script.
2. `mkdir -p assets/models && cp art/shaper-wand/src/shaper-wand.gltf assets/models/ && cp art/shaper-wand/cook.json assets/cook.json`
3. Cook it with modelcook directly:
   `python3 <kiln>/tools/modelcook/modelcook.py recipe assets/cook.json --update-manifest` (put `--game <folder>`
   before `recipe` if the game is elsewhere). Don't use `kiln cook` or a plain `kiln build` from an agent or script: they write a cook receipt into the
   game folder (`kiln/state/cook-receipts/`). The owner may run them by hand. This does three things:
   - writes `assets/cooked/shaper-wand.bin` and `.blob`;
   - writes `blocks/shaper-wand.materials.json` (the four material blocks);
   - adds the model's entries to `assets/assets.json`.

   Then check `assets/cooked/cook-report.json` for errors.
4. In `src/Tools/ShaperWandItem.cs`, `Block()`, add `Model = ModelGuid` to the `VisualBlock`. Keep `Like`: it still
   gives the held setup, and the item's own model takes the model's place. Keep `Icon` too.
5. Commit `assets/cook.json`, `assets/models/shaper-wand.gltf`, `assets/assets.json` and
   `blocks/shaper-wand.materials.json`. Never commit `assets/cooked/`: it's in `.gitignore`, and players' launchers cook
   it from their own game at install.
6. In game, type `/sh wand`, then:
   - put the wand on the action bar and hold it;
   - check that it sits in the hand at the grip, points the right way, and that the crystal glows;
   - drop one and check how it looks on the ground.

   If it sits wrong, move the origin or turn it in `make_model.py` and go back to step 1.
