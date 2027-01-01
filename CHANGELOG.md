# Changelog

All notable changes to Jettison are listed here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow [Semantic Versioning](https://semver.org/).

## [0.4.0] - 2027-01-01

- Tweaks for Windows, on five new pages in the menu: switches for privacy and ads, Copilot and AI, the taskbar and Start, File Explorer, and the system. Each one says what it does and shows what it changes in the registry.
- Every tweak can be undone. Jettison remembers what you had before and puts exactly that back; *Undo all* does this for a whole page.

## [0.3.2] - 2026-12-23

- Clearer texts in *Large files*, *Duplicates*, *Activity* and Setup, and for Docker.
- The buttons of the window were higher than the title bar.

## [0.3.1] - 2026-12-18

- Docker: Windows really gets the space back of what you clean in Docker. Jettison waits until Docker does not use its disk file, a few minutes after the last container stops, and then makes it smaller. It never stops Docker, and you do not have to do anything.
- Docker: finds space that was removed in Docker before, but that Windows never got back.

## [0.3.0] - 2026-12-18

- Docker is also found when Docker Desktop is installed for one user only.
- *Large files* shows which files and folders take the most space, on a drive or in a folder.
- *Duplicates* finds files of 1 MB and more with exactly the same contents. One copy always stays.
- Files you pick in *Large files* and *Duplicates* go to the Recycle Bin. Files of Windows and programs cannot be selected.

## [0.2.0] - 2026-12-15

- Docker: stopped containers, untagged and unused images, the build cache and unused volumes. Nothing is selected for you.
- Jettison is now a Windows package (MSIX), as Parachute and Conduit are. Setup replaces version 0.1.0 and keeps your settings and backups. Windows installs it for your account only, and removes it in *Settings → Apps*; the `/uninstall` option of Setup is gone.
- When files stay because they are in use, the list says so, also after a new scan.
- *Drives* on *Home* leaves out Google Drive and other drive letters that are not a disk of this PC. A file that is missing on one of those no longer makes a registry entry count as dead.
- A back button next to the heading of a category, also with Alt+Left.

## [0.1.0] - 2026-12-14

First version.

- Scan for temporary files, caches, old logs, crash dumps, leftovers of removed programs, broken shortcuts and dead registry entries.
- Backup before cleaning, and restore of a whole backup or a single item.
- Works with normal rights; restarts as administrator for system files.
- Setup installs, updates and removes Jettison.
- A small card asks for a donation, first after 14 days. *Don't show again* ends it.
- *Settings → Updates*: *Check for updates* shows what is new and starts Setup. With *Check for updates every day* (off by default) a message on *Home* tells you about a new version. Nothing is installed without asking.
