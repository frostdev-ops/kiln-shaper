"""Makes the stand-in faces for the screen pictures: Noto Serif (free) narrowed to the widths of the game's own text, so words,
buttons and wrapped lines take about the room they take in the game. The game's font is not free and is neither read nor copied:
the four numbers below were measured on a player's screenshot of the Area card. Korean letters come from the small files
korean_letters.py makes, at Noto's own width and at the same size as the letters around them, which is how Kiln joins the game's
Korean font to its Latin one. How wide the game's are isn't known. Without those files Korean words are boxes.
  game_width_fonts.py <out folder>   writes StandIn-Regular.ttf, -Bold, -Italic, -BoldItalic, and Plain.ttf: the font of the
                                     badge and the hints, where SHAPER_SCREEN_FONTS has it"""
import os, pathlib, sys
from fontTools.ttLib import TTFont
from fontTools.ttLib.tables.ttProgram import Program

WIDTH = {"Regular": .94, "Italic": .94, "Bold": .858, "BoldItalic": .858}  # against Noto Serif, at the same size
HEIGHT = .9                  # the letters' height against Noto Serif's
ASCENT, DESCENT = .957, .243  # a line is 1.2 em (Noto Serif: 1.36)

def find(face):
    for folder in (os.environ.get("SHAPER_SCREEN_FONTS", "."), "/usr/share/fonts/noto", "/usr/share/fonts/TTF", "/usr/share/fonts/truetype/noto"):
        p = pathlib.Path(folder, f"NotoSerif-{face}.ttf")
        if p.exists(): return p
    sys.exit(f"NotoSerif-{face}.ttf is not installed")

def add_korean(font, face):
    """The letters `font` doesn't have, after its own."""
    p = pathlib.Path(os.environ.get("SHAPER_SCREEN_FONTS", "."), f"Korean-{face}.ttf")
    if not p.exists(): return
    korean = TTFont(p)
    scale = font["head"].unitsPerEm / korean["head"].unitsPerEm
    order, own = font.getGlyphOrder(), font.getBestCmap()
    for code, name in korean.getBestCmap().items():
        if code in own: continue
        g, new = korean["glyf"][name], f"korean{code:04X}"
        if scale != 1 and g.numberOfContours > 0:
            g.coordinates.scale((scale, scale))
            g.coordinates.toInt()
            g.recalcBounds(korean["glyf"])
        order = order + [new]
        font.setGlyphOrder(order)
        font["glyf"][new] = g
        font["hmtx"][new] = (round(korean["hmtx"][name][0] * scale), getattr(g, "xMin", 0) or 0)
        for table in font["cmap"].tables:
            if table.isUnicode(): table.cmap[code] = new

out = pathlib.Path(sys.argv[1])
out.mkdir(parents=True, exist_ok=True)
for face, fx in WIDTH.items():
    font = TTFont(find(face))
    glyf, hmtx, em = font["glyf"], font["hmtx"], font["head"].unitsPerEm
    for name in font.getGlyphOrder():
        g = glyf[name]
        if g.isComposite():
            for c in g.components: c.x, c.y = round(c.x * fx), round(c.y * HEIGHT)
        elif g.numberOfContours > 0:
            g.coordinates.scale((fx, HEIGHT))
            g.coordinates.toInt()
        if hasattr(g, "program"): g.program = Program()  # no hinting: it was made for the unscaled letters
    for name in font.getGlyphOrder():
        g = glyf[name]
        if g.numberOfContours: g.recalcBounds(glyf)
        hmtx[name] = (round(hmtx[name][0] * fx), getattr(g, "xMin", 0) or 0)
    for tag in ("fpgm", "prep", "cvt ", "hdmx", "VDMX", "LTSH", "GPOS", "GSUB", "GDEF", "kern", "DSIG", "gasp", "MATH", "STAT"):
        if tag in font: del font[tag]
    up, down = round(ASCENT * em), round(DESCENT * em)
    font["hhea"].ascent, font["hhea"].descent, font["hhea"].lineGap = up, -down, 0
    o = font["OS/2"]
    o.sTypoAscender, o.sTypoDescender, o.sTypoLineGap, o.usWinAscent, o.usWinDescent = up, -down, 0, up, down
    for r in font["name"].names:
        if r.nameID in (1, 3, 4, 6, 16): r.string = f"StandIn{'' if r.nameID in (1, 16) else '-' + face}"
    add_korean(font, "Serif-Bold" if "Bold" in face else "Serif-Regular")  # Noto has no slanted Korean
    font.save(out / f"StandIn-{face}.ttf")

if (plain := pathlib.Path(os.environ.get("SHAPER_SCREEN_FONTS", "."), "NotoSans-Regular.ttf")).exists():
    font = TTFont(plain)
    add_korean(font, "Sans-Regular")
    font.save(out / "Plain.ttf")
