"""Says what differs between the element lists (.tree) that tools/smoke/showcase and tools/linux-shots write beside their pictures.

Usage: python -I compare.py <folder of the Windows run> <folder of the Linux run> [--tolerance 0.6] [--max 14] [--all] [--texts] [--only <part of a name>]

A list has one line for each thing that can be seen: kind, words or name, place, size, letter size, weight, colour, opacity. Things are
matched by kind and words, the nearest first. What is only on one side, stands elsewhere or has another size, colour, letter size or
weight is written; two pages that are the same write nothing."""
import argparse, collections, glob, os, re, sys

WEIGHTS = {'Normal': '400', 'Regular': '400', 'Medium': '500', 'DemiBold': '600', 'SemiBold': '600', 'Bold': '700', 'Light': '300'}
# Parts of the controls' own templates, which are built differently on the two sides.
SKIP = {'HeaderPanel', 'DG_ScrollViewer', 'DGR_Border', 'DropToggle', 'ContentSite', 'HeaderSite', 'Thumb', 'Track', 'CheckMark', 'Popup', 'Bg', 'Bd', 'Border'}


# What the Linux launcher calls a part of Windows (tools/linux-port/Words.cs), and what Windows calls it.
WORDS = [('in the file manager', 'in Explorer'), ('Open with Desktop', 'Open with Windows'), ('goes to the trash', 'goes to the Recycle Bin'),
         ('is in the trash', 'is in the Recycle Bin'), ('Kept in a private file on this PC.', 'Kept encrypted for your Windows account on this PC.'),
         ('instead of smooth icons', 'instead of the Windows icons'), ('System: ', 'Windows version: '), ('Browse for java...', 'Browse for java.exe...')]


def plain(words):
    """The words without what changes from run to run (dates, times, paths, the test server's port) and in Windows' names for things."""
    for ours, theirs in WORDS: words = words.replace(ours, theirs)
    words = re.sub(r'\d{1,2}/\d{1,2}/\d{4}( \d{1,2}:\d\d [AP]M)?', '<date>', words)
    words = re.sub(r'\b\d{1,2}:\d\d [AP]M\b', '<time>', words)
    words = re.sub(r'\bin \d+(\.\d+)? s\b', 'in <time>', words)
    words = re.sub(r'127\.0\.0\.1:\d+', '<server>', words)
    words = re.sub(r'\b\d\d:\d\d:\d\d\b', '<time>', words)
    words = re.sub(r'\b\d+ (min|hours?|days?|seconds?|sec|h|s) ago', '<ago>', words)
    words = re.sub(r'[A-Z]:\\\S+|(?<!\S)/(?:home|tmp|opt)/\S+', '<path>', words)
    return re.sub(r'\s+', ' ', words).strip()


def load(path, texts):
    out = []
    with open(path, encoding='utf-8-sig') as lines:
        for line in lines:
            f = line.rstrip('\n').split('\t')
            if len(f) < 10 or f[0] == 'part' and (texts or f[1][:1].islower() or f[1] in SKIP or re.fullmatch(r'Part\d+', f[1])): continue
            if f[0] in ('scroll', 'table'):
                out.append((f[0], plain(f[1]), *map(float, f[2:6]), 0, f[6] + ' | ' + f[7], '-', '1'))
                continue
            x, y, w, h, size = map(float, f[2:7])
            if f[0] == 'fill' and texts: continue
            out.append((f[0], plain(f[1]), x, y, w, h, size, WEIGHTS.get(f[7], f[7]), f[8].upper(), f[9]))
    # The scroll area of a table has the table's name on Linux and its own on Windows.
    for i, e in enumerate(out):
        if e[0] == 'scroll' and e[1] in ('DG_ScrollViewer', 'Bd'):
            around = [t for t in out if t[0] == 'part' and t[2] <= e[2] + 1 and t[3] <= e[3] + 1 and t[2] + t[4] >= e[2] + e[4] - 1 and t[3] + t[5] >= e[3] + e[5] - 1]
            if around: out[i] = (e[0], min(around, key=lambda t: t[4] * t[5])[1], *e[2:])
    return out


def pairs(a, b):
    """Which thing of one list is which of the other: the same kind and words, the nearest first."""
    there = collections.defaultdict(list)
    for j, g in enumerate(b): there[g[:2]].append(j)
    near = sorted((abs(b[j][2] - e[2]) + abs(b[j][3] - e[3]) + 0.2 * (abs(b[j][4] - e[4]) + abs(b[j][5] - e[5])), i, j) for i, e in enumerate(a) for j in there[e[:2]])
    mine, taken = {}, set()
    for _, i, j in near:
        if i in mine or j in taken: continue
        mine[i] = j
        taken.add(j)
    return mine, taken


def numbers(text): return [float(v) for v in re.findall(r'-?\d+(?:\.\d+)?', text)]


def scrolled(e, g, tolerance):
    a, b = numbers(e[7]), numbers(g[7])
    if e[0] == 'scroll' and len(a) == len(b) == 4:
        # In shares of the whole, because a list that scrolls by rows on Windows counts rows.
        def shares(k, n): return min(1, k[5] / max(n[1], 0.01)), n[3] / max(n[1], 0.01), min(1, k[4] / max(n[0], 0.01)), n[2] / max(n[0], 0.01)
        # A text box counts the pixels beside its words on Linux.
        boxed = all(3.4 < v - u < 4.6 for u, v in ((e[4], g[4]), (a[0], b[0]))) and abs(e[5] - g[5]) < 0.1 and abs(a[1] - b[1]) < 0.1
        if not boxed and max(abs(u - v) for u, v in zip(shares(e, a), shares(g, b))) > 0.004:
            return f'{e[0]} "{e[1][:46]}": view {e[4]:g}x{e[5]:g} of {e[7]} -> {g[4]:g}x{g[5]:g} of {g[7]}'
    elif len(a) != len(b) or max((abs(u - v) for u, v in zip(a, b)), default=0) > tolerance: return f'{e[0]} "{e[1][:46]}": {e[7]} -> {g[7]}'
    return None


def changed(e, g, tolerance):
    if e[0] in ('scroll', 'table'): return scrolled(e, g, tolerance)
    dx, dy, dw, dh = (g[k] - e[k] for k in (2, 3, 4, 5))
    if e[0] not in ('text', 'box'): tolerance = max(tolerance, 1.01)
    bad = []
    if abs(dx) > tolerance or abs(dy) > tolerance: bad.append(f'moved {dx:+.1f},{dy:+.1f}')
    if (abs(dw) > tolerance or abs(dh) > tolerance) and not (e[0] == 'image' and dw <= 0 and dh <= 0): bad.append(f'size {e[4]:g}x{e[5]:g} -> {g[4]:g}x{g[5]:g}')
    if e[0] in ('text', 'box'):
        if abs(e[6] - g[6]) > 0.05: bad.append(f'letters {e[6]:g} -> {g[6]:g}')
        if e[7] != g[7]: bad.append(f'weight {e[7]} -> {g[7]}')
        # Black words on the dark accent are a mistake of the Windows side that Linux does not copy.
        if e[8] != g[8] and (e[8], g[8]) != ('FF000000', 'FFF5F4EF'): bad.append(f'colour {e[8]} -> {g[8]}')
    if e[9] != g[9]: bad.append(f'opacity {e[9]} -> {g[9]}')
    return f'{e[0]} "{e[1][:46]}" at {e[2]:g},{e[3]:g}: ' + '; '.join(bad) if bad else None


def compare(windows, linux, name, tolerance=0.6, texts=False):
    """The differences between one page's two lists, from top to bottom, and how many things Windows' has."""
    a, b = load(windows, texts), load(linux, texts)
    mine, taken = pairs(a, b)
    notes = []
    for i, e in enumerate(a):
        if i not in mine: notes.append((e[3], e[2], f'ONLY WINDOWS {e[0]} "{e[1][:60]}" at {e[2]:g},{e[3]:g} {e[4]:g}x{e[5]:g}'))
        elif note := changed(e, b[mine[i]], tolerance): notes.append((e[3], e[2], note))
    notes += [(g[3], g[2], f'ONLY LINUX   {g[0]} "{g[1][:60]}" at {g[2]:g},{g[3]:g} {g[4]:g}x{g[5]:g}') for j, g in enumerate(b) if j not in taken]
    return [n for _, _, n in sorted(notes)], len(a)


def folders(windows, linux, only='', tolerance=0.6, limit=14, texts=False, title=''):
    total = collections.Counter()
    for path in sorted(glob.glob(os.path.join(windows, '*.tree'))):
        name = os.path.basename(path)[:-5]
        if only not in name: continue
        other = os.path.join(linux, name + '.tree')
        if not os.path.exists(other):
            total['missing'] += 1
            print(f'== {title}{name}: no Linux list')
            continue
        notes, count = compare(path, other, name, tolerance, texts)
        total['lists'] += 1
        total['equal'] += not notes
        total['notes'] += len(notes)
        if notes:
            print(f'== {title}{name}: {len(notes)} of {count}')
            for n in notes[:limit]: print('  ', n)
    return total


if __name__ == '__main__':
    sys.stdout.reconfigure(encoding='utf-8', errors='replace')
    ask = argparse.ArgumentParser(description='What differs between a Windows and a Linux run of the same scenario.')
    ask.add_argument('windows')
    ask.add_argument('linux')
    ask.add_argument('--only', default='')
    ask.add_argument('--tolerance', type=float, default=0.6)
    ask.add_argument('--max', type=int, default=14)
    ask.add_argument('--all', action='store_true')
    ask.add_argument('--texts', action='store_true')
    a = ask.parse_args()
    total = folders(a.windows, a.linux, a.only, a.tolerance, None if a.all else a.max, a.texts)
    print(f"{total['lists']} lists, {total['equal']} the same, {total['notes']} differences" + (f", {total['missing']} without a Linux list" if total['missing'] else ''))
