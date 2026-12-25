"""Builds the Linux launcher's two fonts of even width: JetBrains Mono's letters, set to the measurements in metrics.json (letter width,
line height, letter heights and stroke of Windows' Cascadia Mono and Consolas), so that logs, the file editor and compared files take
the same room as on Windows.

Usage: python -I build_mono_font.py <folder with JetBrainsMono-*.ttf> <output folder>
JetBrains Mono is under the SIL Open Font License, and so are the results. They carry names of their own."""
import array, json, os, sys, unicodedata
from fontTools.ttLib import TTFont
from fontTools.ttLib.tables._g_l_y_f import Glyph, GlyphCoordinates
from fontTools.ttLib.tables.ttProgram import Program
from fontTools.pens.recordingPen import DecomposingRecordingPen
from fontTools.pens.basePen import decomposeQuadraticSegment
from fontTools import subset

HERE = os.path.dirname(os.path.abspath(__file__))
SOURCE, OUT = sys.argv[1:3]
METRICS = json.load(open(os.path.join(HERE, 'metrics.json'), encoding='ascii'))
FAMILY = {'Mono': 'CloudLauncher Mono', 'Console': 'CloudLauncher Console'}
WEIGHTS = {'Regular': 400, 'SemiBold': 600, 'Bold': 700}
MASTERS = {'Thin': 100, 'ExtraLight': 200, 'Light': 300, 'Regular': 400, 'Medium': 500, 'SemiBold': 600, 'Bold': 700, 'ExtraBold': 800}
masters = {v: TTFont(os.path.join(SOURCE, f'JetBrainsMono-{n}.ttf')) for n, v in MASTERS.items()}


def stroke(font):
    """How wide the left upright of an n is, halfway up."""
    glyphs = font.getGlyphSet()
    pen = DecomposingRecordingPen(glyphs)
    glyphs[font.getBestCmap()[ord('n')]].draw(pen)
    lines, at, start = [], None, None
    for name, points in pen.value:
        if name == 'moveTo': at = start = points[0]
        elif name == 'lineTo': lines.append((at, points[0])); at = points[0]
        elif name == 'qCurveTo':
            for control, end in decomposeQuadraticSegment(points):
                before = at
                for i in range(1, 9):
                    t = i / 8
                    to = tuple((1 - t) ** 2 * a + 2 * t * (1 - t) * c + t * t * e for a, c, e in zip(before, control, end))
                    lines.append((at, to)); at = to
        elif name == 'closePath' and at != start: lines.append((at, start)); at = start
    y = font['OS/2'].sxHeight * 0.45
    across = sorted(a[0] + (b[0] - a[0]) * (y - a[1]) / (b[1] - a[1]) for a, b in lines if (a[1] - y) * (b[1] - y) < 0)
    return across[1] - across[0]


strokes = {w: stroke(f) for w, f in masters.items()}


def outline(weight, name):
    glyf = masters[weight]['glyf']
    if name not in glyf.glyphs: return None
    coordinates, ends, flags = glyf[name].getCoordinates(glyf)
    return [tuple(p) for p in coordinates], list(ends), [f & 1 for f in flags]


def blended(name, weight, loose):
    """The glyph at a weight between two of the family's; the nearer one where the two are not drawn with the same points."""
    known = sorted(masters)
    low = max([w for w in known if w <= weight], default=known[0])
    high = min([w for w in known if w >= weight], default=known[-1])
    a, b = outline(low, name), outline(high, name)
    if a is None or b is None or a[1] != b[1] or a[2] != b[2]:
        if a and b and a != b: loose.append(name)
        return (a if b is None or a is not None and weight - low <= high - weight else b)
    t = 0 if high == low else (weight - low) / (high - low)
    return [(x + (u - x) * t, y + (v - y) * t) for (x, y), (u, v) in zip(a[0], b[0])], a[1], a[2]


def build(cut, style, want):
    upm = METRICS['unitsPerEm']
    font = TTFont(os.path.join(SOURCE, 'JetBrainsMono-Regular.ttf'))
    source, os2, hhea = font['head'].unitsPerEm, font['OS/2'], font['hhea']
    cmap = font.getBestCmap()
    advance = font['hmtx'][cmap[ord('a')]][0]
    across = want['advance'] / advance
    x_height, cap, up, down = os2.sxHeight, os2.sCapHeight, os2.sCapHeight, outline(400, cmap[ord('p')])
    down = min(y for _, y in down[0])
    small, tall = want['xHeight'] / x_height, want['capHeight'] / cap
    cell_low, cell_high = hhea.descent, hhea.ascent
    # The weight whose upright stroke, once scaled, is as wide as the wanted one.
    steps = sorted((s * across, w) for w, s in strokes.items())
    weight = next((w0 + (w1 - w0) * (want['stem'] - s0) / (s1 - s0) for (s0, w0), (s1, w1) in zip(steps, steps[1:]) if s0 <= want['stem'] <= s1),
                  steps[0][1] if want['stem'] < steps[0][0] else steps[-1][1])

    # Only what a character reaches: the joined signs of the font would turn "->" into an arrow, which Windows does not.
    cutter = subset.Subsetter(subset.Options(layout_features=['ccmp', 'locl', 'mark', 'mkmk'], hinting=False, notdef_outline=True, glyph_names=True, name_IDs=['*'], recalc_bounds=False))
    cutter.populate(unicodes=list(cmap))
    cutter.subset(font)
    for tag in ('GSUB', 'GPOS', 'GDEF', 'fpgm', 'prep', 'cvt ', 'gasp', 'STAT', 'DSIG', 'TTFA', 'meta'):
        if tag in font: del font[tag]
    glyf, hmtx = font['glyf'], font['hmtx']
    names = {}
    for code, name in cmap.items(): names.setdefault(name, code)

    drawn, loose = {}, []
    for name in font.getGlyphOrder():
        points, ends, flags = blended(name, weight, loose)
        code = names.get(name)
        base = unicodedata.normalize('NFD', chr(code))[0] if code else ''
        kind = unicodedata.category(chr(code)) if code else 'Zz'
        lower = bool(base) and unicodedata.category(base) == 'Ll'
        whole = bool(code) and (0x2500 <= code < 0x25A0 or 0xE0A0 <= code < 0xE0D8)   # lines and blocks fill their place from edge to edge
        scale = tall if kind in ('Lu', 'Nd', 'Sc') or base.isupper() else small if lower else (small + tall) / 2
        ys = [y for _, y in points] or [0]
        rise = want['ascender'] - up * small if lower and base in 'bdfhkl' and base == chr(code) and max(ys) > x_height * 1.2 else 0
        fall = want['descender'] - down * small if lower and base in 'gjpqy' and base == chr(code) and min(ys) < -x_height * 0.2 else 0
        moved = []
        for x, y in points:
            if whole: to = want['descent'] + (y - cell_low) * (want['ascent'] - want['descent']) / (cell_high - cell_low)
            else: to = y * scale + (rise if y > x_height * 1.06 else fall if y < -x_height * 0.12 else 0)
            moved.append((round(x * across), round(to)))
        drawn[name] = (moved, ends, flags, round(hmtx[name][0] * across))

    for name, (points, ends, flags, width) in drawn.items():
        glyph = Glyph()
        glyph.numberOfContours = len(ends) if points else 0
        if points:
            glyph.coordinates = GlyphCoordinates(points)
            glyph.endPtsOfContours = ends
            glyph.flags = array.array('B', flags)
            glyph.program = Program()
            glyph.program.fromBytecode(b'')
            glyph.recalcBounds(glyf)
        glyf[name] = glyph
        hmtx[name] = (width, glyph.xMin if points else 0)

    head, hhea, os2, post = font['head'], font['hhea'], font['OS/2'], font['post']
    head.unitsPerEm = upm
    head.flags &= ~0x1C
    hhea.ascent, hhea.descent, hhea.lineGap = want['ascent'], want['descent'], 0
    os2.usWinAscent, os2.usWinDescent = want['ascent'], -want['descent']
    os2.sTypoAscender, os2.sTypoDescender, os2.sTypoLineGap = want['ascent'], want['descent'], 0
    os2.sxHeight, os2.sCapHeight = want['xHeight'], want['capHeight']
    os2.xAvgCharWidth = want['advance']
    os2.usWeightClass = WEIGHTS[style]
    os2.fsSelection = (os2.fsSelection & ~0x61) | (0x40 if style == 'Regular' else 0x20 if style == 'Bold' else 0) | 0x80
    head.macStyle = 1 if style == 'Bold' else 0
    for field in ('ySubscriptXSize', 'ySubscriptYSize', 'ySubscriptXOffset', 'ySubscriptYOffset', 'ySuperscriptXSize', 'ySuperscriptYSize',
                  'ySuperscriptXOffset', 'ySuperscriptYOffset', 'yStrikeoutSize', 'yStrikeoutPosition'):
        setattr(os2, field, round(getattr(os2, field) * upm / source))
    post.underlinePosition, post.underlineThickness = want['underlinePosition'], want['underlineThickness']

    family, full = FAMILY[cut], f'{FAMILY[cut]} {style}'
    font['name'].names = []
    for number, text in {
        0: 'Copyright 2020 The JetBrains Mono Project Authors (https://github.com/JetBrains/JetBrainsMono). Modified: widths, heights and line height changed.',
        1: family if style in ('Regular', 'Bold') else full, 2: style if style in ('Regular', 'Bold') else 'Regular', 3: f'1.000;{full}', 4: full,
        5: 'Version 1.000', 6: full.replace(' ', '') if style == 'Regular' else f'{family.replace(" ", "")}-{style}',
        13: 'This Font Software is licensed under the SIL Open Font License, Version 1.1. This license is available with a FAQ at: https://scripts.sil.org/OFL',
        14: 'https://scripts.sil.org/OFL', 16: family, 17: style}.items():
        font['name'].setName(text, number, 3, 1, 0x409)
    post.formatType = 3.0
    path = os.path.join(OUT, f'{family.replace(" ", "")}-{style}.ttf')
    font.save(path)
    back = TTFont(path)
    reach = back.getBestCmap()
    odd = [c for c in reach if back['hmtx'][reach[c]][0] not in (0, want['advance'])]
    print(f'{full}: {os.path.getsize(path)} bytes, weight {weight:.0f}, {len(reach)} characters, {len(odd)} of another width, {len(loose)} not blended')


os.makedirs(OUT, exist_ok=True)
for key, want in METRICS['mono'].items(): build(*key.split('-'), want)
