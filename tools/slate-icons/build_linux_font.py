#!/usr/bin/env python3
"""
Slate Icons for Linux: the Windows launcher's font plus the few icons it leaves to Segoe MDL2 Assets, a font only Windows has.

On Windows a codepoint Slate Icons lacks comes from MDL2 by fallback. On Linux there is nothing to fall back to, so every icon
the launcher uses has to be in this font. Run it after build_slate_icons.py; it fails when an icon is still missing.

The font has one weight. Where a page asks for a bolder one, Windows thickens the drawing itself, by its own rule; the faces
SlateIcons-SemiBold.ttf and SlateIcons-Bold.ttf hold what comes out of that.

Usage: python build_linux_font.py            writes CloudLauncher.Linux/Assets/Fonts/SlateIcons*.ttf
"""
import glob
import os
import re
import sys

from fontTools.pens.ttGlyphPen import TTGlyphPen
from fontTools.ttLib import TTFont

import build_slate_icons as slate

OUT = os.path.join(slate.REPO, "CloudLauncher.Linux", "Assets", "Fonts", "SlateIcons.ttf")

# Drawn on the same 16 x 16 grid and to the same rules as build_slate_icons.py.
PACKAGE = """
................
................
..############..
..############..
..##..####..##..
..##..####..##..
..##..####..##..
..##..####..##..
..##........##..
..##........##..
..##........##..
..##........##..
..############..
..############..
................
................
"""

CLOCK = """
................
.....######.....
...##########...
..####....####..
..##...##...##..
.###...##...###.
.##....##....##.
.##....##....##.
.##....####..##.
.##....####..##.
.###........###.
..##........##..
..####....####..
...##########...
.....######.....
................
"""

# codepoint -> a glyph the font has, or a drawing
EXTRA = {0xE7B8: ("package", PACKAGE), 0xE823: ("clock", CLOCK), 0xE840: ("pin", None), 0xE890: ("eye", None)}


def used() -> set[int]:
    """Every private-use codepoint the Windows pages and code name."""
    found: set[int] = set()
    for pattern in ("**/*.xaml", "**/*.cs"):
        for path in glob.glob(os.path.join(slate.CLIENT_DIR, pattern), recursive=True):
            if re.search(r"[\\/](obj|bin)[\\/]", path):
                continue
            with open(path, encoding="utf-8-sig") as f:
                text = f.read()
            found |= {int(m, 16) for m in re.findall(r"(?:&#x|\\u|0x)([EF][0-9A-Fa-f]{3})\b", text)}
            found |= {ord(c) for c in text if 0xE000 <= ord(c) <= 0xF8FF}
    return found


def thicken(font: TTFont, name: str, weight: int) -> None:
    """Windows' made-up bold: every right edge and every top edge moves outwards by a fiftieth of the letter height, less a hair,
    and the letter takes a fiftieth more room. Every edge here is upright or level, and what is filled lies to its right."""
    by, glyf = 40, font["glyf"]
    for glyph_name in font.getGlyphOrder():
        glyph = glyf[glyph_name]
        width, left = font["hmtx"][glyph_name]
        font["hmtx"][glyph_name] = (width + (font["head"].unitsPerEm + 49) // 50 if width else 0, left)
        if glyph.numberOfContours <= 0:
            continue
        points, ends, _ = glyph.getCoordinates(glyf)
        moved, start = [], 0
        for end in ends:
            ring = list(points[start:end + 1])
            for i, (x, y) in enumerate(ring):
                before, after = ring[i - 1], ring[(i + 1) % len(ring)]
                down = before[1] > y or after[1] < y
                right = before[0] < x or after[0] > x
                moved.append((x + by * down, y + by * right))
            start = end + 1
        glyph.coordinates = type(glyph.coordinates)(moved)
        glyph.recalcBounds(glyf)
        font["hmtx"][glyph_name] = (font["hmtx"][glyph_name][0], glyph.xMin)
    font["OS/2"].usWeightClass = weight
    font["OS/2"].fsSelection = font["OS/2"].fsSelection & ~0x60 | (0x20 if weight == 700 else 0)
    font["head"].macStyle = 1 if weight == 700 else 0
    for record in font["name"].names:
        if record.nameID == 2:
            record.string = name
        elif record.nameID in (4, 6):
            record.string = f"Slate Icons {name}" if record.nameID == 4 else f"SlateIcons-{name}"


def main() -> int:
    font = TTFont(slate.DEFAULT_FONT)
    glyf, cmaps = font["glyf"], [t for t in font["cmap"].tables if t.isUnicode()]
    for code, (name, art) in EXTRA.items():
        if art is not None:
            pen = TTGlyphPen(None)
            for contour in slate.glyph_contours(art.strip().split("\n")):
                pen.moveTo(contour[0])
                for point in contour[1:]:
                    pen.lineTo(point)
                pen.closePath()
            font.setGlyphOrder(font.getGlyphOrder() + [name])
            glyf[name] = pen.glyph()
            font["hmtx"][name] = (2048, min(x for c in slate.glyph_contours(art.strip().split("\n")) for x, _ in c))
        elif name not in glyf.keys():
            print(f"no glyph called {name}")
            return 1
        for table in cmaps:
            table.cmap[code] = name
    missing = sorted(c for c in used() if c not in font.getBestCmap() and 0xE700 <= c <= 0xF8FF)
    if missing:
        print("still missing: " + " ".join(f"{c:04X}" for c in missing))
        return 1
    os.makedirs(os.path.dirname(OUT), exist_ok=True)
    font.save(OUT)
    print(f"{OUT}: {len(font.getBestCmap())} icons")
    for name, weight in (("SemiBold", 600), ("Bold", 700)):
        bolder = TTFont(OUT)
        thicken(bolder, name, weight)
        bolder.save(OUT.replace(".ttf", f"-{name}.ttf"))
    return 0


if __name__ == "__main__":
    sys.exit(main())
