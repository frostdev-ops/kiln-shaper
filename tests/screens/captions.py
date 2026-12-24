"""Puts a caption strip under each bare picture of <out>/raw (outside the screen itself) and saves it as <out>/now-*.png."""
import os, pathlib, sys
from PIL import Image, ImageDraw, ImageFont

SCENES = {
    "01": "Shaper mode just turned on, nothing marked", "02": "One corner set", "03": "Area marked, ring open on Fill & clear",
    "03b": "Area marked, ring open, pointing at the Fill section", "03c": "Ring open, pointing at a tool of the open group", "04": "Fill card, preview ready", "05": "Material picker open beside the Fill card",
    "06": "A Ball picked on the ring, in hand, before the first click", "07": "The Ball after the first click, preview ready",
    "08": "Shapes card with Ball", "09": "Shapes card with the Wedge", "10": "Ground card with Raise", "11": "Brushing with Raise in hand",
    "12": "Copy & Paste card, nothing copied", "13": "Copy & Paste card, something copied",
    "13b": "Copy & Paste card, Fit it to the ground on", "13c": "Copy & Paste card, Fit it to the ground preview ready",
    "13d": "Copy & Paste card, Fit it to the ground with More options",
    "13e": "50 m (100x100x100) copy in hand from ~70 m away",
    "13f": "50 m (100x100x100) copy set down with its preview and marked corners",
    "13g": "Small copy in hand (brackets unchanged)",
    "13h": "Line up with the last piece: next piece lined up beside the last one",
    "13i": "Line up with the last piece: next piece lined up on top of the last one",
    "13j": "50 m pieces from the ground, outside: the next one goes beside the last",
    "13k": "50 m pieces from the ground, inside the last one: the next one goes beside it",
    "13l": "50 m pieces from the ground, next to the shared side",
    "13m": "50 m pieces from the ground, inside the last one: the next one goes on top",
    "13n": "50 m pieces from the ground, outside: the next one goes on top",
    "13o": "50 m pieces from the ground, outside: the next one set down beside the last",
    "13p": "50 m pieces from the ground, inside the last one: the next one set down beside it",
    "13q": "50 m pieces: the second one placed with a second click a little beside the first",
    "14": "Blueprints card, empty",
    "15": "Blueprints card with six blueprints", "16": "Props card (choose a prop)", "17": "Area card with Box",
    "17b": "Area card with block grid on behind it",
    "17c": "Block grid in Shaper mode (card closed, odd 21x7x17 area with far walls)",
    "17d": "Block grid outside Shaper mode (building by hand, floor and centre post only)",
    "17e": "Block grid inside the live ghost box while aiming corner 2",
    "17f": "Block grid in overhead Plan View (no walls)",
    "17g": "Area card before marking (steps and block grid switch)",
    "17h": "Block grid of a big area (161x20x161): single blocks near, every 8th line far away",
    "18": "Area card with Curve",
    "19": "History with eight changes", "20": "Settings, Display page", "21": "A refusal (protected altar) in the card's footer",
    "21b": "The same refusal with no card open: Shaper's toast",
    "99": "Check: the Curve card at a player's own size, to compare widths with their screenshot",
}
TRUTH = "Real drawing code (Shaper b0f4a19, Kiln 33.7). Not the game's: font (free, narrowed to its widths), art, item pictures, landscape; no game HUD."

KOREAN = "Korean letters: Noto at its own width; the game's Korean font may be wider or narrower."

def font(size, bold=False):
    for name in (("DejaVuSans-Bold.ttf", "LiberationSans-Bold.ttf") if bold else ("DejaVuSans.ttf", "LiberationSans-Regular.ttf")):
        for folder in (os.environ.get("SHAPER_SCREEN_FONTS"), None):
            try: return ImageFont.truetype(os.path.join(folder, name) if folder else name, size)
            except OSError: pass
    return ImageFont.load_default(size)

out = pathlib.Path(sys.argv[1])
for raw in sorted((out / "raw").glob("now-*.png")):
    number = raw.stem.split("-")[1]
    screen = Image.open(raw).convert("RGB")
    korean = raw.stem.endswith("-ko")
    size = f"{screen.width}×{screen.height}, text {'140' if raw.stem.removesuffix('-ko').endswith('140') else '100'} %{', Korean' if korean else ''}"
    strip = 58
    done = Image.new("RGB", (screen.width, screen.height + strip), (250, 250, 248))
    done.paste(screen, (0, 0))
    d = ImageDraw.Draw(done)
    d.text((14, screen.height + 8), f"{number}  {SCENES.get(number, raw.stem)}  ({size})", font=font(18, True), fill=(20, 20, 24))
    d.text((14, screen.height + 34), KOREAN + " No game HUD, art and item pictures aren't the game's." if korean else TRUTH, font=font(14), fill=(70, 70, 78))
    done.save(out / raw.name, optimize=True)
