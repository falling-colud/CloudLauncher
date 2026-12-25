# CloudLauncher for Linux

The Linux launcher runs **the Windows launcher's own pages** over **the same services**, on Avalonia 11. A page that changes on
Windows changes here with it; nothing is written twice.

| Folder | What it holds |
|---|---|
| `Ported/` | The Windows pages, controls, dialogs and themes, written by `tools/linux-port`. **Never edit these by hand**: change the Windows file and run the tool. |
| `Wpf/` | The part of WPF the pages use, under WPF's own names, on top of Avalonia: windows, frames, tables, dialogs, animations, layout. |
| `Wpf/Themes/` | Templates of the controls that are built differently in WPF and Avalonia (text box, scroll bar, menu, table...), and the system's own looks. |
| `Html/` | A small HTML and CSS engine for descriptions, change logs and store pages, where Windows uses WebView2. |
| `Platform/` | What a Linux desktop does its own way: updates, sign-in by code, the app menu, one running copy, window places. |
| `Views/` | The few views Linux has of its own: the sign-in card, the description viewer and its editor, the settings' extras. |
| `Assets/Fonts/` | Letters as wide as Windows' (`tools/ui-font`) and the pixel icons (`tools/slate-icons`). |

## Services

- The service files are linked from `../CloudLauncher/Services`, not copied. Code that only works on Windows sits behind `#if WINDOWS`
  in those files (the SDK defines `WINDOWS` for the `net10.0-windows` project only), with a Linux branch in `#else`, or behind
  `OperatingSystem.IsWindows()` at run time. The Windows project fails to build if `WINDOWS` is ever missing (`App.xaml.cs`).
- Data lives in `$XDG_DATA_HOME/CloudLauncher` (`~/.local/share/CloudLauncher`); secrets are 0600 files (no DPAPI); the recycle bin is
  the freedesktop trash (`Services/XdgTrash.cs`); folders open with `xdg-open` (`SafeLaunch`).

**Do not change files under `../CloudLauncher` from Linux work** unless the change is additive and keeps the Windows behaviour byte for
byte (an `#if WINDOWS` around existing code with a Linux `#else`).

## Pages

1. Change the Windows page.
2. `linux-port <repo>` (`tools/linux-port`) writes `Ported/` again; `--check` says whether it is up to date. Warnings name what it could
   not carry over.
3. Build. A WPF member the layer does not have yet is a compile error: add it to `Wpf/`, with WPF's behaviour.

`tools/linux-port/README.md` lists what the tool changes. The few texts that name a part of Windows and say something else here are in
its `Words.cs`.

### Layout

WPF lays a page out in fractions of a pixel and rounds only while it draws; Avalonia rounds as it lays out, and squeezes what does not
fit where WPF lets it stand over the edge and cuts it off. `Wpf/Exact.cs` and `Wpf/Layout.cs` give the pages WPF's rules, so that a
text stands on the same pixel on both systems. In hand-written XAML use the layer's `w:Border`, `w:Grid`, `w:StackPanel`,
`w:TextBlock`..., not Avalonia's.

`Wpf/Letters.cs` draws letters as heavy as Windows does: fitted to the pixels from top to bottom only, and light ones no bolder than
dark ones. It reaches into Avalonia.Skia's own classes; with a version where they look different, letters fall back to Avalonia's way.

### Files

Windows lists a folder by name and finds `a.JAR` for `*.jar`; Linux does neither. In this project `Directory` is
`Platform/WindowsOrder.cs`, which does both. `DirectoryInfo` is the system's: sort what it returns before showing it.

## Building and checking

Build at idle priority, with two nodes and no shared compiler server, so a build never gets in the way of anything else running:

    dotnet build CloudLauncher.Linux/CloudLauncher.Linux.csproj -nologo -v q -m:2 -p:UseSharedCompilation=false --artifacts-path <your own folder>

Never run the launcher with a window and never start Minecraft. Look at pages without one instead:

    tools/linux-shots/shots.ps1 -Out <folder> -Scenarios tour-pages,tour-dialogs -Windows

runs the same scenarios on both launchers against a fake server, saves a picture of every step, and `compare.py` lists every text, box
and picture that stands elsewhere or has another size, colour or weight. A page is done when that list is empty.

## Releases

`tools/release/build-linux.ps1` publishes a self-contained single file for linux-x64 and packs
`CloudLauncher-<version>-linux-x64.tar.gz` (the launcher, `install.sh`, the icon, the licences). The
server serves it at `/download/linux`, and the launcher updates itself from `/launcher/linux/latest`,
signed like the Windows packages (`UpdateVerifier`). After a change of packages or fonts, write the licence file again
(`tools/licenses/build_notices.py ... --linux`).

`cloudlauncher --update` installs the newest version without a window, and a start whose window never came up makes the next one look
for an update first (`Platform/StartGuard.cs`): a release that cannot start can still be replaced.

## Not here yet

- The window that holds the game with the instance beside it (`Views/MinecraftHostWindow.cs` stands in; its setting is hidden).
- The description editor shows Markdown instead of the finished page.
- Files dropped in from the file manager: Avalonia 11 takes no drops from other programs on X11.
- Smooth icons: with "Pixel icons" off (the Classic look) the pixel icons stay.
