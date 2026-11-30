# NewDesk

A replacement Windows 11 shell: taskbar, Start menu, system tray, quick panels, notification center,
clock and calendar, per-monitor desktops, with [Files](https://github.com/files-community/Files) as the file explorer.

**Rule one: nothing on the system may break.** NewDesk runs *alongside* `explorer.exe` and only hides
Explorer's taskbar. Every way out brings it back.

## Status: phase 4, desktop pages

NewDesk puts its own taskbar exactly where Explorer's was, on every monitor that had one, then hides
Explorer's. It shows open windows (click to switch or minimize, middle-click for a new instance),
the tray icons of running apps, and a clock. The Start button and the Windows key open NewDesk's own
Start menu; right-click the Start button for Windows' Start menu, Task Manager, Settings and the way out.

### Taskbar extras

- **Window previews**: hover a running program's button to see live previews of its windows (drawn by
  Windows' compositor, like Windows' own taskbar). Click a preview to bring that window to the front, the
  X or a middle click closes it. A program with several windows opens its previews on click as well.
- **Drag to reorder**: drag a button sideways. Pinned buttons stay among the pinned ones and their order is
  saved; other running programs keep their place until they close.
- **Pins per desktop page**: every desktop page has its own taskbar pins
  (`%LOCALAPPDATA%\NewDesk\pins\<page id>.json`). A new page starts with what is pinned in Windows; the
  first page keeps the pins NewDesk had before.
- **Three parts in every look**: the start of the bar, the programs' part and the corner (the Mac look's top
  bar: left, middle, right). Every item can go in any part, in any order, or be hidden (NewDesk's settings).
- **Widgets board**: NewDesk's own, from its button at the start of the bar: the time with both dates, the
  computer's state (processor, memory, system drive, battery), the newest notifications and a note that is
  kept (`%LOCALAPPDATA%\NewDesk\notes.txt`). By default the button opens Windows' own widgets board
  (Win+W) while Explorer runs, and NewDesk's board otherwise. Like Windows 11, the button can show the weather
  and news headlines taking turns: read every quarter of an hour from Open-Meteo (free, no account; only the
  city typed in settings is sent) and from the news site's RSS feed chosen in settings. Can be turned off.
- **Notifications in short**: new notifications on the bar, one after the other when there are several,
  until the notification panel is opened. Can be turned off in settings or from its right-click menu.
- **Own text**: a line of text of the user's own, always on the bar.
- **Close together**: an option for narrower program buttons, so more fit on the bar.
- **Keyboard language**: "ENG" / "HEB" for the window being typed in (only when more than one language is
  installed). Click to pick a language for that window, right-click for language settings.

### Start menu

- **Pinned** programs at the top (NewDesk's own list, `%LOCALAPPDATA%\NewDesk\start-pins.json`; the first
  time it holds a few common Windows apps that are installed, with Files first if it is installed).
- **Your own folders** among the pins, like Windows 11: drag a pinned program onto another to make a folder,
  or onto a folder to add it; drag to its side to move it (the order is kept); or right-click > "Add to folder". Click a folder to open it and rename it;
  right-click it to rename, move it first, or take it apart.
- **Recent**: the files opened last, from Windows' Recent folder (read-only).
- **All apps** (under the recent files, on the same page, like the newest Windows 11 Start): everything in Windows' Apps folder (`shell:AppsFolder`), the same list Windows' Start shows,
  grouped by first letter, with the Start menu's folders (from the Programs folders' shortcuts) that open in
  place. Like Windows 11, the old tool folders (Administrative Tools, System Tools, Accessories, Windows
  PowerShell) are left out, since "Windows Tools" holds them; search still finds those programs.
  The list is read again in the background each time Start opens.
- **Search**: type anywhere in the menu. Programs are matched by name (start of the name, start of a word,
  initials like "vsc", or anywhere); files and folders come from Windows Search's index, or, if the index
  can't be asked, from a short look through the user's own folders. The last result runs the same search
  in File Explorer. Text typed with the wrong keyboard language ("שדג" meant as "asd", or "akuo" meant as
  "שלום") is also looked up as the other language's keys, with a "Did you mean" row that fixes the text and
  switches the keyboard. Enter opens the
  first result, the arrow keys move through them, Esc clears or closes.
- Right-click a program: open, pin to Start or the taskbar, uninstall (opens Windows' Apps settings), and for
  desktop programs (not Store apps, as in Windows) run as administrator and open its shortcut's location.
- Bottom row: the user (account settings, lock, sign out), Settings, and power (lock, sleep, shut down, restart).
- **Windows key**: a standard keyboard hook takes only a Windows key pressed on its own; every shortcut
  with it (Win+E, Win+R, Win+Shift+S...) still goes to Windows. The hook belongs to NewDesk's process, so
  when NewDesk exits, crashes or stops responding, the Windows key opens Windows' Start again by itself.

### Desktop pages

Like an Android phone's home screens: NewDesk's desktop shows one **page** at a time, and each page is a
folder of your choice with its own background picture. The first page shows Windows' own Desktop folder and
background, so nothing looks different until you add pages.

- **Switch pages**: the arrows and dots at the bottom of the screen, a two-finger sideways swipe on the
  touchpad, the mouse wheel over the dots, or Page Up / Page Down. The page's name shows for a moment.
- **Add a page**: the + button, or right-click the desktop > "Add desktop...", then pick its folder.
- **Right-click** gives a Windows 11 style menu: icon buttons for cut, copy, rename and delete, then open,
  open with, copy as path and properties; on the background: New > Folder, paste, refresh, this page's
  folder, background picture (or Windows' background), whole picture, rename, move or remove the page (its
  folder and files stay), open the folder, display settings, personalize and "Back to Windows' desktop".
  "Show more options" (or Shift+right-click) opens Windows' full classic menu. Windows' own new menu can't
  be shown by other programs, so NewDesk draws its own, as Files does.
- **Icons** behave as on Windows' desktop: double-click or Enter opens, F2 or a slow second click on a
  selected icon renames it in place (Enter keeps, Esc cancels), Delete sends to the Recycle Bin, Ctrl+C /
  Ctrl+X / Ctrl+V. Select several icons by drawing a rectangle on empty space (Ctrl adds), or with
  Ctrl+click; their menu acts on all of them and can move them to another page. **Drag** icons to any place on the grid; drop them on a folder icon to put them in it;
  hold them at the left or right edge of the screen to flip pages, or drop them on a page dot, to move
  them to another page's folder. Changes in the folder show up at once.
- On the page that shows Windows' Desktop folder, only what Explorer's desktop shows appears: the files of
  your and the public Desktop folder, and the system icons chosen in Windows' "Desktop icon settings"
  (by default the Recycle Bin). Libraries, Control Panel and the like stay hidden.
- Pages are kept in `%LOCALAPPDATA%\NewDesk\desktops.json` and icon places in `desktop-icons.json`.
  Windows' own background and desktop icon settings are only read.
- "Show desktop" (Win+D, the touchpad gesture) does not take NewDesk's desktop away: its window names
  Explorer's desktop window as its owner (as desktop widget programs do), so Windows keeps it with the
  desktop. If Explorer stops responding NewDesk lets go of it, and it follows a restarted Explorer.
- Main screen only for now.

The desktop is a window of NewDesk's that stays behind all programs, right above Explorer's desktop, and
covers its icons. Explorer's desktop itself is not changed. Turn NewDesk's desktop off with right-click >
"Back to Windows' desktop" (or in the Start button's right-click menu, which also turns it back on); when
NewDesk exits or crashes, Windows' desktop is simply there again.

Tray icons are received through [ManagedShell](https://github.com/cairoshell/ManagedShell). When NewDesk
closes or crashes, apps are told to put their icons back in Explorer's tray.

Right-clicking a window's button shows the program's jump list, like Windows: pinned items, recent or
frequent items, the program's own lists (such as a browser's "Recently closed") and its tasks
(such as "New window"). NewDesk only reads Windows' jump list files for this
(`%APPDATA%\Microsoft\Windows\Recent\AutomaticDestinations` and `CustomDestinations`); it never
changes them. If a file can't be read, the menu shows without that part.

Pinned programs: the first time NewDesk runs, it copies the list of programs pinned to Windows'
taskbar (read-only) into its own file, `%LOCALAPPDATA%\NewDesk\pinned.json`. Pin and unpin from the
right-click menu change only NewDesk's list; Windows' own pins stay as they were.

| What happens | Result |
| --- | --- |
| Start button right-click > "Windows Start menu" | Windows' own Start opens (NewDesk keeps running) |
| Start button right-click > "Restore Windows and exit" | Explorer's taskbar and tray icons come back, NewDesk and watchdog close |
| Emergency key anywhere: `Ctrl+Alt+Shift+F12`, or the first free fallback (`F11`, `F10`, `Win+Ctrl+Alt+F12`) shown in that menu | Same as above |
| Shell crashes or is killed | Watchdog restores the taskbar and tray icons at once, then restarts the shell |
| 3 crashes within 2 minutes | Watchdog gives up; Windows stays on its normal taskbar |
| Shell stops responding for 15 s | Watchdog restores the taskbar (leaves the shell running) |
| Explorer restarts while NewDesk runs | NewDesk hides Explorer's new taskbar again within half a second |
| Shift held while starting | Safe mode: nothing changes, NewDesk closes |
| Watchdog missing next to the shell | NewDesk refuses to hide anything |
| All else fails | Run `restore-taskbar.ps1`, or restart `explorer.exe` from Task Manager |

What NewDesk does **not** do: ask for admin rights, write to the registry, change system files,
inject into other processes, register an app bar, or change the screen work area
(NewDesk's bar sits in the strip Explorer already reserves).

## Testing on the spare PC

1. Download the `NewDesk-win-x64` artifact from the latest [build](../../actions/workflows/build.yml) run and unzip it.
2. Run `NewDesk.Shell.exe`. Explorer's taskbar is replaced by NewDesk's.
3. Try each row in the table above. For the crash row use "Test: simulated crash" in the Start
   button's right-click menu, or kill `NewDesk.Shell.exe` in Task Manager.
4. Logs: `%LOCALAPPDATA%\NewDesk\logs` (`shell.log`, `watchdog.log`).

## Layout

| Project | Role |
| --- | --- |
| `src/NewDesk.Core` | Platform-neutral logic (restart policy, hang detection), unit-tested |
| `src/NewDesk.Platform` | Win32 interop: Explorer taskbar, hotkey, safe mode, log |
| `src/NewDesk.Watchdog` | Small UI-less guardian process |
| `src/NewDesk.Shell` | The WPF shell (.NET 10, Fluent theme) |
| `tests/NewDesk.Core.Tests` | xUnit tests, run on any OS |

Build: `dotnet build NewDesk.sln` (.NET 10 SDK; builds on Linux too, runs only on Windows).

## Licenses

NewDesk uses [ManagedShell](https://github.com/cairoshell/ManagedShell) (Apache-2.0) and
[OpenMcdf](https://github.com/ironfede/openmcdf) (MPL-2.0, unmodified, to read jump list files), and
integrates with Files (MIT) as a separate app.
