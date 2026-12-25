"""Writes metrics.json: the numbers the Linux launcher's text font has to match so that lines break where they do on Windows.
Only measurements of Windows' UI font are read (advance widths, kerning distances, heights), no outlines.
Run on Windows 11: python -I read_metrics.py"""
import json, os, sys
from fontTools.ttLib import TTFont
from fontTools.varLib import instancer
from fontTools.varLib.models import normalizeLocation
from fontTools.varLib.varStore import VarStoreInstancer

SOURCE = 'C:/Windows/Fonts/SegUIVar.ttf'
CUTS = {'Text': 10.5, 'Display': 36.0}
WEIGHTS = {'Regular': 400, 'SemiBold': 600, 'Bold': 700}
# The system's font before that one, which WPF still takes where a page names none.
OLDER = {'Regular': 'segoeui.ttf', 'SemiBold': 'seguisb.ttf', 'Bold': 'segoeuib.ttf'}
KERNED = [c for c in list(range(0x20, 0x7F)) + list(range(0xA0, 0x180)) + [0x2013, 0x2014, 0x2018, 0x2019, 0x201C, 0x201D, 0x2022, 0x2026, 0x20AC]]


def kerning(font, cmap, at):
    """What the font's 'kern' feature adds between two characters at a place in the design space, as a shaper would apply it."""
    if 'fvar' in font:
        axes = {a.axisTag: (a.minValue, a.defaultValue, a.maxValue) for a in font['fvar'].axes}
        where = normalizeLocation(at, axes)
        if 'avar' in font:
            from fontTools.varLib.models import piecewiseLinearMap
            where = {k: piecewiseLinearMap(v, font['avar'].segments[k]) if font['avar'].segments.get(k) else v for k, v in where.items()}
        moves = VarStoreInstancer(font['GDEF'].table.VarStore, font['fvar'].axes, where)

    def advance(value):
        if value is None: return 0
        device = getattr(value, 'XAdvDevice', None)
        moved = 0
        if device is not None and device.DeltaFormat == 0x8000:
            try: moved = moves[(device.StartSize << 16) + device.EndSize]
            except (KeyError, IndexError): pass   # the font's tables name a few places that are not there
        return getattr(value, 'XAdvance', 0) + moved

    gpos = font['GPOS'].table
    script = next((s for s in gpos.ScriptList.ScriptRecord if s.ScriptTag == 'latn'), None) or gpos.ScriptList.ScriptRecord[0]
    features = [gpos.FeatureList.FeatureRecord[i] for i in script.Script.DefaultLangSys.FeatureIndex]
    lookups = sorted({i for f in features if f.FeatureTag == 'kern' for i in f.Feature.LookupListIndex})
    found = {}
    names = {c: cmap[c] for c in KERNED if c in cmap}
    for index in lookups:
        tables = []
        for sub in gpos.LookupList.Lookup[index].SubTable:
            if sub.LookupType == 9: sub = sub.ExtSubTable
            if sub.LookupType == 2: tables.append((sub, set(sub.Coverage.glyphs), {g: i for i, g in enumerate(sub.Coverage.glyphs)}))
        for a, left in names.items():
            mine = [t for t in tables if left in t[1]]
            if not mine: continue
            for b, right in names.items():
                for sub, _, order in mine:
                    value = None
                    if sub.Format == 1:
                        for pair in sub.PairSet[order[left]].PairValueRecord:
                            if pair.SecondGlyph == right: value = pair.Value1; break
                        else: continue
                    else:
                        value = sub.Class1Record[sub.ClassDef1.classDefs.get(left, 0)].Class2Record[sub.ClassDef2.classDefs.get(right, 0)].Value1
                    found[a, b] = found.get((a, b), 0) + advance(value)
                    break
    return found


out = {'unitsPerEm': 2048, 'cuts': {}}
for cut, size in [*CUTS.items(), ('System', None)]:
    for weight, value in WEIGHTS.items():
        whole = TTFont(SOURCE if size else 'C:/Windows/Fonts/' + OLDER[weight])
        pairs = kerning(whole, whole.getBestCmap(), {'wght': value, 'opsz': size})
        for tag in ('GPOS', 'GSUB', 'GDEF'): del whole[tag]
        font = instancer.instantiateVariableFont(whole, {'wght': value, 'opsz': size}, inplace=True) if size else whole
        cmap, widths, os2, hhea = font.getBestCmap(), font['hmtx'], font['OS/2'], font['hhea']
        glyf = font['glyf']
        def top(ch): return glyf[cmap[ord(ch)]].yMax
        def low(ch): return glyf[cmap[ord(ch)]].yMin
        glyf[cmap[ord('l')]].recalcBounds(glyf)
        el = glyf[cmap[ord('l')]]
        out['cuts'][f'{cut}-{weight}'] = {
            'ascent': hhea.ascent, 'descent': hhea.descent, 'xHeight': os2.sxHeight or top('x'), 'capHeight': os2.sCapHeight or top('H'),
            'ascender': top('l'), 'descender': low('p'), 'stem': el.xMax - el.xMin,
            'underlinePosition': font['post'].underlinePosition, 'underlineThickness': font['post'].underlineThickness,
            'widths': {f'{c:04X}': widths[g][0] for c, g in cmap.items() if c < 0x3000 or 0xFB00 <= c < 0xFB07},
            'kerning': [[f'{a:04X}', f'{b:04X}', round(v)] for (a, b), v in sorted(pairs.items()) if round(v)],
        }
        m = out['cuts'][f'{cut}-{weight}']
        if not size:
            # Its figure one stands alone in a wide place, as in a column of numbers.
            one = glyf[cmap[ord('1')]]
            one.recalcBounds(glyf)
            m['one'] = [one.xMin, one.xMax]
        print(cut, weight, {k: v for k, v in m.items() if k not in ('widths', 'kerning')}, len(m['widths']), 'widths', len(m['kerning']), 'pairs')
# The two fonts of even width: logs and the file editor (Cascadia Mono), compared files and config values (Consolas). WPF's line height
# comes from the 'typo' numbers where a font asks for them and from the 'win' ones where it does not.
def stroke(font):
    """How wide the left upright of an n is, halfway up."""
    from fontTools.pens.recordingPen import DecomposingRecordingPen
    from fontTools.pens.basePen import decomposeQuadraticSegment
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
    return round(across[1] - across[0])


out['mono'] = {}
for cut, files in {'Mono': {w: ('CascadiaMono.ttf', v) for w, v in WEIGHTS.items()},
                   'Console': {'Regular': ('consola.ttf', None), 'Bold': ('consolab.ttf', None)}}.items():
    for weight, (file, value) in files.items():
        font = TTFont('C:/Windows/Fonts/' + file)
        if value:
            for tag in ('GPOS', 'GSUB', 'GDEF'):
                if tag in font: del font[tag]
            font = instancer.instantiateVariableFont(font, {'wght': value}, inplace=True)
        os2, hhea, cmap, glyf = font['OS/2'], font['hhea'], font.getBestCmap(), font['glyf']
        typo = os2.fsSelection & 0x80
        for ch in 'xHlp': glyf[cmap[ord(ch)]].recalcBounds(glyf)
        out['mono'][f'{cut}-{weight}'] = {
            'ascent': hhea.ascent if typo else os2.usWinAscent, 'descent': hhea.descent if typo else -os2.usWinDescent, 'advance': font['hmtx'][cmap[ord('a')]][0],
            'xHeight': glyf[cmap[ord('x')]].yMax, 'capHeight': glyf[cmap[ord('H')]].yMax, 'ascender': glyf[cmap[ord('l')]].yMax, 'descender': glyf[cmap[ord('p')]].yMin,
            'stem': stroke(font), 'underlinePosition': font['post'].underlinePosition, 'underlineThickness': font['post'].underlineThickness}
        assert font['head'].unitsPerEm == 2048
        print(cut, weight, out['mono'][f'{cut}-{weight}'])
# What the text font lacks, Windows takes from its symbol font: how wide, and where the small arrow of the drop-down buttons sits.
symbols = TTFont('C:/Windows/Fonts/seguisym.ttf')
reach, known = symbols.getBestCmap(), out['cuts']['Text-Regular']['widths']
out['signs'] = {f'{c:04X}': symbols['hmtx'][g][0] for c, g in reach.items() if 0x2000 <= c < 0x3000 and f'{c:04X}' not in known}
arrow = symbols['glyf'][reach[0x25BE]]
out['smallArrow'] = [arrow.xMin, arrow.yMin, arrow.xMax, arrow.yMax]
print(len(out['signs']), 'widths of signs, small arrow', out['smallArrow'])
with open(os.path.join(os.path.dirname(os.path.abspath(__file__)), 'metrics.json'), 'w', encoding='ascii', newline='\n') as f:
    json.dump(out, f, separators=(',', ':'))
print(os.path.getsize(f.name), 'bytes')
