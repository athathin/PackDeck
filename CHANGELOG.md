# Changelog

What changed in each version of PackDeck. The newest version is always on the
[releases page](https://github.com/athathin/PackDeck/releases/latest), and PackDeck installs it by itself (Settings › System).

## 0.2.7 (27 Dec 2026)

New:
- Folders and "Show in folder" open in the program you use for folders, if that isn't File Explorer.

Fixed:
- A settings or data file that another program holds open for a moment no longer makes PackDeck start empty, and a damaged one is kept as a copy.
- An archive is kept when its drive has no Recycle Bin, and temporary folders are cleared after a wrong password.

## 0.2.6 (24 Dec 2026)

Security:
- Updates are only installed when they carry the developer's signature. A file that somebody else puts on PackDeck's GitHub page is never
  installed; Settings › System then says so.

## 0.2.5 (23 Dec 2026)

New:
- Settings › System › Shortcuts: switches that put PackDeck on the desktop and in the Start menu, or take it away again.

## 0.2.4 (22 Dec 2026)

Fixed:
- Making or converting an archive over an existing one keeps the old one until the new one is finished: after Cancel or an
  error it is still there. An archive can no longer be replaced by one it is itself packed into.
- Changing a split archive keeps its old parts until all the new ones are in place.
- An update whose download stalls no longer keeps PackDeck from opening: after 30 seconds without any data it gives up, PackDeck starts
  as it is, and the update is tried again later.

## 0.2.3 (19 Dec 2026)

Fixed:
- The Settings window is now a normal window: it has its own taskbar button, other windows can go in front of it,
  and minimizing it sends it to the taskbar instead of a small bar at the bottom of the screen. It still opens
  over PackDeck's window and closes with it.

## 0.2.2 (19 Dec 2026)

Changed:
- The theme changes at once: picking Dark, Light or Follow Windows in Settings › Appearance repaints every open window
  and the title bars straight away, with no restart. Follow Windows also follows Windows while PackDeck runs.

## 0.2.1 (13 Dec 2026)

Fixed:
- The light theme didn't show after Restart now (or after an update): the restarted PackDeck took the restart's own
  argument for a right-click command and skipped its colors, while Settings already showed Light.
- Windows opened from the right-click menu (Extract, Add to archive, ...) use the chosen theme too.

## 0.2.0 (13 Dec 2026)

New:
- A light theme. Settings › Appearance picks Dark, Light or Follow Windows; the new look comes with the next start
  (Restart now does it at once). The title bar and the tray menu follow it too.
- Settings are a window of their own, laid out like GameDeck's: sections on the left (General, Extracting, New archives and Passwords),
  then Appearance, System and Support, the same in every Deck app.
- Uninstall in Settings › System. With AppDeck installed it does it (and keeps its list right); without it, PackDeck removes
  itself: its shortcuts and start-up entry go, and its folder (and, if you tick it, its data) go to the Recycle Bin.
- Settings › Support: Donate with PayPal, the GitHub page, and Report a problem.

## 0.1.2 (13 Dec 2026)

Bug fixes:
- Updates and release notes work even when GitHub's limit is reached. GitHub answers the Deck apps' questions only 60
  times an hour per PC, for all of them together; after that PackDeck said "GitHub couldn't be reached" and the release notes
  couldn't be read. It now reads the newest version from GitHub's release page and the notes from the changelog, which
  have no such limit.

## 0.1.1 (13 Dec 2026)

Bug fixes:
- The release notes window shows its ✕ (close) button properly again: it was cut down to a "›".

## 0.1.0 (13 Dec 2026)

The first release on GitHub. Version numbers start again from 0.1.0 here.

New:
- **Updates**: PackDeck installs new versions from GitHub by itself, when it starts and once a day while it waits in
  the tray (Settings › Updates, on by default). Check now, any time, from the same card.
- **Release notes** after each update: what changed, as updates and bug fixes, with a link to report a bug, request a
  feature, or share a thought. Settings › Updates shows them again, or turns them off.
