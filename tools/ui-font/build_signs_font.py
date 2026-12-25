"""Builds CloudLauncher Signs: the six line pictures in front of the names in a file list. Windows takes them from its emoji font, which a
Linux desktop may lack or draw in colour. The drawings are our own; only their size and spacing follow Windows', so rows line up.

Usage: python -I build_signs_font.py [output file]      writes CloudLauncher.Linux/Assets/Fonts/CloudLauncherSigns.ttf"""
import math, os, sys
from fontTools.fontBuilder import FontBuilder
from fontTools.pens.ttGlyphPen import TTGlyphPen

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = sys.argv[1] if len(sys.argv) > 1 else os.path.join(HERE, '..', '..', 'CloudLauncher.Linux', 'Assets', 'Fonts', 'CloudLauncherSigns.ttf')
WIDTH, LINE = 2812, 140


def turn(points):
    """Twice the area inside, positive when the points go against the clock."""
    return sum(x0 * y1 - x1 * y0 for (x0, y0), (x1, y1) in zip(points, points[1:] + points[:1]))


def shape(pen, points, radius=0, hole=False):
    """One closed outline with rounded corners. radius: one for all corners, or one for each."""
    radii = list(radius) if isinstance(radius, (list, tuple)) else [radius] * len(points)
    if (turn(points) > 0) != hole: points, radii = points[::-1], radii[::-1]
    path = []
    for i, (x, y) in enumerate(points):
        (ax, ay), (bx, by), r = points[i - 1], points[(i + 1) % len(points)], radii[i]
        if r <= 0: path.append((None, (x, y))); continue
        a, b = math.hypot(ax - x, ay - y), math.hypot(bx - x, by - y)
        r = min(r, a / 2, b / 2)
        path.append(((x + (ax - x) * r / a, y + (ay - y) * r / a), (x, y), (x + (bx - x) * r / b, y + (by - y) * r / b)))
    start = path[0][0] or path[0][1]
    pen.moveTo(tuple(map(round, start)))
    for i, corner in enumerate(path):
        if corner[0] is None:
            if i: pen.lineTo(tuple(map(round, corner[1])))
        else:
            if i: pen.lineTo(tuple(map(round, corner[0])))
            pen.qCurveTo(tuple(map(round, corner[1])), tuple(map(round, corner[2])))
    pen.closePath()


def bar(pen, x0, x1, y, thick, hole=False):
    shape(pen, [(x0, y), (x1, y), (x1, y + thick), (x0, y + thick)], thick / 2, hole)


def disc(pen, x, y, r, hole=False):
    shape(pen, [(x + r * math.cos(a), y + r * math.sin(a)) for a in (math.pi / 4 * i for i in range(8))], r * 0.4, hole)


def folder(pen):
    shape(pen, [(325, -363), (2487, -363), (2487, 1370), (1380, 1370), (1070, 1659), (325, 1659)], [190, 190, 190, 60, 120, 190])
    shape(pen, [(465, 1085), (2347, 1085), (2347, 1230), (1322, 1230), (1012, 1519), (465, 1519)], [0, 0, 60, 60, 60, 60], True)
    shape(pen, [(465, -223), (2347, -223), (2347, 945), (465, 945)], 60, True)


def page(pen):
    shape(pen, [(541, -359), (2271, -359), (2271, 1240), (1708, 1803), (541, 1803)], [190, 190, 40, 40, 190])
    shape(pen, [(681, -219), (2131, -219), (2131, 1130), (1598, 1130), (1598, 1663), (681, 1663)], [60, 60, 0, 60, 0, 60], True)
    for y, end in ((890, 1912), (650, 1912), (410, 1912), (170, 1500)): bar(pen, 900, end, y, 90)


def box(pen):
    shape(pen, [(1395, -383), (2322, 150), (2322, 1270), (1395, 1803), (469, 1270), (469, 150)], 150)
    shape(pen, [(1395, 1642), (678, 1230), (1395, 818), (2112, 1230)], 0, True)
    shape(pen, [(609, 1108), (609, 231), (1325, -180), (1325, 696)], [0, 40, 0, 0], True)
    shape(pen, [(2182, 1108), (2182, 231), (1465, -180), (1465, 696)], [0, 40, 0, 0], True)
    # the tape over the lid and down the front
    shape(pen, [(934, 1377), (1062, 1451), (1779, 1039), (1651, 965)])
    shape(pen, [(934, 1040), (1100, 945), (1100, 690), (934, 785)])


def picture(pen):
    shape(pen, [(325, -359), (2487, -359), (2487, 1803), (325, 1803)], 70)
    shape(pen, [(465, -219), (2347, -219), (2347, 1663), (465, 1663)], 0, True)
    shape(pen, [(610, -74), (2202, -74), (2202, 1518), (610, 1518)])
    shape(pen, [(690, 6), (2122, 6), (2122, 1438), (690, 1438)], 0, True)
    shape(pen, [(690, 6), (2122, 6), (2122, 560), (1840, 830), (1560, 540), (1130, 960), (690, 520)], [0, 0, 0, 90, 60, 110, 0])
    shape(pen, [(815, 120), (1995, 120), (1995, 450), (1840, 640), (1560, 350), (1130, 770), (815, 460)], [0, 0, 0, 60, 60, 80, 0], True)
    disc(pen, 1690, 1150, 165)


def map_sheet(pen):
    shape(pen, [(397, -292), (903, -110), (1406, -285), (1910, -110), (2415, -292), (2415, 1385), (1910, 1515), (1406, 1355), (903, 1515), (397, 1385)], 60)
    shape(pen, [(507, -140), (903, 5), (1406, -170), (1910, 5), (2305, -140), (2305, 1290), (1910, 1400), (1406, 1240), (903, 1400), (507, 1290)], 30, True)
    shape(pen, [(620, 1150), (850, 1230), (1190, 1130), (1100, 900), (930, 860), (900, 660), (1130, 520), (1060, 190), (960, 230), (930, 520), (760, 760), (740, 980)], 50)
    shape(pen, [(1390, 1060), (1660, 1180), (2140, 1190), (2160, 940), (2000, 690), (1760, 760), (1640, 360), (1480, 420), (1430, 720), (1290, 800)], 50)
    shape(pen, [(1950, 230), (2160, 180), (2160, 420), (1980, 470)], 50)


def receipt(pen):
    paper = [(831, 140), (831, 1690), (957, 1734), (1083, 1610), (1209, 1734), (1335, 1610), (1461, 1734), (1587, 1610), (1713, 1734), (1839, 1610),
             (1965, 1734), (2091, 1610), (2217, 1734), (2343, 1690), (2343, -20), (2003, -359), (793, -359), (613, -179), (613, 140)]
    shape(pen, paper, [0, 40] + [30] * 11 + [40, 300, 190, 190, 60, 40])
    shape(pen, [(971, 140), (971, 1520), (1083, 1440), (1209, 1560), (1335, 1440), (1461, 1560), (1587, 1440), (1713, 1560), (1839, 1440), (1965, 1560),
                (2091, 1440), (2203, 1520), (2203, -20), (2023, -219), (1843, -20), (1843, 140)], [0] + [20] * 10 + [20, 180, 180, 180, 40], True)
    shape(pen, [(1110, 1180), (2064, 1180), (2064, 1320), (1110, 1320)])
    for y in (980, 770, 560, 350):
        bar(pen, 1110, 1760, y, 80)
        bar(pen, 1850, 2064, y, 80)


SIGNS = {0x1F4C1: folder, 0x1F4C4: page, 0x1F4E6: box, 0x1F5BC: picture, 0x1F5FA: map_sheet, 0x1F9FE: receipt}

glyphs, widths = {}, {}
def glyph(name, draw, width):
    pen = TTGlyphPen(None)
    if draw: draw(pen)
    glyphs[name] = pen.glyph()
    widths[name] = width

glyph('.notdef', None, WIDTH)
glyph('space', None, 700)
for code, draw in SIGNS.items(): glyph(f'u{code:X}', draw, WIDTH)

build = FontBuilder(2048, isTTF=True)
build.setupGlyphOrder(list(glyphs))
build.setupCharacterMap({0x20: 'space', **{code: f'u{code:X}' for code in SIGNS}})
build.setupGlyf(glyphs)
build.setupHorizontalMetrics({n: (w, getattr(glyphs[n], 'xMin', 0) if glyphs[n].numberOfContours else 0) for n, w in widths.items()})
build.setupHorizontalHeader(ascent=2210, descent=-514)
build.setupNameTable({'familyName': 'CloudLauncher Signs', 'styleName': 'Regular', 'copyright': 'CloudLauncher', 'uniqueFontIdentifier': 'CloudLauncher Signs 1',
                      'fullName': 'CloudLauncher Signs', 'psName': 'CloudLauncherSigns', 'version': 'Version 1.000'})
build.setupOS2(sTypoAscender=2210, sTypoDescender=-514, sTypoLineGap=0, usWinAscent=2210, usWinDescent=514)
build.setupPost()
build.save(OUT)
print(os.path.getsize(OUT), 'bytes')
