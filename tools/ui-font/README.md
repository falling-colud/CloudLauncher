# ui-font: the Linux launcher's letters

Windows draws the launcher in Segoe UI Variable, which may not leave Windows. The Linux launcher brings its own font, so that every
text is exactly as wide there as on Windows, and every line breaks at the same word:

- `read_metrics.py` reads the letter widths, kerning and heights of Segoe UI Variable Text and Display, and of the older Segoe UI that WPF
  takes where a page names no font, into `metrics.json` (numbers only).
- `build_text_font.py <folder with Inter's TTF files> <output folder>` takes the letter shapes of Inter 3.19 (SIL Open Font License 1.1),
  gives each letter the width in `metrics.json`, and writes `CloudLauncherText-*.ttf`, `CloudLauncherDisplay-*.ttf` and `CloudLauncherSystem-*.ttf`.
- `build_mono_font.py <folder with JetBrains Mono's TTF files> <output folder>` does the same with JetBrains Mono 2.304 (same licence) for the
  two fonts of even width: `CloudLauncherMono-*.ttf` for Cascadia Mono (logs, file editor) and `CloudLauncherConsole-*.ttf` for Consolas
  (compared files, config values).
- `build_signs_font.py` draws `CloudLauncherSigns.ttf`: the small pictures in file lists that Windows takes from its emoji font.
  The drawings are our own.

The results are in `CloudLauncher.Linux/Assets/Fonts`. The licences of Inter and JetBrains Mono are part of `CloudLauncher.Linux/THIRD-PARTY-NOTICES.txt`
(written by `tools/licenses/build_notices.py ... --linux`).
