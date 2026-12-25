# Changelog

Version numbers went from 1.8.3 back to 0.8.4. Launchers on 1.x are offered the 0.x releases
as 1.x so they keep updating; after 0.x the next major version is 2.0.

## 0.9.25 - 2026-12-25

The Linux launcher only; the Windows one stays at 0.9.23.

- Lines, edges and small shapes are drawn the way Windows draws them: dividing lines are as soft,
  cards and lists fade at the edge where they are cut off, and shapes such as the Discord mark and
  the arrows of the file tree stand in the same place.

## 0.9.24 - 2026-12-25

The Linux launcher only; the Windows one stays at 0.9.23.

- Every page, menu and dialog is now the Windows launcher's own: the same places, sizes, words,
  colours and icons. The text uses free fonts cut to the measures of Windows' own.
- With that come the parts Linux did not have: the Classic and Vanilla looks, a background picture,
  the search in Settings, the size and row options of the mod list, click sounds, page transitions,
  colours in the file editor, descriptions and changelogs with their formatting, and the window
  that puts damaged launcher files back.
- Files, folders and worlds are listed by name as on Windows, and a file ending in .JAR or .ZIP is
  found like one in small letters.
- `cloudlauncher --update` in a terminal installs the newest version without opening a window. A
  launcher that could not open its window looks for an update by itself at the next start.
- Not there yet: the description editor with its formatting buttons (descriptions are edited as
  Markdown), dropping files in from the file manager, smooth icons in the Classic look, and the
  custom game window.

## 0.9.23 - 2026-12-21

Both launchers.

- Offline accounts can be added without signing in with Microsoft first. Type a name on the
  Account page and add it.

## 0.9.22 - 2026-12-15

Both launchers.

- Settings stay the way you left them in a pack someone else owns. Update Before Play put every
  file of the pack back to the owner's copy, so anything you changed in game that a mod keeps in
  config/ was gone at the next start. An update now brings only what the owner changed since your
  last one: a file you changed stays yours until the owner changes that same file. Delete a file to
  get the pack's copy back.
- A mod you switched off in someone else's pack stays off after an update, instead of being
  downloaded again and switched back on.
- Downloading the shared copy over an upload conflict keeps your changes to files nobody else
  changed, so uploading again carries them.
- Instances on Minecraft 26.1 and later start: the launcher gave them Java 8, which stops at once
  with "Unrecognized option: --enable-native-access". They now get Java 25, downloaded when this
  PC has none. Minecraft 1.20.5 and 1.20.6 get Java 21 instead of 17.
- When a Minecraft version's own file asks for a newer Java than the launcher expects, the launcher
  uses that one, so a later release that moves to a newer Java still starts.

## 0.9.21 - 2026-12-08

The Linux launcher only; the Windows one stays at 0.9.20.

- Starting CloudLauncher again while it is minimized brings the window back the way it was:
  maximized if it was maximized. A window that opens maximized now also knows its normal size and
  place, so un-maximizing it gives those back instead of a small window in a corner of the screen.
- Planning boards: Modpack Management has the Planning tab, with boards, cards, links, sections,
  placeholders, the Discord card, and drawing with the pen, highlighter and eraser, lasso select
  included. A board made on Windows opens on Linux as it was left, and the other way round.
- File Management, from the button on an instance's Files tab: Files, Editor, Share & Sync,
  Hosting, Cleanup and Compare. The editor has no syntax colours on Linux.
- The Browse buttons for resource packs, shader packs, worlds and data packs open the store inside
  the launcher, as on Windows, instead of the store's website.
- Mods, resource packs and bundles hosted on the server have their pages: overview, compatibility,
  collaborators, versions and uploading a new version. The mod browser lists hosted mods under
  CloudLauncher, and Create Hosted Mod From Jar on a mod's menu hosts a jar no store knows.
- Import on the Mods, Resource packs, Shader packs and Worlds pages, and installing from the store
  browsers, use the same import card as Windows: where it goes, and whether to publish it too.
- Update All in Modpack Management shows the review first (tick the mods, read what changed;
  locked and risky updates start unticked), then each mod's progress.
- Modpack Management has the Configs tab, and Graph View draws the graph. The mod browser's
  Versions tab shows each version's changelog, and Custom offers the download options.
- Settings has Display scale (Ctrl + and Ctrl - zoom the whole launcher, Ctrl 0 goes back to
  100%, Ctrl + wheel and a touchpad pinch zoom too), Appearance (accent colour, corner radius,
  pixel fonts), Mods, moving the instances folder, Files that never leave this PC and Minecraft
  defaults. Delete Account is on the Account page, and categories and tags take a custom colour.
- Accent shades are worked out as on Windows, so the two launchers look the same: text on an
  accent button is off-white and the selected page in the side bar is a shade fainter.
- Still Windows only: launching the game in CloudLauncher's custom window, and the Classic and
  Vanilla looks.

## 0.9.20 - 2026-12-08

- The launcher opens the way it was closed: maximized if it was maximized, otherwise at the same
  size and place. Un-maximizing it then gives back the size it had before. If that place is no
  longer on a screen (a monitor was unplugged), the window moves onto the nearest one.
- Add to folder on an instance's right-click menu works again: it opens the list of folders, and
  picking one files the instance there (picking it again takes it out). Folders the instance is
  already in carry a tick. Before, the menu item did nothing.
- The instance page has a Shaders tab next to Resources: the instance's shader packs, with a
  switch on the one Iris, Oculus or OptiFine loads. An instance uses one at a time, so switching a
  pack on switches the last one off, and switching it off turns shaders off. Browse shader packs,
  Import... (or drop zips on the list) and the folder button are at the top; right-click a pack to
  show it in its folder or delete it. An instance without a shader loader says so above the list.
- The instance page's Mods tab can be sorted: Sort above the list offers Priority (the order it
  always had), Name, Version, Source, Add date, Updates, Status (disabled first), Side (client-only,
  then server-only, then both) and Licence, and the arrow beside it reverses the order. Clicking a
  column header picks the same sort, and the choice is remembered. Sorting by Add date, Side or
  Licence adds a column that shows it.
- The licence is the one the mod's own jar names: Forge and NeoForge mods always name one, and
  most Fabric and Quilt mods do. Mods that name none sort last. It also shows in each mod's
  tooltip.
- In a narrow side panel, or zoomed in, the Mods tab no longer squeezes its icon, Update and switch
  columns to slivers with an empty strip beside them: the version column gives way first.
- Several mods can be selected on the Mods tab with Ctrl-click, Shift-click or Ctrl+A. A bar above
  the list then offers Enable, Disable, Update, Delete (which asks first) and Options, every mod
  option for the whole selection, as right-clicking the selection does. Esc clears the selection
  and Delete deletes it.
- Modpack Management's List view sorts by Side and Licence too, and its Update date sort is now
  called Updates, which is what it sorts by. Ctrl-click and Shift-click on a row select there as
  well, not only on its checkbox.
- Ctrl + and Ctrl - zoom the whole launcher a step, Ctrl 0 goes back to 100%, and Ctrl + mouse
  wheel zooms too, a touchpad pinch included. It is the Launcher scale in Settings > Display
  scale, which follows along, from 70% to 160%. Over a planning board or the dependency graph the
  wheel still zooms the board.
- Export as a modpack remembers what each instance's last export took from its folder: the next
  export opens with the same files ticked, and the line under the list says so. A file that is new
  since follows its folder, a new folder starts the way it always did, and files that are gone are
  forgotten. Recommended puts the usual folders back.
- The website offers the Linux download first to visitors on Linux, with the Windows one still a
  click away. Everyone else sees the page as before.
- CloudLauncher for Linux has nearly all of the Windows launcher now. An instance's page has every
  tab (Overview, Mods, Resources, Shaders, Screenshots, Worlds, Files, Options and Logs) and
  Modpack Management with export as a modpack. The Mods, Worlds, Resource packs, Shader packs,
  Servers, Config & scripts, Storage and Sharing pages are there too, with teams, sharing an
  instance and hosting a server.
- Still Windows only: planning boards, File Management, and the in-launcher browsers for resource
  packs, shader packs, worlds and data packs. On Linux their Browse buttons open the store's
  website.

## 0.9.19 - 2026-11-25

- Mods whose authors only allow CurseForge's own website and app to download them can be added from
  the mod browser too, not only from a modpack import. The launcher fetches everything else (the
  mod's dependencies included) and brings up the download-by-hand window for the rest: its Download
  button opens the file's page on curseforge.com, which starts the download by itself, and the
  launcher moves the file into the instance as soon as it lands in the Downloads folder. Closing the
  window right after clicking Download is fine: the launcher keeps looking for the file for a while.
- The same for the Mods page's Install, for mod updates (the old version is removed once the new one
  is in, and an update whose file is already in the folder completes at once), and for resource
  packs added from an instance's browser.
- Files picked for this PC's own folder (local/mods) are listed on this PC only; a shared
  instance's list still travels with it, so a friend is asked for the same files.
- CloudLauncher for Linux: the same launcher on the same services, for 64-bit Linux desktops. It has
  the instances, sync, Play, mods (with the download-by-hand window), modpacks, Microsoft sign-in by
  code at microsoft.com/link, and signed self-updates. Data lives in ~/.local/share/CloudLauncher.

## 0.9.16 - 2026-11-22

- A background picture of your own: Settings > Appearance > Background image. Pick a screenshot or
  any picture and it sits behind the whole launcher, under a wash of the launcher's own colour so
  text stays easy to read. Pages, the sidebar and the title bar show it; cards, menus and text boxes
  stay solid. It works with Slate, Vanilla and Classic.
- Place it the way Windows places a wallpaper (Fill, Fit, Stretch, Tile or Center), choose how much
  it is dimmed, and blur it if you like, the way Minecraft blurs the world behind its menus.
- The picture is copied into the launcher's own folder, so moving or deleting your file afterwards
  does no harm. Remove puts the plain background back and leaves your file alone. A photo taken with
  the phone on its side comes out upright.

## 0.9.15 - 2026-11-19

- Drawing on a planning board with a pen on a touch screen is steadier. While the pen is near the
  screen, the hand holding it no longer moves or zooms the board, and the touchpad's scrolling and
  clicks do nothing on the board either. The pen always draws, whatever fingers were doing, and a
  palm that lands a moment before the pen and nudges the board is put back as the pen arrives.
- A finger that lifted off the board somewhere else could stay down as far as the board knew. The
  next finger then zoomed the board as if something were pressing the screen, or the board stayed
  stuck in a move with a four-way arrow under the pen, which wouldn't draw. Fingers are now
  followed over the whole page and let go of as soon as Windows has them up.
- The pointer under the pen while drawing is the board's (none, for the pen and the highlighter),
  not that of whatever the mouse last touched, so no stray arrow or hand turns up over the line.
- A finger can no longer leave a line that vanishes as it lifts.
- With "Draw with a finger too" on, a second finger touching down while the first has been drawing
  for a moment is taken for a resting hand, and the line is kept. Two fingers landing together
  still zoom.
- A quick pen stroke over the board is never taken for a Windows flick.

## 0.9.14 - 2026-11-18

- While a pack's planning boards are shown in a Discord channel, each board has a Discord tick at
  the top, beside its name. Untick it and that board stays out of Discord: its message comes down
  (or the channel's one message moves on to another board), it leaves the board list there, and
  the live view in the browser and the Activity stop showing it too. Tick it again and it goes
  back up. The tick syncs with the board to your other PCs and the pack's editors, a copy of a
  board keeps it, and Ctrl+Z never changes it.
- Boards kept out of Discord have a small crossed-out eye in the boards rail, and Tools > Show in
  Discord says which boards are left out of the channels.
- Categories in the boards rail can be dragged into a new order: drag a category's heading and its
  boards come with it. Holding a drag near the top or bottom of the rail scrolls it, for boards too.
- In a narrow window the planning toolbar's status message now shortens to the room it has
  instead of running under the buttons.

## 0.9.13 - 2026-11-15

- No pointer over the pen while drawing on a planning board any more. While the pen (or the mouse)
  hovers, a small dot in the line's own colour and width shows where it will land, and it goes the
  moment you start drawing.

## 0.9.12 - 2026-11-15

- Planning boards can be drawn on. Draw (or the D key) turns it on: the pen, the mouse or a finger
  then draw on the board, over the cards, and a palette at the top holds a pen, a highlighter, an
  eraser and a select tool, eight colours, three widths, undo and redo. The pen draws thicker the
  harder you press, and a line drawn zoomed out is as thick on screen as one drawn at 100%.
- The back of the pen erases, any time you flip it, drawing or not. The eraser takes the part of a
  line it passes over, or whole lines if you tick that in the palette's menu. Holding the pen's
  side button while drawing selects instead of drawing.
- Select picks lines by drawing a loop round them, or by tapping one: drag them to move them,
  press Delete (or the bin on the palette) to remove them, or pick a colour or a width to change
  them. Ctrl+C, Ctrl+V and Ctrl+D copy, paste and duplicate them.
- While drawing, one finger moves the board and two fingers zoom it; "Draw with a finger too" in
  the palette's menu makes a finger draw instead. Outside drawing, two fingers zoom the board as
  well.
- Drawings are saved with the board, sync live to your other PCs and the pack's editors with the
  rest of it, undo with Ctrl+Z, and show in the board's Discord message and in the live viewer in
  the browser. Tools > Show drawings hides them on every board, and Tools > Clear the drawing rubs
  out one board's.

## 0.9.11 - 2026-11-03

- Mods can be marked Early access: right-click a mod in an instance and choose Early access, and
  its row shows EARLY. The mark belongs to the mod rather than the file, so a newer jar of the same
  mod keeps it, and it is saved with the instance.
- Exporting a modpack leaves the early-access mods out unless "Include early-access mods" is
  ticked, and the summary says how many were left out. Off, the export is a release; on, it is an
  early version of the pack.
- When some of the launcher's own files are missing from the folder it runs from (a copy unzipped
  into Downloads that was later cleaned up, for example), it now says so when it opens and offers
  to repair itself: it downloads the same version again, checks its signature and puts back only
  the missing files. Before, it closed without warning the moment it needed one of them.

## 0.9.10 - 2026-10-20

- Planning boards can now be shown in a Discord channel. On the planning page, Tools > Show in
  Discord links one: paste the channel's webhook URL (in Discord: the channel's settings,
  Integrations, Webhooks) and every board is posted there as a picture of the board, with how far
  along each section is. The messages follow every change to the boards by themselves, about ten
  seconds after you stop editing, and each one has a button that opens the live boards in a
  browser, where anyone in the channel can zoom and pan around. Tick "Only this board" to show
  just the one you are on.
- The same window lists the channels a pack's boards are shown in. Each can be redrawn or removed,
  and removing one takes its board messages down.

## 0.9.9 - 2026-10-19

- CurseForge modpacks with files the launcher isn't allowed to download (authors can switch off
  downloads outside CurseForge's own site and app) now open a "Download by hand" window when the
  import finishes. Each file has a Download button that opens its download page on
  curseforge.com, and the launcher watches your Downloads folder: each file is recognised by its
  fingerprint as soon as it lands, even under a browser's "(1)" name, and goes into mods,
  resourcepacks or shaderpacks, switched off if the pack ships it off. Files can also be added
  with Add files or dropped on the window, a file you don't need can be skipped, and another
  folder can be watched instead of Downloads.
- While files are still missing, the instance page shows how many beside Play, and Play asks
  first: get them, or play anyway.

## 0.9.8 - 2026-10-15

- Planning boards are live. Every change is saved to the server as you make it, and the boards
  update by themselves on your other PCs and for everyone on the pack, with no upload or download
  of the pack. When two people change a board at the same time, both sets of changes are kept. A
  badge on the board's toolbar says whether it is synced; changes made offline are sent when the
  server is back. People with view-only access see changes as they happen, and their own edits
  stay on their PC.
- The memory sliders go up to all of the PC's memory instead of stopping at 32 GB.
- A selection box on a planning board (Shift-drag) now takes in the sections it reaches, and
  dragging the selection moves those sections with their cards. A box started inside a section
  still selects only the cards in it.
- The planning board's left rail is only the board list now; add mods with the Mod button.
- Fixed: after a game exited or crashed, the instance page could keep showing Kill instance or
  Stop, and clicking it started the game again.

## 0.9.7 - 2026-09-28

- Modpack management has a Configs tab: the instance's configs, KubeJS scripts, defaultconfigs
  and world server configs, with search, edit, compare and copy.
- Edited configs are tracked. An Edited filter and badge show every config that changed since
  the launcher first saw it, and "To defaultconfigs" copies or moves them into defaultconfigs so
  the pack ships them as its defaults. Configs that already have a defaultconfigs copy say
  whether it matches.
- Data packs: browse and install them from Modrinth and CurseForge, and switch them on and off
  per world from the world's new Data packs tab. Adding from a file or by dragging works too.
- Mods that load packs for every world (Paxi, Global Packs, Open Loader and similar) are
  supported: their always-on resource packs and data packs are listed, can be added, moved and
  (for Paxi) put in order, and an install can go straight into them.
- Planning boards take placeholders for mods that aren't in the pack yet, with a status such as
  "Needs a port", a link and a note. A list shows what is still left to find, and a placeholder
  turns into the real mod's card once the mod is added.
- The version picker and the Versions tabs show the selected version's changelog.
- An option in Settings > Mods makes the Update button open the version picker instead of
  updating to the newest version. Right-click an Update button for the other choice.
- Search boxes have an X to clear them.
- Selected text is clearly highlighted in every look and accent.
- Fixed: changelogs opened from a card showed nothing, clearing a search after pressing Enter
  didn't bring the full list back, and turning resource packs on could break the "fabric" and
  mod resources entries.

## 0.9.6 - 2026-09-27

- Updating the launcher is quick wherever it is installed. The updater used to back up the whole
  folder the launcher runs from; for a launcher kept in Downloads that meant copying everything in
  Downloads, minutes with no window, and opening the launcher again in that time made the update
  fail and put the old version back. It now backs up only the files the update replaces.
- Only one update runs at a time, and a launcher opened while an update is being installed closes
  at once; the updater opens it when it is done.
- Opening the launcher while it is already running brings the open window to the front without
  an error report.
- A failed update's log names the files that could not be replaced.

## 0.9.5 - 2026-09-27

- Memory: the Settings default ("Maximum RAM allocated to new instances") is used again. It was saved
  but ignored, so every instance without its own value got 16384 MB on a PC with 32 GB or more. An
  instance's own memory slider now saves however it is moved.
- The Graph and Planning views stay smooth when zoomed far out. Dependency lines, links and the
  planning grid are drawn once per zoom instead of on every frame, and mod names show at every zoom
  again.

## 0.9.4 - 2026-09-27

- NeoForge versions show again when creating or editing an instance. NeoForge's own version list
  broke today and listed only its two newest betas; the launcher now falls back to another index
  when that happens and keeps the last full list on this PC.
- NeoForge builds for the year-numbered Minecraft versions (26.1.2, 26.3, ...) are matched to the
  right Minecraft version.

## 0.9.3 - 2026-09-27

- Instances can be duplicated: right-click one and pick Duplicate. The copy gets the same Minecraft
  version, loader, mods, configs and settings, and its worlds if you want them.
- Signing in is optional. The launcher opens straight to Instances, and everything that needs no
  account works without one: making, importing and playing instances, browsing and installing
  mods and modpacks, worlds, resource packs, shaders, servers and configs. An account is for
  sharing, syncing and hosting.
- Instances made without an account stay on this PC. Once signed in, right-click one (or open its
  Options) and pick Add to my account to share it; it keeps its settings and files. Deleting one
  sends its folder to the Recycle Bin.
- A new install no longer downloads Create Ultimate Selection 2 by itself, and opening a shared
  instance that was never downloaded offers a Download button instead of starting straight away.
- Deleting an instance while it downloads stops the download first and removes what it fetched.
- Update checks can run at up to 100 per second (was 20). Server: per-user store limits raised to
  match, and launchers that are not signed in can use the store proxy.

## 0.9.2 - 2026-09-26

- CurseForge and Modrinth: when a store, or the launcher server in front of it, asks for a
  pause, the launcher waits and tries again by itself and says "CurseForge is busy, trying
  again..." instead of failing. "API key" only ever comes up when it is about your own key.
- Files whose authors turned off third-party downloads are named, with a link to the project
  page. A CurseForge import lists them in manual-downloads.txt in the instance folder.
- Update checks answer more mods in bulk. The checks-per-second setting now covers both stores.
- Server: higher per-user limits, cached answers no longer count against them, and a short
  database hiccup no longer turns store requests away.
- Google sign-in is only offered when the server has it set up.
- The contact address is contact@cloudlauncher.co.
- The website was rewritten, with the source on GitHub linked from it.

## 0.9.1 - 2026-09-26

- The launcher and website moved to cloudlauncher.co. Existing installs switch to the new
  address by themselves once their DNS resolver knows it; the old address keeps working.
- Mod, pack and world icons are no longer cropped when they aren't square.
- Planning notes shrunk to their title keep the resize grip clear of the text.
- Discord link in the sidebar, in Settings > About and on the website.

## 0.9.0 - 2026-09-25

- New app icon.
- Instances can be shown as cards or as a compact list (toggle at the right of the folder strip).
- Updates are signed. The launcher checks the signature, size and hash of a download before
  installing it and refuses anything that doesn't match.
- Sign-in tokens are stored encrypted for your Windows account instead of in settings.json.
- Account page: change your username, download your data, delete your account.
- Privacy policy and terms, linked from sign-up and Settings > About.
- Settings > About: version, licenses, links, "Report a problem" and "Open logs". The launcher
  now keeps a log file.
- Offline accounts are called offline accounts, and adding one needs a Microsoft account that
  owns Minecraft.
- Links from descriptions and store pages only ever open in the browser.
- Safer handling of files from modpacks, shared instances and downloads.
- New address: https://cloudlauncher.co. Existing installs move over by themselves.
- Server: fixed sign-in rate limiting behind the proxy, account lockout after repeated wrong
  passwords, storage limits now cover every kind of upload, unused files are cleaned up, and a
  long list of smaller hardening fixes.
- Bundles the latest .NET 10 runtime.

## 0.8.4 - 2026-09-25

- CurseForge exports list mods, resource packs and shaders that CurseForge has instead of
  packing them into the zip, including mods built separately per store.
- Files whose authors disabled third-party downloads are named when the export finishes.
- Importing a CurseForge pack puts its resource packs and shaders in the right folders.
- Files tab: removed the "Recently changed" row. Logs tab: count and level filter stay on the
  right.

## 1.8.3 - 2026-09-25

- Sharing is one Overview of everything shared by you or with you, with filters and search.
- Redeem a link: paste a share link or team code, see what it gives you, then accept.
- Share links open a page in the browser that explains how to use them.
- Collaborators can upload versions and manage people on hosted mods, worlds, resource packs
  and shader packs, not just on instances.
- Planning boards snap to a 24 px grid, with a checkbox to turn it off.
- Rust is the default accent.
- Pages no longer draw twice when you open them.
- Export can include or leave out individual files inside folders; CurseForge zips include
  modlist.html.

## 1.8.2 - 2026-09-24

- Fixed the CurseForge key being cleared whenever you left the Settings page.
- With your own CurseForge key, requests can go straight to CurseForge.
- Descriptions no longer draw over dialogs.
- Accent-coloured text stays readable with dark accents.
- Files tab: share and unshare by dragging between panes.

## 1.8.1 - 2026-09-24

- In narrow windows, side pages cover the list instead of squeezing it.
- Action bars wrap instead of running under the search box.
- Instance page buttons rearranged to fit smaller widths.

## 1.8.0 - 2026-09-23

- New Slate look (the style of the Slate mods), with a Classic option and a Vanilla skin.
  Accent, corners, motion, pixel fonts and icons, shadows and sounds are all adjustable.
- The CurseForge key is stored encrypted, with a Test key button.
- Only one launcher window per profile.
- Right-click any version to read its changelog.
- Much faster update checks on big packs.
- Export instances as CurseForge .zip or Modrinth .mrpack.
- Your own public instances show up in the browser.

## 1.7.12 - 2026-09-22

- The dependency graph is far faster and can show up to 3000 mods.
- Fixed: enabling one world enabled every world with the same name.
- "Share an instance" opens a picker.
- Cloud storage tab shows totals, shared space and quota more clearly.

## 1.7.11 - 2026-09-22

- Storage is its own page and works without an account.
- Teams moved into Sharing.
- Sharing has a Cloud storage tab showing what you use on the server.

## 1.7.10 - 2026-09-22

- Resource packs and shaders always open their page when clicked.
- Clearer wording about which instances get something.

## 1.7.9 - 2026-09-22

- Worlds, Resource packs and Shader packs work the same way: one row per item, one switch,
  folders for organising, and a page per item with per-instance choices.
- Resource pack conflicts are shown for the selected instance.

## 1.7.8 - 2026-09-22

- Resource packs are listed in the selected instance's real load order.
- Worlds lists your saves, organised in folders.
- Planning boards are managed from a side rail.

## 1.7.7 - 2026-09-22

- Simpler handling of shared worlds, resource packs and shaders.
- Folder settings moved into a side panel.
- Worlds are managed from their own page.
- New Storage tab showing real disk use.

## 1.7.6 - 2026-09-22

- The Mods page filters apply to every tab, including the graph and the store.
- Browsing mods follows the selected instance's version and loader.
- Fixed the layout of the right-hand panel on browse pages.

## 1.7.5 - 2026-09-22

- The Defaults chip works like a folder.
- Small fixes to the New folder button and Hide unchecked.

## 1.7.4 - 2026-09-22

- Folders show everything, with members ticked.
- Downloading a world, resource pack or shader asks which instances it goes to.
- Categories follow the Mods page filters.

## 1.7.3 - 2026-09-22

- Installing a mod is much faster.
- Drag to reorder works properly.
- The folder strip can no longer take a page down with it.

## 1.7.2 - 2026-09-22

- Fixed the Instances page failing to load in 1.7.1.

## 1.7.1 - 2026-09-22

- Folder rules for versions, loaders and instances.
- Drag to set the load order.
- Resource packs and shaders list what every instance has.
- Double-click an instance to open its modpack management.

## 1.7.0 - 2026-09-22

- Worlds, resource packs, shaders and mods can be set as defaults for every compatible
  instance.
- The Mods page manages mods across all instances.
- One Import button everywhere.
- Pages keep their scroll position and search when you come back to them.
- Dates and times follow your Windows settings.

## 1.6.1 - 2026-09-21

- Every page lays out its buttons the same way.
- Host worlds, mods and shader packs as well as resource packs.

## 1.6.0 - 2026-09-21

- Invitations and share links, and a Sharing page.
- Host shader packs, config sets, KubeJS scripts and data packs.
- Files page, server hosting, team roles and an activity feed.
- Lists keep working while offline.

## 1.4.2 - 2026-09-21

- Pause and stop downloads.
- New description editor.
- Smoother scrolling.

## 1.4.0 - 2026-09-21

- Servers page: every server across your instances with live status, join from the launcher,
  and an RCON console.
- Config & scripts: search, compare and copy configs and KubeJS scripts across instances.
- Hosted mods: rename, delete, version changelogs, icons and a proper upload dialog.
- Teams: rename, transfer and leave. Account: change password, sign out everywhere, storage
  use.
- Worlds show seed, game mode and more, with backup, restore, duplicate and zip export/import.
- Resource packs can be turned on and ordered; shaders gained version choice and folders.
- Crash reports, screenshot menus and file management inside an instance.
- The graph view no longer freezes on big packs.

## 1.3.8 - 2026-09-20

- A pack shared with you waits under "Shared with me" instead of joining your list.
- Removing a shared pack from your list keeps your access.

## 1.3.7 - 2026-09-20

- "What's new" in Settings shows the changelog.
- Update all shows every changelog between your version and the new one.
- Shift-click to select a range in the list view.

## 1.3.6 - 2026-09-20

- The mod list no longer jumps when it refreshes.

## 1.3.5 - 2026-09-20

- Sort the mod list by category, with a heading per category.

## 1.3.4 - 2026-09-20

- Right-click menu on the Categories screen.

## 1.3.3 - 2026-09-20

- Categories fold in the graph view.

## 1.3.2 - 2026-09-20

- Theme colours apply to descriptions, tags and highlights.

## 1.3.1 - 2026-09-20

- Import categories from another instance.

## 1.3.0 - 2026-09-20

- Shaders page.
- Edit configs and KubeJS scripts inside the launcher.
- Parallel mod downloads with per-mod progress.
- Custom colours and colour-coded logs.
- Use your own CurseForge key.
- The launcher uses HTTPS.

## 1.2.0 - 2026-09-16

- Mods link to the store they came from.
- Filter mods by store, per-mod update channel, Update all with changelogs, Java version
  picker.
- Start server installs the matching NeoForge, Forge or Fabric server.

## 1.1.12 - 2026-09-10

- Notes: checkboxes, progress bars, task lists and folding.

## 1.1.9 - 2026-09-05

- Files marked as private are never uploaded with a pack.

## 1.1.7 - 2026-09-03

- Fixed a crash on startup after an incomplete browser component download.

## 1.1.4 - 2026-08-31

- Low mode adjusts distant-terrain settings only.
