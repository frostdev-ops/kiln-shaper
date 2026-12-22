"""Makes the Korean letters for the screen pictures: small font files with only the letters Shaper's Korean words use, from Noto
Serif CJK KR and Noto Sans CJK KR (free, SIL Open Font License). game_width_fonts.py adds them to the stand-in faces.
  korean_letters.py <font folder>   writes Korean-Serif-Regular.ttf, Korean-Serif-Bold.ttf and Korean-Sans-Regular.ttf there
The folder is the one SHAPER_SCREEN_FONTS names. Run it where the big fonts are; it does nothing while the files have every
letter. No font goes into the repository: without these files Korean words are boxes in the pictures."""
import os, pathlib, sys
from fontTools.fontBuilder import FontBuilder
from fontTools.pens.cu2quPen import Cu2QuPen
from fontTools.pens.ttGlyphPen import TTGlyphPen
from fontTools.ttLib import TTCollection, TTFont

FACES = {"Serif-Regular": "NotoSerifCJK-Regular.ttc", "Serif-Bold": "NotoSerifCJK-Bold.ttc", "Sans-Regular": "NotoSansCJK-Regular.ttc"}
SOURCES = ("/usr/share/fonts/noto-cjk", "/usr/share/fonts/opentype/noto", "/usr/share/fonts/google-noto-cjk")
root = pathlib.Path(__file__).resolve().parents[2]
out = pathlib.Path(sys.argv[1])

def file(face): return out / f"Korean-{face}.ttf"

# The Korean words, and the made-up Korean names in the pictures. What the English words use too is in the stand-in faces, or
# is missing there in English as well: English pictures stay as they are.
words = "".join(p.read_text(encoding="utf-8") for p in (root / "locales/ko.json", *sorted((root / "tests").glob("**/ScreenPicturesTests.cs")),
                                                        *sorted((root / "tests/screens").glob("*.cs"))))
wanted = {ord(c) for c in words if ord(c) > 126} - {ord(c) for c in (root / "locales/en.json").read_text(encoding="utf-8")}
have = [set(TTFont(file(face)).getBestCmap()) if file(face).exists() else set() for face in FACES]
if all(wanted <= h for h in have): sys.exit(0)
wanted |= set().union(*have)  # texts of another checkout keep their letters

for face, name in FACES.items():
    source = next((p for folder in SOURCES if (p := pathlib.Path(folder, name)).exists()), None)
    if source is None: sys.exit(f"{name} is not installed: Korean letters that are new stay boxes in the pictures")
    font = next(f for f in TTCollection(source, lazy=True).fonts if f["name"].getDebugName(1).startswith(("Noto Serif CJK KR", "Noto Sans CJK KR")))
    em, cmap, outlines = font["head"].unitsPerEm, font.getBestCmap(), font.getGlyphSet()
    glyphs, widths, letters = {".notdef": TTGlyphPen(None).glyph()}, {".notdef": (em, 0)}, {}
    for code in sorted(wanted & cmap.keys()):
        pen = TTGlyphPen(None)
        outlines[cmap[code]].draw(Cu2QuPen(pen, em / 1000, reverse_direction=True))
        letters[code] = f"uni{code:04X}"
        glyphs[letters[code]] = pen.glyph()
        widths[letters[code]] = (outlines[cmap[code]].width, 0)
    new = FontBuilder(em, isTTF=True)
    new.setupGlyphOrder(list(glyphs))
    new.setupCharacterMap(letters)
    new.setupGlyf(glyphs)
    new.setupHorizontalMetrics({n: (w, glyphs[n].xMin if glyphs[n].numberOfContours else 0) for n, (w, _) in widths.items()})
    new.setupHorizontalHeader(ascent=font["hhea"].ascent, descent=font["hhea"].descent)
    new.setupOS2()
    new.setupNameTable({"familyName": f"Korean letters {face}", "styleName": "Regular", "copyright": font["name"].getDebugName(0),
                        "licenseDescription": font["name"].getDebugName(13)})
    new.setupPost()
    # another picture job may be reading the old file
    new.save(f"{file(face)}.{os.getpid()}")
    os.replace(f"{file(face)}.{os.getpid()}", file(face))
    print(f"{file(face).name}: {len(letters)} letters")
