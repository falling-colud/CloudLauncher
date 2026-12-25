# linux-port: the Windows pages on Linux

The Linux launcher used to have pages of its own, written after the Windows ones, and they drifted: at 0.9.23 more than a quarter of the
Windows launcher's words, menus and options were missing or different. From 0.9.24 on the Windows pages themselves run on Linux.

## How it works

1. **`tools/linux-port`** (this tool, C# with Roslyn) reads the Windows sources and writes `CloudLauncher.Linux/Ported/`: `X.xaml` becomes
   `X.axaml`, `X.xaml.cs` becomes `X.axaml.cs`. The output is committed and never edited by hand: change the Windows file and run the tool
   again. `linux-port <repo>` writes, `--check` only says whether the committed output is up to date, `--out <folder>` writes elsewhere, and
   names after it limit it to those files.
2. **`CloudLauncher.Linux/Wpf/`** supplies the part of WPF the pages use on top of Avalonia, under WPF's names and namespaces: type aliases
   where Avalonia has the same control, C# extension members for what it lacks, controls of its own where the two behave differently.
   - `Layout.cs` and `Containers.cs`: panels, borders and texts that measure and arrange by WPF's rules; `Exact.cs`: whole pixels, cutting
     what is larger than its place, the last line of a trimmed text; `Letters.cs`: letters as heavy as Windows draws them.
   - `Events.cs`, `On.cs`: WPF's events; `Properties.cs`, `Rules.cs`: `Visibility`, triggers, styles by exact type.
   - `DataGrid*.cs`: the table; `Media.cs`, `Drawing.cs`: pictures and drawing; `Fonts.cs`: which font stands for which Windows font.
3. **`CloudLauncher.Linux/Wpf/Themes/`** holds the templates the two build differently (text box, combo box, scroll bar, menu, slider, tabs,
   table). Everything else in the theme is converted from `Themes/Controls.xaml`.

Where Linux really needs other code, the Windows file says so with `#if WINDOWS` / `#else`. The tool reads the files without `WINDOWS`, so
only the `#else` half reaches Linux. The Windows half must stay byte for byte what it was. `Words.cs` lists the texts that name a part of
Windows and say something else here ("Show in Explorer" is "Show in the file manager"); the tool warns when no page has one of them any more.

## What the tool changes in C#

- A header of `using` aliases per file (only for names that file uses), and full names where an alias does not reach.
- `Visibility = ...` on the page itself becomes `this.Visibility = ...`: extension members need a receiver.
- `DependencyProperty.Register...` becomes `Dp.Register...`; `OnRender` becomes `Render`; `new FontFamily(...)` becomes `WpfFonts.Make(...)`.
- `x.IsVisible` (WPF: visible on screen, read-only) becomes `x.IsEffectivelyVisible`; reading `.Text` goes through `WpfText`, which is never null.
- Constructors Avalonia does not have go through `Make`.
- A Windows call (`[DllImport] static extern`) gets the body the table `Natives` in `CsPort.cs` has for it; one that is not in there is a
  warning.

## What it changes in XAML

- `Style` becomes `Theme` / `ControlTheme`; property triggers become nested styles (`IsMouseOver` -> `:pointerover`, `TargetName` ->
  `/template/ #Name`); a data trigger becomes a binding (`c:Dt.B1`...) that sets a pseudo-class (`:d1`...) on the element.
- A style that others take over and give a template of their own is written in two halves (`XWithoutTemplate` and `X`), because in WPF the
  rules of a template go away with it, and a theme based on another keeps them.
- The rules of a template written straight onto an element become styles on that element.
- `{DynamicResource X}` on an element inside a data template becomes `{c:Res X}`: in WPF what a row's template says beats the element's own
  style in every state, in Avalonia a theme's resource there does not.
- `Visibility` becomes `c:El.Visibility`; events become `c:On.<Event>`, looked up on the page the element is in when the event comes.
- `ToolTip` -> `ToolTip.Tip`; panels, borders, texts, pictures, windows, pages, menus and tables -> the layer's own (`w:`, `wp:`).

## Checking

- `words.py <repo> <out.txt>` lists the Windows words that Linux never shows.
- `tools/smoke/showcase` runs scenarios on the Windows pages against a fake server. `linux-port --scenarios <folder>` ports them too, and
  `tools/linux-shots` runs them on the Linux pages. Beside every picture both write a `.tree`: each thing that can be seen, with its place,
  size, letter size, weight and colour, and what every area is painted with. `tools/linux-shots/compare.py` says what differs.
- With `CL_SHOTS_STATES=1` every picture is taken three times more: all its controls under the mouse, pressed, and with the keyboard.
- `tools/linux-shots/shots.ps1 -Out <folder> -Scenarios tour-pages -Windows` does all of that. The tour walks every page and dialog.
