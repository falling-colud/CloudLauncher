"""Builds the Linux launcher's text fonts: Inter's letters, set to the measurements in metrics.json (line height, letter widths and
kerning of Windows' UI font), so that text takes the same room and breaks at the same words as on Windows.

Usage: python -I build_text_font.py <folder with Inter-*.ttf 3.19> <output folder>
Inter is under the SIL Open Font License, and so are the results. They carry names of their own."""
import json, os, sys, unicodedata
from fontTools.ttLib import TTFont, newTable
from fontTools.ttLib.tables import otTables as ot
from fontTools.ttLib.tables._g_l_y_f import Glyph, GlyphCoordinates
from fontTools.pens.ttGlyphPen import TTGlyphPen
from fontTools.otlLib.builder import buildPairPosGlyphsSubtable, buildLookup, buildValue
from fontTools import subset

HERE = os.path.dirname(os.path.abspath(__file__))
INTER, OUT = sys.argv[1:3]
METRICS = json.load(open(os.path.join(HERE, 'metrics.json'), encoding='ascii'))
STYLES = {'Regular': 400, 'SemiBold': 600, 'Bold': 700}
FAMILY = {'Text': 'CloudLauncher Text', 'Display': 'CloudLauncher Display', 'System': 'CloudLauncher System'}
MASTERS = [('Light', 300), ('Regular', 400), ('Medium', 500), ('SemiBold', 600), ('Bold', 700)]

masters = {w: TTFont(os.path.join(INTER, f'Inter-{n}.ttf')) for n, w in MASTERS}


def outline(font, name, seen=None):
    """A glyph's points with every component resolved: coordinates, contour ends, flags."""
    glyf = font['glyf']
    coordinates, ends, flags = glyf[name].getCoordinates(glyf)
    return coordinates, ends, flags


def stem(font):
    c, _, _ = outline(font, font.getBestCmap()[ord('l')])
    xs = [x for x, _ in c]
    return max(xs) - min(xs)


def blended(name, at):
    """The glyph at a weight between two of Inter's; None when the two do not have the same points."""
    weights = sorted(masters)
    low = max([w for w in weights if w <= at], default=weights[0])
    high = min([w for w in weights if w >= at], default=weights[-1])
    a, ends, flags = outline(masters[low], name)
    width = masters[low]['hmtx'][name][0]
    if high == low: return [tuple(p) for p in a], list(ends), list(flags), width
    b, ends2, _ = outline(masters[high], name)
    if list(ends) != list(ends2): return [tuple(p) for p in a], list(ends), list(flags), width
    t = (at - low) / (high - low)
    return ([(x + (u - x) * t, y + (v - y) * t) for (x, y), (u, v) in zip(a, b)], list(ends), list(flags),
            width + (masters[high]['hmtx'][name][0] - width) * t)


def weight_for(target, scale):
    """The weight whose upright stroke, once scaled, is as wide as the wanted one."""
    stems = sorted((w, stem(f) * scale) for w, f in masters.items())
    for (w0, s0), (w1, s1) in zip(stems, stems[1:]):
        if s0 <= target <= s1: return w0 + (w1 - w0) * (target - s0) / (s1 - s0)
    return stems[0][0] if target < stems[0][1] else stems[-1][0]


def build(cut, style):
    want = METRICS['cuts'][f'{cut}-{style}']
    upm = METRICS['unitsPerEm']
    font = TTFont(os.path.join(INTER, 'Inter-Regular.ttf'))
    source = font['head'].unitsPerEm
    cmap = font.getBestCmap()
    small = want['xHeight'] / font['OS/2'].sxHeight
    tall = want['capHeight'] / font['OS/2'].sCapHeight
    x_height = font['OS/2'].sxHeight
    weight = weight_for(want['stem'], small)

    # Only what a character reaches: Inter's alternates would turn "->" into an arrow, which Windows does not.
    keep = subset.Options(layout_features=['ccmp', 'locl', 'mark', 'mkmk'], hinting=False, notdef_outline=True, glyph_names=False, name_IDs=['*'], recalc_bounds=False)
    cutter = subset.Subsetter(keep)
    cutter.populate(unicodes=list(cmap))
    names = {}
    for code, name in cmap.items(): names.setdefault(name, code)
    widths = {int(k, 16): v for k, v in want['widths'].items()}
    signs = {int(k, 16): v for k, v in METRICS['signs'].items()}
    cutter.subset(font)
    for tag in ('GSUB', 'GPOS', 'GDEF', 'fpgm', 'prep', 'cvt ', 'gasp', 'STAT', 'DSIG'):
        if tag in font: del font[tag]
    glyf, hmtx = font['glyf'], font['hmtx']

    drawn, odd = {}, []
    for name in font.getGlyphOrder():
        points, ends, flags, width = blended(name, weight)
        code = names.get(name)
        kind = unicodedata.category(chr(code)) if code else 'Zz'
        base = unicodedata.normalize('NFD', chr(code))[0] if code else ''
        lower = unicodedata.category(base) == 'Ll' if base else False
        scale = tall if kind in ('Lu', 'Nd', 'Sc') or base.isupper() else small if lower else (small + tall) / 2
        target = widths.get(code, signs.get(code)) if code else None
        across = target / width if target and width else scale
        if across > 4 * scale and points:   # a sign one of the two fonts gives no width of its own
            odd.append(f'{code:04X}')
            across = scale
        aside = 0
        if code == ord('1') and 'one' in want:   # stands in a place wider than itself
            xs = [x for x, _ in points]
            across = (want['one'][1] - want['one'][0]) / (max(xs) - min(xs))
            aside = want['one'][0] - min(xs) * across
        moved = []
        ys = [y for _, y in points] or [0]
        up = down = 0
        if lower and base in 'bdfhkl' and max(ys) > x_height * 1.2: up = want['ascender'] - max(y for y in ys if y <= x_height * 1.5 or base == chr(code)) * small if base == chr(code) else 0
        if lower and base in 'gjpqy' and min(ys) < -x_height * 0.2 and base == chr(code): down = want['descender'] - min(ys) * small
        for x, y in points:
            to = y * scale
            if y > x_height * 1.06: to += up
            elif y < -x_height * 0.12: to += down
            moved.append((round(x * across + aside), round(to)))
        drawn[name] = (moved, ends, flags, round(target if target else width * scale))

    for name, (points, ends, flags, width) in drawn.items():
        glyph = Glyph()
        if points:
            glyph.numberOfContours = len(ends)
            glyph.coordinates = GlyphCoordinates(points)
            glyph.endPtsOfContours = ends
            import array
            glyph.flags = array.array('B', [f & 1 for f in flags])
            from fontTools.ttLib.tables.ttProgram import Program
            glyph.program = Program()
            glyph.program.fromBytecode(b'')
            glyph.recalcBounds(glyf)
        else:
            glyph.numberOfContours = 0
        glyf[name] = glyph
        hmtx[name] = (width, getattr(glyph, 'xMin', 0) if points else 0)

    # The small arrow of the drop-down buttons, which Inter does not have.
    left, low, right, high = METRICS['smallArrow']
    pen = TTGlyphPen(None)
    pen.moveTo((left, high)); pen.lineTo((right, high)); pen.lineTo(((left + right) // 2, low)); pen.closePath()
    font.setGlyphOrder(font.getGlyphOrder() + ['smallarrow'])
    glyf['smallarrow'] = pen.glyph()
    hmtx['smallarrow'] = (signs[0x25BE], left)
    for table in font['cmap'].tables:
        if table.isUnicode(): table.cmap[0x25BE] = 'smallarrow'

    pairs, reach = {}, font.getBestCmap()
    for a, b, move in want['kerning']:
        a, b = int(a, 16), int(b, 16)
        if a in reach and b in reach: pairs[reach[a], reach[b]] = (buildValue({'XAdvance': move}), None)
    order = font.getReverseGlyphMap()
    sub = buildPairPosGlyphsSubtable(pairs, order)
    gpos = newTable('GPOS')
    table = gpos.table = ot.GPOS()
    table.Version = 0x00010000
    table.LookupList = ot.LookupList()
    table.LookupList.Lookup = [buildLookup([sub])]
    table.LookupList.LookupCount = 1
    feature = ot.FeatureRecord(); feature.FeatureTag = 'kern'; feature.Feature = ot.Feature()
    feature.Feature.FeatureParams = None; feature.Feature.LookupListIndex = [0]; feature.Feature.LookupCount = 1
    table.FeatureList = ot.FeatureList(); table.FeatureList.FeatureRecord = [feature]; table.FeatureList.FeatureCount = 1
    table.ScriptList = ot.ScriptList(); table.ScriptList.ScriptRecord = []
    for tag in ('DFLT', 'cyrl', 'grek', 'latn'):
        record = ot.ScriptRecord(); record.ScriptTag = tag; record.Script = ot.Script()
        system = ot.DefaultLangSys(); system.ReqFeatureIndex = 0xFFFF; system.FeatureIndex = [0]; system.FeatureCount = 1; system.LookupOrder = None
        record.Script.DefaultLangSys = system; record.Script.LangSysRecord = []; record.Script.LangSysCount = 0
        table.ScriptList.ScriptRecord.append(record)
    table.ScriptList.ScriptCount = 4
    font['GPOS'] = gpos

    head, hhea, os2, post = font['head'], font['hhea'], font['OS/2'], font['post']
    head.unitsPerEm = upm
    head.flags &= ~0x1C
    hhea.ascent, hhea.descent, hhea.lineGap = want['ascent'], want['descent'], 0
    os2.usWinAscent, os2.usWinDescent = want['ascent'], -want['descent']
    os2.sTypoAscender, os2.sTypoDescender, os2.sTypoLineGap = want['ascent'], want['descent'], 0
    os2.sxHeight, os2.sCapHeight = want['xHeight'], want['capHeight']
    os2.usWeightClass = STYLES[style]
    os2.fsSelection = (os2.fsSelection & ~0x61) | (0x40 if style == 'Regular' else 0x20 if style == 'Bold' else 0) | 0x80
    head.macStyle = 1 if style == 'Bold' else 0
    for field in ('ySubscriptXSize', 'ySubscriptYSize', 'ySubscriptXOffset', 'ySubscriptYOffset', 'ySuperscriptXSize', 'ySuperscriptYSize',
                  'ySuperscriptXOffset', 'ySuperscriptYOffset', 'yStrikeoutSize', 'yStrikeoutPosition'):
        setattr(os2, field, round(getattr(os2, field) * upm / source))
    post.underlinePosition, post.underlineThickness = want['underlinePosition'], want['underlineThickness']

    family, full = FAMILY[cut], f'{FAMILY[cut]} {style}'
    name = font['name']
    name.names = []
    for number, text in {
        0: 'Copyright 2020 The Inter Project Authors (https://github.com/rsms/inter). Modified: widths, kerning and line height changed.',
        1: family if style in ('Regular', 'Bold') else full, 2: style if style in ('Regular', 'Bold') else 'Regular', 3: f'1.000;{full}', 4: full,
        5: 'Version 1.000', 6: full.replace(' ', '') if style == 'Regular' else f'{family.replace(" ", "")}-{style}',
        13: 'This Font Software is licensed under the SIL Open Font License, Version 1.1. This license is available with a FAQ at: http://scripts.sil.org/OFL',
        14: 'http://scripts.sil.org/OFL', 16: family, 17: style}.items():
        name.setName(text, number, 3, 1, 0x409)
    post.formatType = 3.0
    path = os.path.join(OUT, f'{family.replace(" ", "")}-{style}.ttf')
    font.save(path)
    back = TTFont(path)
    reach = back.getBestCmap()
    wrong = [c for c, w in widths.items() if c in reach and back['hmtx'][reach[c]][0] != w]
    missing = [c for c in widths if c not in reach]
    print(f'{full}: {os.path.getsize(path)} bytes, Inter weight {weight:.0f}, {len(reach)} characters, {len(pairs)} kerned pairs, {len(wrong)} wrong widths, {len(missing)} of {len(widths)} characters not in Inter', 'not stretched:', *odd)


os.makedirs(OUT, exist_ok=True)
for cut in FAMILY:
    for style in STYLES: build(cut, style)
