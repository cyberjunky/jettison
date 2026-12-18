# Changelog

All notable changes to Jettison are listed here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow [Semantic Versioning](https://semver.org/).

## [Unreleased]

- Docker: what you remove now really frees space in Windows. *Docker disk file* makes the one file in which Docker keeps everything smaller; Jettison offers it when you clean other Docker items. Docker Desktop restarts for it. Works with the WSL 2 engine.
- Docker: finds the disk that is left when Docker used Hyper-V or an older version before. Never selected for you.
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
