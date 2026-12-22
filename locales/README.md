# Kiln Shaper's texts

Every text a player reads comes from `locales/<language>.json` through Kiln's mod texts (`Mod.Text` / `TextIn`;
Kiln's docs: `docs/kiln/modding/lifecycle.md`, "Mod texts (locales)"). `en.json` is the source; other files translate it.
The `.json` files ship in the mod folder and the `.kiln`. This README does not ship.

## Keys

Dotted, lower case, `snake_case` words, grouped by where the player reads them. In the file, a group is a nested object
(`{ "hints": { "corner1": "..." } }` is `hints.corner1`).

| Area | What |
|---|---|
| `badge.*` | Shaper mode's badge at the top of the screen |
| `hints.*` | the hint row at the bottom in Shaper mode (`hints.status.*`: its status part) |
| `hand.make.*` | the word for making what the player holds or has chosen ("Place it", "Fill it"), one per tool |
| `panel.*` | the panel: tabs, buttons, cards, labels (`panel.<tab>.*`) |
| `tools.<id>.*` | one tool: `name`, `summary`, its hints and settings (`<id>` is the tool's id: `fill`, `smooth`) |
| `toasts.*` | the client's own toasts (mode on/off, Esc, warnings) |
| `errors.*` | the server's refusals (a `RefusalCode`'s sentence) |
| `chat.*` | command replies and help (`/sh`, `//`), suggestions |
| `share.*` | blueprint sharing, the library, gallery codes |
| `props.*` | props: place, move, scale, refund |
| `water.*` | water: fill, drain, set |
| `chests.*`, `zones.*`, `tuning.*` | those tabs and their commands |
| `units.*` | shared words: cells, metres, sizes |

Name a key after what it says, not where the code is (`errors.no_selection`, not `pipeline.refusal7`). One text per
sentence a player reads; reuse a key only where the words are the same thing (not merely the same English).

## Adding a text

1. Add the English to `en.json` under its area. A short comment above it (`// {0} the shape's name`) helps translators;
   comments and trailing commas are fine in these files.
2. Call it with the key as a literal:
   - client UI (the game's language): `ShaperLocale.Get("hints.corner1")`, `ShaperLocale.Get("badge.mode", tool)`;
   - the server, to one player (their language: a dedicated server is always `en-us`, so clients say theirs):
     `ShaperLocale.In(ctx.Language, "errors.no_selection")` in an operation (`OperationContext.Language`), or
     `ShaperLocale.In(state.Language, ...)` with a `PlayerShaperState`;
   - core/ (no Kiln): return `TextRef.Of("errors.example", n)`; the mod makes it words with `ShaperLocale.Resolve(text)`
     or `ShaperLocale.ResolveIn(language, text)`.
3. A key made at run time (`"tools." + id + ".name"`) can't be checked: put `// text-keys: tools.*.name` on that line (a
   `*` is one key part) so the guard tests know which keys it uses.
4. Run the tests. `tests/LocaleGuardTests.cs` fails when a key in the code is missing from `en.json`, when `en.json` has a
   key no code names, when a call's key is neither a literal nor marked, when a translation's placeholders differ from
   English, or when a `locales/*.json` file doesn't parse or repeats a key.

What is not a text: log lines for developers, command names and keywords players type (`/sh pos1`, `stone`), file
formats, protocol strings, key names on key caps (`Tab`, `Esc`). Material, item and prop names come from the game's own
texts already: never put them in a locale file.

## Placeholders

`{0}`, `{1}` in order of the arguments; `{name}` for one object or dictionary (`new { count = 3 }`); a number format
after a colon (`{count:N0}`, `{0:0.#}`), always in the invariant culture; `{{` and `}}` for braces. A translation keeps
every placeholder of the English (in any order) and adds none. Plurals: pass the number and word the sentence so one
form reads right (`{0} cells` / `칸 {0}개`), or use two keys chosen in code.

## Translating

- Copy the keys you translate into `locales/<language>.json` (`ko.json`, `de.json`, `pt-BR.json`; a regional file only
  needs what differs from its main language's). A missing key shows the English.
- Keep the key names and placeholders; keep commands (`/sh pos1`) as they are; keep texts short: hints and buttons are
  narrow.
- See what is left: `kiln lint` on the built mod reports KL212 (`ko.json has no text for N key(s) that en.json has`, and
  keys English doesn't have), and in game `Context.Locale.Missing("ko")` lists the keys still in English.
- The game picks the language: a client reads its game language (`Game.Language`), and the server answers each player in
  the language their client said (English for an older client).
