"""Lists the user-visible words of the Windows launcher that the Linux launcher never shows.

usage: python -I strings_gap.py <repo> <out.txt>

Reads the XAML attributes that end up on screen (Text, Content, Header, ToolTip, Tag, Placeholder...) and the
string literals of the view code-behind, per Windows file; a string counts as present on Linux when the same
words (case, spaces, dots and ellipsis ignored) stand anywhere in CloudLauncher.Linux. Shared services are left
out: both launchers compile them.
"""
import html
import os
import re
import sys
from collections import OrderedDict

repo, out = sys.argv[1], sys.argv[2]
WIN = os.path.join(repo, 'CloudLauncher')
LIN = os.path.join(repo, 'CloudLauncher.Linux')
ATTR = re.compile(r'\b(?:[A-Za-z_]+\.)?(Text|Content|Header|ToolTip|Title|Placeholder|Hint|Label|Description|'
                  r'PlaceholderText|Watermark|Caption|Tip)="([^"{][^"]*)"')
CS_STR = re.compile(r'\$?@?"((?:[^"\\\n]|\\.)*)"')
WORDS = re.compile(r'[A-Za-z]{2,}')


def files(root, exts):
    for folder, dirs, names in os.walk(root):
        dirs[:] = [d for d in dirs if d not in ('bin', 'obj')]
        for n in sorted(names):
            if n.endswith(exts):
                yield os.path.join(folder, n)


def norm(s):
    s = html.unescape(s)
    s = re.sub(r'\{[^{}]*\}', ' ', s)
    s = s.replace('\\n', ' ').replace('\\"', '"').replace('\u2026', '...')
    return re.sub(r'[^a-z0-9]+', ' ', s.lower()).strip()


def looks_shown(s):
    if not WORDS.search(s) or len(s) < 3:
        return False
    if re.fullmatch(r'[A-Za-z0-9_.:/\\#*%-]+', s) and not re.match(r'^[A-Z][a-z]+$', s):
        return False                       # an identifier, a path, a key, a format
    return ' ' in s.strip() or re.match(r'^[A-Z][a-z]+$', s.strip()) is not None


def strip_comments(code):
    code = re.sub(r'/\*.*?\*/', ' ', code, flags=re.S)
    return re.sub(r'(?m)^\s*//.*$|(?<=[;{}),\s])//[^"\n]*$', '', code)


linux = []
for p in files(LIN, ('.cs', '.axaml')):
    linux.append(open(p, encoding='utf-8-sig').read())
linux_text = ' ' + norm(' '.join(linux)) + ' '

gap = OrderedDict()
total = 0
for p in files(WIN, ('.xaml', '.xaml.cs', '.cs')):
    rel = os.path.relpath(p, WIN).replace('\\', '/')
    if rel.startswith(('Services/', 'Themes/', 'Properties/', 'Animations/')) or 'DevWindow' in rel:
        continue
    code = open(p, encoding='utf-8-sig').read()
    found = []
    if p.endswith('.xaml'):
        code = re.sub(r'<!--.*?-->', ' ', code, flags=re.S)
        found = [m.group(2) for m in ATTR.finditer(code)]
        found += [m.group(1).strip() for m in re.finditer(r'>([^<>{}]+)<', code)]
    else:
        code = strip_comments(code)
        code = re.sub(r'(?m)^.*(AppLog\.|Debug\.|LogError|LogInfo|throw new Argument).*$', '', code)
        found = [m.group(1) for m in CS_STR.finditer(code)]
    for s in found:
        if not looks_shown(s):
            continue
        n = norm(s)
        if not n:
            continue
        total += 1
        if ' ' + n + ' ' not in linux_text:
            gap.setdefault(rel, OrderedDict())[s.strip()] = 1

with open(out, 'w', encoding='utf-8') as f:
    count = sum(len(v) for v in gap.values())
    f.write(f'{count} of {total} shown strings have no match on Linux, in {len(gap)} files\n')
    for rel, strings in sorted(gap.items(), key=lambda kv: -len(kv[1])):
        f.write(f'\n## {rel} ({len(strings)})\n')
        for s in strings:
            f.write('- ' + s[:220].replace('\n', ' ') + '\n')
print(f'{sum(len(v) for v in gap.values())} of {total} strings missing; files: {len(gap)}')
for rel, strings in sorted(gap.items(), key=lambda kv: -len(kv[1]))[:70]:
    print(f'{len(strings):5d} {rel}')
